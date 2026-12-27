using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using WBTunes.Audio;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using WpfDataObject = System.Windows.IDataObject;

namespace WBTunes.Desktop;

/// <summary>Explorer asks for a list of virtual files, then requests each file's contents by index.
/// Only a request for contents downloads audio. The pairing ticket stays inside WBTunes.</summary>
internal sealed class SharedFileDrag : ComDataObject
{
    // Bind the in-app payload to WPF's wrapper without offering it to other processes through OLE.
    static readonly ConditionalWeakTable<WpfDataObject, DataObject> payloads = new();
    public static WpfDataObject Payload(WpfDataObject data) => payloads.TryGetValue(data, out var payload) ? payload : data;
    public static DataObject Create(DataObject payload, HomeShareClient client, Func<CancellationToken, Task<SharedTrack[]>> selection,
        CancellationToken token, IProgress<string> warning)
    {
        var data = new DataObject(new SharedFileDrag(client, selection, token, warning));
        payloads.Add(data, payload);
        return data;
    }

    sealed record Entry(SharedTrack Track, string Name);
    readonly Lazy<Task<Entry[]>> entries;
    readonly HomeShareClient client;
    readonly CancellationToken token;
    readonly IProgress<string> warning;
    SharedFileDrag(HomeShareClient client, Func<CancellationToken, Task<SharedTrack[]>> selection, CancellationToken token, IProgress<string> warning)
    {
        this.client = client;
        this.token = token;
        this.warning = warning;
        entries = new(() => Task.Run(() => ListFilesAsync(selection), token));
    }

    async Task<Entry[]> ListFilesAsync(Func<CancellationToken, Task<SharedTrack[]>> selection)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var tracks = await selection(timeout.Token);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<Entry>();
        int skipped = 0;
        foreach (var track in tracks.DistinctBy(t => t.Id))
        {
            token.ThrowIfCancellationRequested();
            if (!HomeShareImportService.SupportsExtension(track.Extension)) { skipped++; continue; }
            var t = track.Metadata;
            var disc = t.DiscNumber > 0 && (t.DiscNumber > 1 || t.DiscCount > 1) ? t.DiscNumber + "-" : "";
            var number = t.TrackNumber > 0 ? $"{t.TrackNumber:00} " : "";
            var stem = FileOrganizer.SafeName(disc + number + t.Title, $"Track {track.Id}");
            var name = stem + track.Extension;
            for (var n = 2; !names.Add(name); n++) name = $"{stem} ({n}){track.Extension}";
            files.Add(new(track, name));
        }
        if (files.Count == 0) throw new IOException("No supported audio files were found in the selection.");
        if (skipped > 0) warning.Report(skipped == 1 ? "Skipped one unsupported audio file." : $"Skipped {skipped:N0} unsupported audio files.");
        return files.ToArray();
    }

    // OLE requires a synchronous answer. Keep WPF (including a share hosted by this window) responsive while the network runs.
    static T WaitFor<T>(Task<T> task)
    {
        if (!task.IsCompleted && Dispatcher.FromThread(Thread.CurrentThread) != null)
        {
            var frame = new DispatcherFrame();
            task.ConfigureAwait(false).GetAwaiter().OnCompleted(() => frame.Continue = false);
            Dispatcher.PushFrame(frame);
        }
        return task.GetAwaiter().GetResult();
    }

    static ComDataObject Descriptors(Entry[] files)
    {
        // FILEGROUPDESCRIPTORW starts with a DWORD count. Each FILEDESCRIPTORW ends with WCHAR cFileName[260].
        const int nameOffset = 72, descriptorSize = nameOffset + 260 * sizeof(char);
        const uint unicode = 0x80000000, progressUI = 0x4000;
        var bytes = new byte[checked(sizeof(int) + files.Length * descriptorSize)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, files.Length);
        for (int i = 0; i < files.Length; i++)
        {
            var descriptor = bytes.AsSpan(sizeof(int) + i * descriptorSize, descriptorSize);
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor, unicode | progressUI);
            Encoding.Unicode.GetBytes(files[i].Name, descriptor[nameOffset..]);
        }
        return new DataObject("FileGroupDescriptorW", new MemoryStream(bytes));
    }

    async Task<string> DownloadAsync(SharedTrack track)
    {
        var path = Path.Combine(Path.GetTempPath(), $"WBTunes-{Guid.NewGuid():N}.tmp");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(20));
        await client.DownloadAsync(track, path, timeout.Token);
        return path;
    }

    IntPtr Open(SharedTrack track)
    {
        var path = WaitFor(Task.Run(() => DownloadAsync(track), token));
        try
        {
            token.ThrowIfCancellationRequested();
            // The shell owns this read-only stream. Windows removes the verified file when the last reader closes it.
            const uint shareDenyWrite = 0x20;
            Marshal.ThrowExceptionForHR(SHCreateStreamOnFileEx(path, shareDenyWrite, FileOptions.DeleteOnClose, false, IntPtr.Zero, out var stream));
            return stream;
        }
        catch { File.Delete(path); throw; }
    }

    static readonly short descriptorFormat = (short)DataFormats.GetDataFormat("FileGroupDescriptorW").Id;
    static readonly short contentsFormat = (short)DataFormats.GetDataFormat("FileContents").Id;
    const int InvalidFormat = unchecked((int)0x80040064), InvalidIndex = unchecked((int)0x80040068);
    public int QueryGetData(ref FORMATETC format)
    {
        if (format.dwAspect != DVASPECT.DVASPECT_CONTENT) return InvalidFormat;
        if (format.cfFormat == descriptorFormat && format.tymed.HasFlag(TYMED.TYMED_HGLOBAL)) return 0;
        if (format.cfFormat == contentsFormat && format.tymed.HasFlag(TYMED.TYMED_ISTREAM)) return 0;
        return InvalidFormat;
    }

    public void GetData(ref FORMATETC format, out STGMEDIUM medium)
    {
        medium = default;
        Marshal.ThrowExceptionForHR(QueryGetData(ref format));
        string name = "shared audio";
        try
        {
            var files = WaitFor(entries.Value);
            if (format.cfFormat == descriptorFormat)
            {
                Descriptors(files).GetData(ref format, out medium);
                return;
            }
            if ((uint)format.lindex >= files.Length) throw new COMException("Invalid file index.", InvalidIndex);
            var file = files[format.lindex];
            name = $"“{file.Name}”";
            medium = new STGMEDIUM { tymed = TYMED.TYMED_ISTREAM, unionmember = Open(file.Track) };
        }
        catch (Exception ex) when (ex.HResult != InvalidIndex)
        {
            if (!token.IsCancellationRequested) warning.Report($"Could not copy {name}. {ex.Message}");
            throw new COMException(ex.Message, unchecked((int)0x8003001E)); // STG_E_READFAULT
        }
    }

    public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
    {
        if (direction != DATADIR.DATADIR_GET) throw new NotImplementedException();
        FORMATETC[] formats =
        [
            new() { cfFormat = descriptorFormat, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL },
            new() { cfFormat = contentsFormat, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = 0, tymed = TYMED.TYMED_ISTREAM }
        ];
        Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc(formats.Length, formats, out var enumerator));
        return enumerator;
    }

    public int GetCanonicalFormatEtc(ref FORMATETC input, out FORMATETC output) { output = default; return 0x40130; }
    public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new NotImplementedException();
    public void SetData(ref FORMATETC format, ref STGMEDIUM medium, bool release) => throw new NotImplementedException();
    const int NoAdvisories = unchecked((int)0x80040003);
    public int DAdvise(ref FORMATETC format, ADVF flags, IAdviseSink sink, out int connection) { connection = 0; return NoAdvisories; }
    public void DUnadvise(int connection) => throw new COMException(null, NoAdvisories);
    public int EnumDAdvise(out IEnumSTATDATA? enumerator) { enumerator = null; return NoAdvisories; }

    [DllImport("shell32.dll")]
    static extern int SHCreateStdEnumFmtEtc(int count, FORMATETC[] formats, out IEnumFORMATETC enumerator);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHCreateStreamOnFileEx(string path, uint mode, FileOptions attributes, bool create, IntPtr template, out IntPtr stream);
}
