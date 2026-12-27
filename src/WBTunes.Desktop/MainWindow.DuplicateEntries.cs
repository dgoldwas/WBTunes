using System.IO;
using System.Text.Json;
using System.Windows;
using WBTunes.Core;

namespace WBTunes.Desktop;

public partial class MainWindow
{
    /// <summary>Finds songs the library lists more than once for the same audio file and merges the ones chosen.</summary>
    async void FindDuplicateEntries_Click(object sender, RoutedEventArgs e)
    {
        try { await inlineSaves; }
        catch (Exception ex) { Report(ex); return; }
        await RunJob("Looking for duplicate entries…", async () =>
        {
            var duplicates = await Task.Run(store.GetDuplicateEntries);
            if (duplicates.Count == 0) { ShowNotice("No duplicate entries. Every audio file is in your library once."); return; }
            var dialog = new DuplicateEntriesWindow(this, duplicates);
            if (dialog.ShowDialog() != true) return;
            CancelJob.IsEnabled = false;
            var chosen = dialog.Chosen;
            var replaced = await Task.Run(() =>
            {
                var merged = store.MergeDuplicateEntries(chosen);
                LogMergedEntries(chosen, merged);
                return merged;
            });
            FollowMergedEntries(replaced);
            ShowNotice($"Merged duplicate entries: {(replaced.Count == 1 ? "1 extra entry" : $"{replaced.Count:N0} extra entries")} removed. Audio files weren't changed.");
        });
    }

    /// <summary>Records what each removed entry held. The merge is already done, so a log that can't be written doesn't undo it.</summary>
    static void LogMergedEntries(IReadOnlyList<DuplicateEntry> chosen, IReadOnlyDictionary<long, long> replaced)
    {
        try
        {
            var journals = Directory.CreateDirectory(Path.Combine(App.DataDirectory, "journals")).FullName;
            File.AppendAllLines(Path.Combine(journals, "merged-entries.jsonl"), chosen.SelectMany(entry => entry.Others.Where(other => replaced.ContainsKey(other.Id))
                .Select(removed => JsonSerializer.Serialize(new { utc = DateTime.UtcNow, kept = entry.Keep, removed }))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Points the queue and the playing song at the entries that remain, so playback carries on and its play is still counted.</summary>
    internal void FollowMergedEntries(IReadOnlyDictionary<long, long> replaced)
    {
        if (sharedPlaybackClient == null)
        {
            queue = queue.Select(entry => replaced.TryGetValue(entry.TrackId, out var id) ? entry with { TrackId = id } : entry).ToArray();
            if (current != null && replaced.TryGetValue(current.Id, out var kept)) current.Id = kept;
            if (NowPlayingOpen) RefreshNowPlayingQueue();
        }
        foreach (var (playback, playing) in playbackTracks.ToArray())
            if (replaced.TryGetValue(playing.TrackId, out var id)) playbackTracks[playback] = playing with { TrackId = id };
    }
}
