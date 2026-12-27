using System.IO;
using System.Windows;
using WBTunes.Audio;
using WBTunes.Core;

namespace WBTunes.Desktop;

public partial class MainWindow
{
    async void CleanUpAlbums_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            IReadOnlyList<Track>? tracks = null;
            if (!RemoteView && AlbumPaging && VisualLibraryHost.Visibility == Visibility.Visible)
                tracks = await visualLibrary!.FocusedTracksAsync();
            else if (!RemoteView && TracksView.Visibility == Visibility.Visible)
                tracks = await CleanUpSelectionAsync();
            await CleanUpAlbumsAsync(tracks ?? []);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Report(ex); }
    }

    /// <summary>The selected songs, or every song in the list once the whole page is selected. Songs shows one page at a time,
    /// so stopping at its end would silently leave out the albums after it. The preview still shows every move first.</summary>
    async Task<IReadOnlyList<Track>> CleanUpSelectionAsync()
    {
        if (allResultsSelected || !CanSelectAllResults) return Selection();
        var query = Query(false);
        return await Task.Run(() => store.QueryTracks(query).ToList());
    }

    /// <summary>Gives the songs' albums, and any others sharing their folders, a folder each inside the managed folder.</summary>
    async Task CleanUpAlbumsAsync(IReadOnlyList<Track> tracks)
    {
        if (RemoteView || tracks.Count == 0)
        {
            Status.Text = "Select local songs or an album to clean up its folder.";
            return;
        }
        var ids = tracks.Select(track => track.Id).Distinct().ToArray();
        await CleanUpFoldersAsync((root, token) => AlbumFolderCleanup.Read(store, root, ids, token), "These albums are already organized.", finishFolder: false);
    }

    // The whole library whatever is selected or filtered, like Consolidate Library.
    async void CleanUpAllAlbums_Click(object sender, RoutedEventArgs e)
    {
        try { await CleanUpFoldersAsync((root, token) => AlbumFolderCleanup.ReadShared(store, root, token), "Every album in your managed folder already has its own folder with its full name.", finishFolder: true); }
        catch (Exception ex) { Report(ex); }
    }

    /// <param name="finishFolder">Cancel stops after the current folder. A half-separated one no longer looks shared, so another library-wide run would miss it.</param>
    async Task CleanUpFoldersAsync(Func<string, CancellationToken, AlbumFolderCleanup> readFolders, string nothingToDo, bool finishFolder)
    {
        await RunJob("Checking album folders…", async () =>
        {
            var token = JobToken; var root = jobMediaRoot;
            var (cleanup, chosenOnly, everything) = await Task.Run(() =>
            {
                var read = readFolders(root, token);
                return (read, read.Plan(includeOthers: false), read.Plan(includeOthers: true));
            }, token);
            if (everything.Moves.Count == 0)
            {
                ShowNotice(cleanup.Outside > 0 && cleanup.Tracks.Count == 0 ? $"These songs are outside {cleanup.Root}, so they were left where they are. To bring them in, select them in Songs and choose Organize files…"
                    : cleanup.Missing.Count > 0 ? $"Nothing to move. {cleanup.Missing.Count:N0} files in the library are missing from disk." : nothingToDo, warning: cleanup.Missing.Count > 0);
                return;
            }
            var dialog = new AlbumCleanupWindow(this, cleanup, chosenOnly, everything);
            if (dialog.ShowDialog() != true) return;
            var moves = dialog.Plan.Moves; var journals = Path.Combine(App.DataDirectory, "journals");
            var operation = jobSerial;
            IProgress<int> progress = new Progress<int>(done => { if (operation == jobSerial) SetJobProgress("Clean up", "Moving and verifying audio files…", done, moves.Count); });
            progress.Report(0);
            var problems = new List<string>(); var finished = 0; var canceled = false;
            var stop = finishFolder ? lifetime.Token : token;
            await Task.Run(() =>
            {
                try
                {
                    foreach (var folder in dialog.Plan.Batches())
                    {
                        token.ThrowIfCancellationRequested();
                        foreach (var move in folder)
                        {
                            stop.ThrowIfCancellationRequested();
                            if (AlbumFolderCleanup.Apply(store, move, journals, ChangeTrackFile, stop) is { } problem) problems.Add(problem); else finished++;
                            progress.Report(finished + problems.Count);
                        }
                    }
                }
                catch (OperationCanceledException) { canceled = true; }
            });
            var result = $"{(canceled ? "Cleanup canceled. " : "")}{(finished == 1 ? "1 file" : $"{finished:N0} files")} cleaned up.";
            if (problems.Count > 0) result += $" {(problems.Count == 1 ? "1 needs" : $"{problems.Count:N0} need")} attention:\n{string.Join("\n", problems.Take(5))}";
            ShowNotice(result, warning: problems.Count > 0);
        });
    }
}
