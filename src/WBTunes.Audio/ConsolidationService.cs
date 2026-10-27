using WBTunes.Core;
using System.Security.Cryptography;

namespace WBTunes.Audio;

public sealed record ConsolidationPlan(IReadOnlyList<OrganizeItem> Items, IReadOnlyList<string> Missing);
public sealed record ConsolidationProgress(int Completed, int Total, string Message);
public sealed record ConsolidationResult(int Copied, int AlreadyOrganized, int Failed, bool Cancelled, IReadOnlyList<string> Errors, int RemovedOriginals = 0, int RetainedOriginals = 0);

/// <summary>Moves verified files into the managed library while protecting referenced or changed originals.</summary>
public sealed class ConsolidationService
{
    private readonly LibraryStore store;
    private readonly string journalDirectory;
    private readonly FileOrganizer organizer = new();
    public ConsolidationService(LibraryStore store, string journalDirectory) { this.store = store; this.journalDirectory = journalDirectory; }

    public ConsolidationPlan Plan(string root, CancellationToken cancellationToken = default)
    {
        var tracks = new List<OrganizeTrack>();
        var missing = new List<string>();
        const int batchSize = 10000;
        for (var offset = 0; ; offset += batchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = store.QueryTracks(new TrackQuery { Limit = batchSize, Offset = offset });
            foreach (var track in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(track.Location) || !File.Exists(track.Location)) { missing.Add($"{track.Title}: {track.Location}"); continue; }
                tracks.Add(new(track.Id, track.Location, track.Title, track.Artist, track.Album, track.AlbumArtist, track.TrackNumber, track.DiscNumber, track.Compilation));
            }
            if (batch.Count < batchSize) break;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new(organizer.Preview(tracks, root), missing);
    }

    public async Task<ConsolidationResult> ApplyAsync(ConsolidationPlan plan, IProgress<string>? progress = null, CancellationToken cancellationToken = default, IProgress<ConsolidationProgress>? itemProgress = null)
    {
        int copied = 0, already = 0, failed = 0, removed = 0, retained = 0;
        bool cancelled = false;
        var errors = new List<string>();
        var originals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Candidate(string? source, string destination)
        {
            if (!string.IsNullOrWhiteSpace(source) && !string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase) && File.Exists(source))
                originals[Path.GetFullPath(source)] = Path.GetFullPath(destination);
        }
        for (var i = 0; i < plan.Items.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested) { cancelled = true; break; }
            var item = plan.Items[i];
            progress?.Report($"Consolidating {i + 1:N0} of {plan.Items.Count:N0}: {Path.GetFileName(item.Source)}");
            try
            {
                var track = store.GetTrack(item.TrackId) ?? throw new IOException("Track is no longer in the library.");
                if (!string.Equals(Path.GetFullPath(track.Location), Path.GetFullPath(item.Source), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The track location changed since the preview; run consolidation again.");
                if (item.AlreadyOrganized) { Candidate(track.SourceLocation, track.Location); already++; continue; }
                await organizer.ApplyAsync(new[] { item }, journalDirectory, cancellationToken).ConfigureAwait(false);
                // Commit the verified copy before considering deletion, even if cancellation was requested.
                if (string.IsNullOrWhiteSpace(track.SourceLocation)) track.SourceLocation = track.Location;
                track.Location = item.Destination;
                store.SaveTrack(track);
                Candidate(item.Source, item.Destination); Candidate(track.SourceLocation, item.Destination);
                copied++;
            }
            catch (OperationCanceledException) { cancelled = true; break; }
            catch (Exception ex) { failed++; if (errors.Count < 20) errors.Add($"{Path.GetFileName(item.Source)}: {ex.Message}"); }
            finally { if (!cancellationToken.IsCancellationRequested) itemProgress?.Report(new(i + 1, plan.Items.Count, $"Consolidating: {Path.GetFileName(item.Source)}")); }
        }
        if (cancelled)
        {
            retained = originals.Count;
            if (retained > 0 && errors.Count < 20) errors.Add("Original files were retained because consolidation was cancelled; run it again to finish cleanup.");
            return new(copied, already, failed, true, errors, removed, retained);
        }
        var checkedOriginals = 0;
        foreach (var (source, destination) in originals)
        {
            try
            {
                if (cancellationToken.IsCancellationRequested) { cancelled = true; retained += originals.Count - checkedOriginals; if (errors.Count < 20) errors.Add("Remaining original files were retained because consolidation was cancelled."); break; }
                if (!File.Exists(source)) continue;
                if (store.HasTrackAtLocation(source)) { retained++; if (errors.Count < 20) errors.Add($"Original retained because another track uses it: {source}"); continue; }
                using (var original = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true))
                using (var copy = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true))
                {
                    var originalHash = await SHA256.HashDataAsync(original, cancellationToken);
                    var copyHash = await SHA256.HashDataAsync(copy, cancellationToken);
                    if (original.Length != copy.Length || !CryptographicOperations.FixedTimeEquals(originalHash, copyHash))
                    { retained++; if (errors.Count < 20) errors.Add($"Original retained because it differs from its managed copy: {source}"); continue; }
                }
                File.Delete(source); removed++;
            }
            catch (OperationCanceledException) { cancelled = true; retained += originals.Count - checkedOriginals; if (errors.Count < 20) errors.Add("Remaining original files were retained because consolidation was cancelled."); break; }
            catch (Exception ex) { retained++; if (errors.Count < 20) errors.Add($"Original retained: {source}: {ex.Message}"); }
            finally
            {
                checkedOriginals++;
                var message = $"Removing verified originals {checkedOriginals:N0} of {originals.Count:N0}";
                progress?.Report(message);
                itemProgress?.Report(new(checkedOriginals, originals.Count, message));
            }
        }
        return new(copied, already, failed, cancelled, errors, removed, retained);
    }
}
