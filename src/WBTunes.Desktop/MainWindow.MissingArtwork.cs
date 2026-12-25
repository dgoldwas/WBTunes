using System.IO;
using System.Windows;
using WBTunes.Audio;
using WBTunes.Core;

namespace WBTunes.Desktop;

public partial class MainWindow
{
    async void MissingArtwork_Click(object sender, RoutedEventArgs e)
    {
        await RunJob("Checking for missing artwork…", async () =>
        {
            var service = new ArtworkCleanupService(store, ArtworkCleanupWindow.Encode);
            var token = JobToken;
            var operation = jobSerial;
            var progress = new Progress<ArtworkScanProgress>(p =>
            {
                if (operation == jobSerial) SetJobProgress("Artwork", p.Message, p.Completed, p.Total);
            });
            var (albums, skipped) = await Task.Run(() => service.FindMissingAsync(progress, token), token);
            token.ThrowIfCancellationRequested();
            if (albums.Length == 0)
            {
                ShowNotice($"No missing artwork found on named albums. Skipped {skipped:N0} missing or unreadable files.", skipped > 0);
                return;
            }
            var dialog = new MissingArtworkWindow(this, albums, skipped, SaveMissingArtworkAsync);
            dialog.ShowDialog();
        });
    }

    async Task<List<ArtworkScanTrack>> SaveMissingArtworkAsync(ArtworkCleanupService.MissingAlbum album, byte[] image)
    {
        var failed = new List<ArtworkScanTrack>();
        var errors = new List<string>();
        var saved = new List<ArtworkScanTrack>();
        await Task.Run(() =>
        {
            foreach (var song in album.Songs)
            {
                try
                {
                    if (store.GetTrack(song.Id)?.Location != song.Location) throw new IOException("The song moved. Scan again.");
                    player.ReleaseSourceWhile(song.Location, () => { AudioTagWriter.AddMissingArtwork(song.Location, image); return null; });
                    saved.Add(song);
                }
                catch (Exception ex)
                {
                    failed.Add(song);
                    errors.Add($"{Path.GetFileName(song.Location)} — {ex.Message}");
                    continue;
                }
                try { store.SetTrackFileSize(song.Id, new FileInfo(song.Location).Length); }
                catch (Exception ex) { errors.Add($"Could not update the file size for {song.Location}. {ex.Message}"); }
            }
        });
        if (saved.Count > 0)
        {
            await InvalidateCoversAsync(saved.Select(s => s.Location));
            albumArt.Clear();
            discover?.InvalidateArtwork();
            if (current != null && saved.Any(s => s.Id == current.Id)) SetPlayerArtwork(image);
        }
        if (errors.Count > 0)
            MessageBox.Show(OwnedWindows.OfType<MissingArtworkWindow>().FirstOrDefault() ?? (Window)this,
                string.Join(Environment.NewLine, errors.Take(5)), "Artwork problems", MessageBoxButton.OK, MessageBoxImage.Warning);
        return failed;
    }
}
