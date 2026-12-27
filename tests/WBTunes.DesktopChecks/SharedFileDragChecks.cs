using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using WBTunes.Audio;
using WBTunes.Core;
using WBTunes.Desktop;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

internal static class SharedFileDragChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        var root = Directory.CreateDirectory(Path.Combine(App.DataDirectory, $"shared-drag-{Guid.NewGuid():N}")).FullName;
        var store = new LibraryStore(Path.Combine(root, "library.db"));
        var first = Path.Combine(root, "one.flac");
        var second = Path.Combine(root, "two.flac");
        var firstId = store.AddTrack(new Track { Title = "Café / Test", Album = "Selection", Location = first });
        var secondId = store.AddTrack(new Track { Title = "Café : Test", Album = "Selection", Location = second });
        store.AddTrack(new Track { Title = "Unrelated", Album = "Other", Location = Path.Combine(root, "other.mp3") });
        using var server = new HomeShareServer(store);
        var ticket = server.Ticket("127.0.0.1");
        var client = new HomeShareClient(ticket);
        var tracks = (await client.ListAsync()).ToDictionary(track => track.Id);
        var one = tracks[firstId];
        var two = tracks[secondId];
        var warnings = new List<string>();
        var drag = new MainWindow.RemoteDrag(ticket, [one, two, one, two with { Id = -1, Extension = ".exe" }]);
        var data = drag.CreateData(CancellationToken.None, new Progress<string>(warnings.Add));
        if (!data.GetFormats().ToHashSet().SetEquals(["FileGroupDescriptorW", "FileContents"]) || TrackFileDrag.HasOutsideFiles(data))
            throw new Exception("Shared drag advertised a path or private pairing data");
        var names = Names(data);
        if (!names.SequenceEqual(["Café _ Test.flac", "Café _ Test (2).flac"]) || !Names(data).SequenceEqual(names))
            throw new Exception("Shared file names were unsafe, duplicated or unstable");
        await Task.Yield();
        if (warnings.Count != 1 || !warnings[0].Contains("unsupported")) throw new Exception("Unsupported audio was not reported once");
        // No audio existed while the shell was checking which names were available.
        var bytes = new byte[262157];
        new Random(1).NextBytes(bytes);
        File.WriteAllBytes(first, bytes);
        File.WriteAllText(second, "second fixture");
        var destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
        DropOnFolder(data, destination);
        if (!File.ReadAllBytes(Path.Combine(destination, names[0])).SequenceEqual(bytes) ||
            File.ReadAllText(Path.Combine(destination, names[1])) != "second fixture" ||
            !File.ReadAllBytes(first).SequenceEqual(bytes) || File.ReadAllText(second) != "second fixture" || store.CountTracks() != 3)
            throw new Exception("Dropping shared songs on a folder did not copy exactly the requested audio");
        Console.WriteLine("PASS Windows folder drop copies verified shared audio with unique names and leaves the originals alone");

        var missing = new MainWindow.RemoteDrag(ticket, [tracks.Values.Single(track => track.Metadata.Album == "Other")]);
        ComDataObject missingData = missing.CreateData(CancellationToken.None, new Progress<string>(warnings.Add));
        var format = new FORMATETC { cfFormat = (short)DataFormats.GetDataFormat("FileContents").Id,
            dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = 0, tymed = TYMED.TYMED_ISTREAM };
        try
        {
            missingData.GetData(ref format, out var medium);
            ReleaseStgMedium(ref medium);
            throw new Exception("A missing shared file gave Explorer a stream");
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x8003001E)) { }
        await Task.Yield();
        if (warnings.Count != 2 || !warnings[1].Contains("Unrelated.mp3")) throw new Exception("Missing shared file was not identified");
        Console.WriteLine("PASS Unsupported and unavailable shared files are reported without offering invalid contents");

        await Task.Run(() =>
        {
            for (int i = 1; i <= 499; i++)
                store.AddTrack(new Track { Title = $"Song {i:000}", Album = "Selection", Location = Path.Combine(root, $"{i}.mp3") });
        });
        var query = new TrackQuery { Albums = ["Selection"], Limit = int.MaxValue };
        var browser = new MainWindow.BrowserDrag(query, ticket, client);
        var selection = window.BrowserDragData(browser);
        var all = Names(selection);
        if (!ReferenceEquals(SharedFileDrag.Payload(selection).GetData("WBTunesBrowserSelection"), browser) ||
            all.Length != 501 || !all.Take(2).SequenceEqual(names) || all[^1] != "Song 499.mp3" || query.Limit != int.MaxValue || query.Offset != 0)
            throw new Exception("A shared browser drag lost the original selection or its filters");
        Console.WriteLine("PASS Shared column selections keep their filters and in-app payload across the 500-song page boundary");
    }

    static string[] Names(ComDataObject data)
    {
        var format = new FORMATETC { cfFormat = (short)DataFormats.GetDataFormat("FileGroupDescriptorW").Id,
            dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        data.GetData(ref format, out var medium);
        var group = GlobalLock(medium.unionmember);
        try
        {
            return Enumerable.Range(0, Marshal.ReadInt32(group)).Select(i => Marshal.PtrToStringUni(group + 4 + i * 592 + 72)!).ToArray();
        }
        finally { GlobalUnlock(medium.unionmember); ReleaseStgMedium(ref medium); }
    }

    // Use the same Windows shell drop target as Explorer, without moving the pointer or touching the real desktop.
    static void DropOnFolder(ComDataObject data, string destination)
    {
        SHCreateItemFromParsingName(destination, IntPtr.Zero, typeof(IShellItem).GUID, out var folder);
        folder.BindToHandler(IntPtr.Zero, new Guid("3981E225-F559-11D3-8E3A-00C04F6837D5"), typeof(IDropTarget).GUID, out var target);
        var effect = DragDropEffects.Copy;
        target.DragEnter(data, 1, 0, ref effect);
        if (effect != DragDropEffects.Copy) throw new Exception("The Windows folder did not accept shared audio");
        target.Drop(data, 0, 0, ref effect);
        if (effect != DragDropEffects.Copy) throw new Exception("The Windows folder did not copy shared audio");
    }

    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr context, in Guid iid, out IShellItem item);
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(IntPtr context, in Guid handler, in Guid iid, out IDropTarget target);
    }
    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDropTarget
    {
        void DragEnter(ComDataObject data, int keys, long point, ref DragDropEffects effect);
        void DragOver(int keys, long point, ref DragDropEffects effect);
        void DragLeave();
        void Drop(ComDataObject data, int keys, long point, ref DragDropEffects effect);
    }
}
