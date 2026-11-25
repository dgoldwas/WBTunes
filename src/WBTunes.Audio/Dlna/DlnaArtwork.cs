using System.Collections.Concurrent;
using System.Globalization;

namespace WBTunes.Audio.Dlna;

/// <summary>
/// Album covers for DLNA clients: a track's embedded cover, resized to a square size by the function the desktop passes in, and cached on disk
/// as JPEG. A cached cover is keyed on the audio file's modified time, so a changed cover is read again. The cache is trimmed, oldest first,
/// when it grows past its limit.
/// </summary>
public sealed class DlnaArtwork
{
    readonly string folder;
    readonly long limitBytes;
    readonly Func<byte[], int, byte[]?> resize;
    readonly SemaphoreSlim working = new(2, 2);
    /// <summary>Audio files known to have no usable cover, by path and modified time, so they aren't read on every request.</summary>
    readonly ConcurrentDictionary<string, bool> missing = new(StringComparer.OrdinalIgnoreCase);
    readonly object trimming = new();
    long? cachedBytes;

    /// <param name="resize">Fits a cover within size × size pixels and encodes it as JPEG; null when the image can't be read.</param>
    public DlnaArtwork(string folder, long limitBytes, Func<byte[], int, byte[]?> resize)
    {
        this.folder = folder; this.limitBytes = limitBytes; this.resize = resize;
    }

    /// <summary>The JPEG cover of <paramref name="audioPath"/> at <paramref name="size"/> pixels, or null when it has none.</summary>
    public async Task<byte[]?> GetAsync(long trackId, string audioPath, int size, CancellationToken cancellationToken)
    {
        DateTime modified;
        try { if (!File.Exists(audioPath)) return null; modified = File.GetLastWriteTimeUtc(audioPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        var stamp = modified.Ticks.ToString("x", CultureInfo.InvariantCulture);
        var missingKey = audioPath + "|" + stamp;
        if (missing.ContainsKey(missingKey)) return null;
        var cached = Path.Combine(folder, $"{trackId.ToString(CultureInfo.InvariantCulture)}-{size.ToString(CultureInfo.InvariantCulture)}-{stamp}.jpg");
        if (Read(cached) is { } hit) return hit;
        await working.WaitAsync(cancellationToken);
        try
        {
            if (Read(cached) is { } made) return made;
            var data = await Task.Run(() =>
            {
                byte[]? original;
                try { original = AudioTagWriter.ReadArtwork(audioPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException) { original = null; }
                return original is { Length: > 0 } ? resize(original, size) : null;
            }, cancellationToken);
            if (data is not { Length: > 0 })
            {
                if (missing.Count > 50000) missing.Clear();
                missing[missingKey] = true; return null;
            }
            Store(cached, trackId, size, data);
            return data;
        }
        finally { working.Release(); }
    }

    static byte[]? Read(string path)
    {
        try
        {
            var data = File.ReadAllBytes(path);
            // The cache is trimmed by write time, so a cover in use is marked as recent.
            try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    void Store(string path, long trackId, int size, byte[] data)
    {
        try
        {
            Directory.CreateDirectory(folder);
            // Covers of this track made before the file last changed are out of date.
            foreach (var old in Directory.EnumerateFiles(folder, $"{trackId.ToString(CultureInfo.InvariantCulture)}-{size.ToString(CultureInfo.InvariantCulture)}-*.jpg"))
                if (!old.Equals(path, StringComparison.OrdinalIgnoreCase)) { try { var length = new FileInfo(old).Length; File.Delete(old); Count(-length); } catch (IOException) { } }
            var temporary = path + ".tmp";
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, path, overwrite: true);
            Count(data.Length);
            Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void Count(long change) { lock (trimming) if (cachedBytes != null) cachedBytes += change; }

    /// <summary>Deletes the least recently used covers until the cache is back under four fifths of its limit.</summary>
    void Trim()
    {
        lock (trimming)
        {
            cachedBytes ??= new DirectoryInfo(folder).EnumerateFiles("*.jpg").Sum(file => file.Length);
            if (cachedBytes <= limitBytes) return;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.jpg").OrderBy(file => file.LastWriteTimeUtc).ToList())
            {
                if (cachedBytes <= limitBytes * 4 / 5) break;
                try { var length = file.Length; file.Delete(); cachedBytes -= length; } catch (IOException) { }
            }
        }
    }

    /// <summary>How much the cache holds now, in bytes.</summary>
    public long Size() => Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*.jpg").Sum(file => file.Length) : 0;
}
