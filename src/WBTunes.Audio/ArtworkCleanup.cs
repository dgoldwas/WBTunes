using System.Collections.Concurrent;
using System.Security.Cryptography;
using WBTunes.Core;

namespace WBTunes.Audio;

/// <summary>A file's cover as the app shows it: the front cover, or else the first picture. <see cref="Index"/> is its place among the file's pictures.</summary>
public sealed record EmbeddedArtwork(int Index, byte[] Data, string Hash, ImageInfo? Info);

/// <summary>Fits <paramref name="image"/> within <paramref name="maxSide"/> pixels, never enlarging it, and encodes it as JPEG at <paramref name="quality"/>.
/// Null when the image can't be read or shouldn't be turned into a JPEG, as with transparency or CMYK.</summary>
public delegate byte[]? ArtworkEncoder(byte[] image, int maxSide, int quality);

/// <summary>When a cover counts as too large and what it is made into. A cover is offered only when the result is much smaller.</summary>
public sealed record ArtworkCleanupRules(int FlagSide = 1400, long FlagBytes = 600 * 1024, int TargetSide = 1200, int Quality = 90, double MaxRatio = 0.7, long MinSavingBytes = 100 * 1024)
{
    /// <summary>JPEG, PNG and BMP covers can be rewritten; GIF and WebP are left alone.</summary>
    public static bool Rewritable(string format) => format is "JPEG" or "PNG" or "BMP";
    public bool Flagged(long bytes, int width, int height, string format) => Rewritable(format) && (Math.Max(width, height) > FlagSide || bytes > FlagBytes);
    public bool Worthwhile(long bytes, long optimized) => optimized > 0 && optimized <= bytes * MaxRatio && bytes - optimized >= MinSavingBytes;
}

/// <summary>One cover that is too large, as used by the tracks of one album.</summary>
public sealed class ArtworkCandidate
{
    public required string Album { get; init; }
    public required string Artist { get; init; }
    public required string Hash { get; init; }
    public required string Format { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required long Bytes { get; init; }
    public required long OptimizedBytes { get; init; }
    public required IReadOnlyList<(long Id, string Location)> Tracks { get; init; }
    public long Saving => (Bytes - OptimizedBytes) * Tracks.Count;
}

public sealed record ArtworkScanProgress(int Completed, int Total, string Message);
public sealed record ArtworkScanReport(IReadOnlyList<ArtworkCandidate> Candidates, int Scanned, int WithArtwork, long ArtworkBytes, int Missing, int Unreadable, int Reread);
public sealed record ArtworkOptimizeProgress(int Completed, int Total, string Message);
public sealed record ArtworkOptimizeResult(int Files, int Covers, long BytesSaved, bool Cancelled, IReadOnlyList<string> Errors);

/// <summary>
/// Artwork Cleanup: finds embedded covers that are larger than any screen needs and rewrites them smaller. Covers live only inside the audio files,
/// so a scan opens every file; what it reads is saved per track and reused while the file is unchanged, so later scans only open new or changed files.
/// A cover is usually repeated in every track of an album, so covers are grouped by album and content, and each is encoded once.
/// </summary>
public sealed class ArtworkCleanupService
{
    readonly LibraryStore store;
    readonly ArtworkEncoder encoder;
    public ArtworkCleanupRules Rules { get; }
    public ArtworkCleanupService(LibraryStore store, ArtworkEncoder encoder, ArtworkCleanupRules? rules = null) { this.store = store; this.encoder = encoder; Rules = rules ?? new(); }

    async Task<(ArtworkScanTrack[] Tracks, ArtworkScanRow?[] Rows, int Missing, int Unreadable, int Reread)> ReadCoversAsync(
        IProgress<ArtworkScanProgress>? progress, CancellationToken cancellationToken, IReadOnlyCollection<long>? trackIds = null)
    {
        var tracks = store.ReadArtworkScanTracks(cancellationToken, trackIds).OrderBy(t => t.Location, StringComparer.OrdinalIgnoreCase).ToArray();
        var rows = new ArtworkScanRow?[tracks.Length];
        int completed = 0, missing = 0, unreadable = 0, reread = 0;
        const int Batch = 1000;
        for (var start = 0; start < tracks.Length; start += Batch)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fresh = new ConcurrentBag<ArtworkScanRow>();
            var end = Math.Min(tracks.Length, start + Batch);
            // Reading is mostly waiting on the disk or network: twelve at a time measured fastest on a large library. The paths are sorted so neighbours share folders.
            try
            {
                await Parallel.ForEachAsync(Enumerable.Range(start, end - start), new ParallelOptions { MaxDegreeOfParallelism = 12, CancellationToken = cancellationToken }, (i, _) =>
                {
                    var track = tracks[i];
                    try
                    {
                        var file = new FileInfo(track.Location);
                        if (!file.Exists) { Interlocked.Increment(ref missing); return ValueTask.CompletedTask; }
                        var ticks = file.LastWriteTimeUtc.Ticks;
                        if (track.Cached is { } cached && cached.ModifiedTicks == ticks && cached.FileSize == file.Length) { rows[i] = cached; return ValueTask.CompletedTask; }
                        var art = AudioTagWriter.ReadArtworkDetails(track.Location);
                        var row = art == null ? new ArtworkScanRow(track.Id, ticks, file.Length, 0, 0, 0, "", "", 0)
                            : new ArtworkScanRow(track.Id, ticks, file.Length, art.Data.Length, art.Info?.Width ?? 0, art.Info?.Height ?? 0, art.Info?.Format ?? "", art.Hash, -1);
                        rows[i] = row; fresh.Add(row); Interlocked.Increment(ref reread);
                    }
                    // A file TagLib can't make sense of, whatever it throws, is counted and skipped rather than stopping the check.
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { Interlocked.Increment(ref unreadable); }
                    finally
                    {
                        var done = Interlocked.Increment(ref completed);
                        if (done % 50 == 0) progress?.Report(new(done, tracks.Length, $"Reading artwork {done:N0} of {tracks.Length:N0}: {Path.GetFileName(track.Location)}"));
                    }
                    return ValueTask.CompletedTask;
                });
            }
            // What was read is kept even when the check is cancelled part way through a batch.
            finally { store.SaveArtworkScans(fresh.ToArray()); }
        }
        progress?.Report(new(tracks.Length, tracks.Length, "Grouping covers by album…"));

        return (tracks, rows, missing, unreadable, reread);
    }

    public sealed record MissingAlbum(string Album, string Artist, ArtworkScanTrack[] Songs, string? ExistingCoverPath)
    {
        public string DisplayName => Album.Length == 0 ? Path.GetFileName(Songs[0].Location) : Album;
        public override string ToString() => $"{Artist} - {DisplayName} ({Songs.Length:N0} missing)";
    }

    public async Task<(MissingAlbum[] Albums, int Skipped)> FindMissingAsync(IReadOnlyCollection<long> trackIds, IProgress<ArtworkScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trackIds);
        if (trackIds.Count == 0) return ([], 0);
        var (tracks, rows, missing, unreadable, _) = await ReadCoversAsync(progress, cancellationToken, trackIds);
        var albums = tracks.Select((track, i) => (Track: track, Row: rows[i]))
            .Where(x => x.Row != null)
            .GroupBy(x => (x.Track.Album.Trim().ToUpperInvariant(), AlbumArtist(x.Track).ToUpperInvariant(), x.Track.Compilation,
                // Keep untagged files separate so one image cannot be applied to unrelated songs.
                string.IsNullOrWhiteSpace(x.Track.Album) ? x.Track.Id : 0))
            .Where(g => g.Any(x => x.Row!.Hash.Length == 0))
            .Select(g => new MissingAlbum(g.First().Track.Album.Trim(), AlbumArtist(g.First().Track),
                g.Where(x => x.Row!.Hash.Length == 0).Select(x => x.Track).ToArray(),
                g.FirstOrDefault(x => x.Row!.Hash.Length > 0).Track?.Location))
            .OrderBy(a => a.Artist).ThenBy(a => a.Album).ToArray();
        return (albums, missing + unreadable);
    }

    public async Task<ArtworkScanReport> ScanAsync(IProgress<ArtworkScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var (tracks, rows, missing, unreadable, reread) = await ReadCoversAsync(progress, cancellationToken);
        // One group per album and cover; an album with different covers on some tracks has several.
        var groups = tracks.Select((track, i) => (Track: track, Row: rows[i]))
            .Where(x => x.Row is { Hash.Length: > 0 } row && Rules.Flagged(row.PictureBytes, row.Width, row.Height, row.Format) && row.OptimizedBytes != 0)
            .GroupBy(x => (Album: x.Track.Album.Trim().ToUpperInvariant(), Artist: AlbumArtist(x.Track).ToUpperInvariant(), x.Row!.Hash))
            .ToArray();
        // Each distinct cover is made smaller once, to learn its real new size, a few at a time. What is learned is saved as it goes, so a cancelled
        // check keeps it, and a cover shared by several albums is encoded only once.
        var estimates = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        foreach (var group in groups) foreach (var x in group) if (x.Row!.OptimizedBytes > 0) estimates[x.Row.Hash] = x.Row.OptimizedBytes;
        var pending = groups.Where(g => !estimates.ContainsKey(g.Key.Hash)).GroupBy(g => g.Key.Hash)
            .Select(h => (Hash: h.Key, Album: h.First().First().Track.Album, Locations: h.SelectMany(g => g.Select(x => x.Track.Location)).Take(3).ToArray())).ToArray();
        var tried = 0;
        for (var start = 0; start < pending.Length; start += 200)
        {
            var slice = pending.AsSpan(start, Math.Min(200, pending.Length - start)).ToArray();
            await Parallel.ForEachAsync(slice, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 6), CancellationToken = cancellationToken }, (cover, _) =>
            {
                // A cover that couldn't be read just now (a share dropped, a file in use) is tried again next time; only one the encoder declined is remembered.
                var (read, smaller) = Encode(cover.Locations, cover.Hash);
                if (read) estimates[cover.Hash] = smaller?.Length ?? 0;
                var done = Interlocked.Increment(ref tried);
                progress?.Report(new(done, pending.Length, $"Trying smaller covers {done:N0} of {pending.Length:N0}: {cover.Album}"));
                return ValueTask.CompletedTask;
            });
            var finished = slice.Select(cover => cover.Hash).Where(estimates.ContainsKey).ToHashSet(StringComparer.Ordinal);
            store.SaveArtworkScans(groups.Where(g => finished.Contains(g.Key.Hash)).SelectMany(g => g).Select(x => x.Row! with { OptimizedBytes = estimates[x.Row!.Hash] }).ToArray());
        }
        var candidates = new List<ArtworkCandidate>();
        foreach (var group in groups)
        {
            var first = group.First().Row!;
            if (!estimates.TryGetValue(first.Hash, out var optimized)) continue;
            if (!Rules.Worthwhile(first.PictureBytes, optimized)) continue;
            var track = group.First().Track;
            candidates.Add(new ArtworkCandidate
            {
                Album = track.Album, Artist = AlbumArtist(track), Hash = first.Hash, Format = first.Format, Width = first.Width, Height = first.Height,
                Bytes = first.PictureBytes, OptimizedBytes = optimized, Tracks = group.Select(x => (x.Track.Id, x.Track.Location)).ToArray(),
            });
        }
        var withArt = rows.Where(r => r is { Hash.Length: > 0 }).ToArray();
        return new ArtworkScanReport(candidates.OrderByDescending(c => c.Saving).ToArray(), tracks.Length - missing - unreadable, withArt.Length, withArt.Sum(r => r!.PictureBytes), missing, unreadable, reread);
    }

    static string AlbumArtist(ArtworkScanTrack track) =>
        track.AlbumArtist.Trim() is { Length: > 0 } albumArtist ? albumArtist : track.Compilation ? "Various Artists" : track.Artist.Trim();

    /// <summary>The cover made smaller, from the first of <paramref name="locations"/> that still holds the cover with <paramref name="hash"/>.
    /// <c>Read</c> is false when none of them could be read, so nothing is known yet; <c>Smaller</c> is null when the encoder declined the cover.</summary>
    (bool Read, byte[]? Smaller) Encode(IEnumerable<string> locations, string hash)
    {
        foreach (var location in locations.Take(3))
        {
            EmbeddedArtwork? art;
            try { art = AudioTagWriter.ReadArtworkDetails(location); }
            catch (Exception ex) when (ex is not OperationCanceledException) { continue; }
            if (art?.Hash != hash) continue;
            return (true, encoder(art.Data, Rules.TargetSide, Rules.Quality));
        }
        return (false, null);
    }

    /// <summary>
    /// Rewrites each candidate's cover in every one of its tracks. Each file is changed through a copy that is checked before it replaces the original,
    /// and only while it still holds the cover that was scanned. <paramref name="backupFolder"/>, when given, keeps one copy of each original cover.
    /// <paramref name="changeFile"/> runs each file's change, so the player can let go of a file it is playing.
    /// </summary>
    public async Task<ArtworkOptimizeResult> OptimizeAsync(IReadOnlyList<ArtworkCandidate> candidates, string? backupFolder, Action<string, Action> changeFile,
        IProgress<ArtworkOptimizeProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        int files = 0, covers = 0, done = 0; long saved = 0; var cancelled = false;
        var errors = new List<string>();
        var total = candidates.Sum(c => c.Tracks.Count);
        await Task.Run(() =>
        {
            foreach (var candidate in candidates)
            {
                if (cancellationToken.IsCancellationRequested) { cancelled = true; break; }
                progress?.Report(new(done, total, $"Optimizing {candidate.Album}"));
                byte[]? original = null, smaller = null;
                foreach (var (_, location) in candidate.Tracks.Take(3))
                {
                    try { if (AudioTagWriter.ReadArtworkDetails(location) is { } art && art.Hash == candidate.Hash) { original = art.Data; break; } }
                    catch (Exception ex) when (ex is not OperationCanceledException) { }
                }
                if (original != null) smaller = encoder(original, Rules.TargetSide, Rules.Quality);
                if (original == null || smaller == null || !Rules.Worthwhile(original.Length, smaller.Length))
                {
                    errors.Add($"{candidate.Album}: the cover couldn't be read or made smaller; it was left as it was.");
                    done += candidate.Tracks.Count; continue;
                }
                if (backupFolder != null)
                {
                    try
                    {
                        Directory.CreateDirectory(backupFolder);
                        var backup = Path.Combine(backupFolder, candidate.Hash + (candidate.Format switch { "PNG" => ".png", "BMP" => ".bmp", _ => ".jpg" }));
                        if (!File.Exists(backup)) File.WriteAllBytes(backup, original);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        errors.Add($"{candidate.Album}: the original cover couldn't be backed up ({ex.Message}); it was left as it was.");
                        done += candidate.Tracks.Count; continue;
                    }
                }
                var smallerHash = AudioTagWriter.HashPicture(smaller);
                var info = ImageHeader.Read(smaller);
                var changed = false; var rows = new List<ArtworkScanRow>();
                foreach (var (id, location) in candidate.Tracks)
                {
                    if (cancellationToken.IsCancellationRequested) { cancelled = true; break; }
                    progress?.Report(new(done, total, $"Optimizing {candidate.Album}: {Path.GetFileName(location)}"));
                    try
                    {
                        var before = new FileInfo(location).Length;
                        changeFile(location, () => AudioTagWriter.ReplaceArtwork(location, candidate.Hash, smaller));
                        var after = new FileInfo(location);
                        saved += before - after.Length; files++; changed = true;
                        store.SetTrackFileSize(id, after.Length);
                        rows.Add(new ArtworkScanRow(id, after.LastWriteTimeUtc.Ticks, after.Length, smaller.Length, info?.Width ?? 0, info?.Height ?? 0, info?.Format ?? "JPEG", smallerHash, smaller.Length));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { errors.Add($"{Path.GetFileName(location)}: {ex.Message}"); }
                    done++;
                }
                store.SaveArtworkScans(rows);
                if (changed) covers++;
                if (cancelled) break;
            }
        }, CancellationToken.None);
        return new ArtworkOptimizeResult(files, covers, saved, cancelled, errors);
    }
}
