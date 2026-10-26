using WBTunes.Core;

namespace WBTunes.Audio;

public sealed record ConsolidationPlan(IReadOnlyList<OrganizeItem> Items, IReadOnlyList<string> Missing);
public sealed record ConsolidationProgress(int Completed, int Total, string Message);
public sealed record ConsolidationResult(int Copied, int AlreadyOrganized, int Failed, bool Cancelled, IReadOnlyList<string> Errors);

/// <summary>Plans the whole catalog and commits each verified copy independently.</summary>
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
        int copied = 0, already = 0, failed = 0;
        var errors = new List<string>();
        for (var i = 0; i < plan.Items.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested) return new(copied, already, failed, true, errors);
            var item = plan.Items[i];
            progress?.Report($"Consolidating {i + 1:N0} of {plan.Items.Count:N0}: {Path.GetFileName(item.Source)}");
            try
            {
                var track = store.GetTrack(item.TrackId) ?? throw new IOException("Track is no longer in the library.");
                if (!string.Equals(Path.GetFullPath(track.Location), Path.GetFullPath(item.Source), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The track location changed since the preview; run consolidation again.");
                if (item.AlreadyOrganized) { already++; continue; }
                await organizer.ApplyAsync(new[] { item }, journalDirectory, cancellationToken).ConfigureAwait(false);
                // Once the verified copy exists, update the catalog even if cancellation was requested.
                if (string.IsNullOrWhiteSpace(track.SourceLocation)) track.SourceLocation = track.Location;
                track.Location = item.Destination;
                store.SaveTrack(track);
                copied++;
            }
            catch (OperationCanceledException) { return new(copied, already, failed, true, errors); }
            catch (Exception ex) { failed++; if (errors.Count < 10) errors.Add($"{Path.GetFileName(item.Source)}: {ex.Message}"); }
            finally { if (!cancellationToken.IsCancellationRequested) itemProgress?.Report(new(i + 1, plan.Items.Count, $"Consolidating: {Path.GetFileName(item.Source)}")); }
        }
        return new(copied, already, failed, false, errors);
    }
}
