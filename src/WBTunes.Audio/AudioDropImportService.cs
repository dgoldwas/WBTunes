using WBTunes.Core;

namespace WBTunes.Audio;

public sealed record AudioDropProgress(string Phase, string Message, int Completed, int Total);
public sealed record AudioDropResult(int Imported, int Existing, int AddedToPlaylist, int SkippedPlaylist, int Unsupported, int Failed, bool Cancelled, string LogPath);

/// <summary>Imports Explorer drops and reuses existing library identities. Source files stay untouched unless they are already inside the managed folder, where they move to their organized path.</summary>
public sealed class AudioDropImportService(LibraryStore store, string mediaRoot, bool manageFiles, string journalDirectory, string logDirectory)
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".mp2", ".m4a", ".m4b", ".m4p", ".aac", ".flac", ".wav", ".aif", ".aiff", ".wma", ".ogg", ".opus", ".ape", ".wv", ".mpc", ".mka", ".ac3" };
    public async Task<AudioDropResult> ImportAsync(IEnumerable<string> droppedPaths, long? playlistId = null,
        IProgress<AudioDropProgress>? progress = null, CancellationToken cancellationToken = default,
        Action<string, long>? onTrack = null)
    {
        Directory.CreateDirectory(logDirectory);
        var logPath = Path.Combine(logDirectory, $"audio-drop-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");
        using var log = new StreamWriter(logPath, false, System.Text.Encoding.UTF8) { AutoFlush = true };
        var files = new List<string>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pendingDirectories = new Stack<string>(); int unsupported = 0, failed = 0, imported = 0, existing = 0, added = 0, skippedPlaylist = 0;
        void Error(string message) { failed++; log.WriteLine(message); }
        void FileCandidate(string path)
        {
            var full = Path.GetFullPath(path); if (!seen.Add(full)) return;
            if (!Extensions.Contains(Path.GetExtension(full))) { unsupported++; log.WriteLine($"Unsupported file: {full}"); return; }
            files.Add(full);
        }
        try
        {
            progress?.Report(new("Scan", "Scanning dropped folders…", 0, 0));
            foreach (var path in droppedPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var full = Path.GetFullPath(path);
                    if (Directory.Exists(full)) pendingDirectories.Push(full);
                    else if (File.Exists(full)) FileCandidate(full);
                    else Error($"Dropped path not found or inaccessible: {full}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { Error($"Cannot inspect {path}: {ex.Message}"); }
            }
            while (pendingDirectories.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested(); var directory = pendingDirectories.Pop();
                if (!directories.Add(directory)) continue;
                try
                {
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) { Error($"Skipped linked directory: {directory}"); continue; }
                    foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            var attributes = File.GetAttributes(entry);
                            if ((attributes & FileAttributes.ReparsePoint) != 0) { Error($"Skipped linked path: {entry}"); continue; }
                            var previousCount = files.Count;
                            if ((attributes & FileAttributes.Directory) != 0) pendingDirectories.Push(entry); else FileCandidate(entry);
                            if (files.Count != previousCount && files.Count % 250 == 0) progress?.Report(new("Scan", $"Scanning dropped folders… {files.Count:N0} audio files found", 0, 0));
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { Error($"Cannot inspect {entry}: {ex.Message}"); }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { Error($"Cannot read folder {directory}: {ex.Message}"); }
            }
            files.Sort(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < files.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested(); var path = files[index];
                progress?.Report(new("Import audio", $"Importing {Path.GetFileName(path)}", index, files.Count));
                try
                {
                    var id = store.FindTrackIdByLocation(path);
                    if (id.HasValue) existing++;
                    else
                    {
                        var m = await AudioMetadata.ReadAsync(path, cancellationToken).ConfigureAwait(false);
                        var track = new Track { Title = string.IsNullOrWhiteSpace(m.Title) ? Path.GetFileNameWithoutExtension(path) : m.Title, Artist = m.Artist, AlbumArtist = m.AlbumArtist, Album = m.Album, Genre = m.Genre, Composer = m.Composer, Grouping = m.Grouping, TrackNumber = m.TrackNumber, DiscNumber = m.DiscNumber, Year = m.Year, DurationMs = m.DurationMs, BitRateKbps = m.BitRateKbps, SampleRate = m.SampleRate, Kind = m.DescribeKind(path), Location = path, SourceLocation = path, DateAdded = DateTime.UtcNow };
                        if (manageFiles)
                        {
                            if (string.IsNullOrWhiteSpace(mediaRoot)) throw new InvalidOperationException("Choose a managed music folder in Preferences.");
                            var organizer = new FileOrganizer();
                            var plan = organizer.Preview(new[] { new OrganizeTrack(-1, path, track.Title, track.Artist, track.Album, track.AlbumArtist, track.TrackNumber, track.DiscNumber, track.Compilation) }, mediaRoot);
                            var locations = await organizer.ApplyAsync(plan, journalDirectory, cancellationToken).ConfigureAwait(false);
                            track.Location = locations[-1];
                        }
                        id = store.UpsertLocalTrack(track); imported++;
                        if (manageFiles && ManagedImportMove.Complete(store, mediaRoot, path, track.Location) is { } problem) Error(problem);
                    }
                    if (playlistId.HasValue) { var result = store.AddNewTracksToPlaylist(playlistId.Value, new[] { id.Value }); added += result.Added; skippedPlaylist += result.Skipped; }
                    onTrack?.Invoke(path, id.Value);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Error($"Could not import {path}: {ex.Message}"); }
                finally { progress?.Report(new("Import audio", $"Imported {index + 1:N0} of {files.Count:N0}", index + 1, files.Count)); }
            }
            log.WriteLine($"Completed: {imported} imported, {existing} existing, {added} playlist entries, {unsupported} unsupported, {failed} failed.");
            return new(imported, existing, added, skippedPlaylist, unsupported, failed, false, logPath);
        }
        catch (OperationCanceledException)
        {
            log.WriteLine("Canceled; completed imports and playlist additions were retained.");
            return new(imported, existing, added, skippedPlaylist, unsupported, failed, true, logPath);
        }
        catch (Exception ex) { log.WriteLine($"Import stopped: {ex}"); throw; }
    }
}
