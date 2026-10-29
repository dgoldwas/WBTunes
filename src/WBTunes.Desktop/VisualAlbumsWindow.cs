using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WBTunes.Audio;
using WBTunes.Core;

namespace WBTunes.Desktop;

// The gallery holds a snapshot of the filters active when it was opened.
internal sealed class VisualAlbumsWindow : Window
{
    readonly LibraryStore store;
    readonly TrackQuery baseQuery;
    readonly bool groupCompilations;
    readonly Func<TrackQuery, QueueEntry, Task> play;
    readonly StackPanel root = new();
    readonly WrapPanel cards = new();
    readonly TextBlock heading = new() { FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
    readonly TextBlock status = new() { Margin = new Thickness(0, 10, 0, 0) };
    readonly Button previous = new() { Content = "← Previous", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6) };
    readonly Button next = new() { Content = "Next →", Padding = new Thickness(12, 6, 12, 6) };
    readonly CancellationTokenSource lifetime = new();
    int offset, generation;
    readonly SemaphoreSlim artworkGate = new(4);
    const int PageSize = 60;

    public VisualAlbumsWindow(LibraryStore store, TrackQuery query, bool groupCompilations, Func<TrackQuery, QueueEntry, Task> play)
    {
        this.store = store; baseQuery = query; this.groupCompilations = groupCompilations; this.play = play;
        Title = "Album gallery — WBTunes"; Width = 1050; Height = 760; MinWidth = 550; MinHeight = 400;
        Background = new SolidColorBrush(Color.FromRgb(24, 24, 24)); Foreground = Brushes.White;
        var outer = new DockPanel { Margin = new Thickness(24) }; Content = outer;
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top); outer.Children.Add(top);
        top.Children.Add(heading);
        top.Children.Add(new TextBlock { Text = "Albums from the library and filters selected when you opened this window", Foreground = Brushes.Silver, Margin = new Thickness(0, 0, 0, 14) });
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root }; outer.Children.Add(scroll);
        Loaded += async (_, _) => await ShowAlbumsAsync();
        Closed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
        previous.Click += async (_, _) => { offset = Math.Max(0, offset - PageSize); await ShowAlbumsAsync(); };
        next.Click += async (_, _) => { offset += PageSize; await ShowAlbumsAsync(); };
    }
    async Task ShowAlbumsAsync()
    {
        var token = lifetime.Token; var request = ++generation;
        heading.Text = "Your albums"; root.Children.Clear(); cards.Children.Clear(); root.Children.Add(cards);
        var navigation = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        navigation.Children.Add(previous); navigation.Children.Add(next); root.Children.Add(navigation); root.Children.Add(status);
        status.Text = "Loading albums…"; previous.IsEnabled = next.IsEnabled = false;
        try
        {
            var albums = await Task.Run(() => store.QueryVisualAlbums(baseQuery, offset, PageSize + 1, groupCompilations, token), token);
            if (token.IsCancellationRequested || request != generation) return;
            previous.IsEnabled = offset > 0; next.IsEnabled = albums.Count > PageSize;
            status.Text = albums.Count == 0 ? "No albums match these filters." : $"Albums {offset + 1:N0}–{offset + Math.Min(PageSize, albums.Count):N0}";
            foreach (var album in albums.Take(PageSize))
            {
                var cover = new Image { Width = 144, Height = 144, Stretch = Stretch.UniformToFill };
                var panel = new StackPanel();
                var frame = new Border { Width = 144, Height = 144, Background = new SolidColorBrush(Color.FromRgb(62, 62, 62)), Child = cover, ClipToBounds = true };
                panel.Children.Add(frame);
                panel.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(album.Album) ? "Unknown album" : album.Album, Width = 144, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 8, 0, 0) });
                panel.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(album.Artist) ? "Unknown artist" : album.Artist, Width = 144, Foreground = Brushes.Silver, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) });
                var button = new Button { Content = panel, Padding = new Thickness(12), Margin = new Thickness(0, 0, 12, 12), Background = new SolidColorBrush(Color.FromRgb(40, 40, 40)), BorderThickness = new Thickness(0), ToolTip = $"{album.TrackCount:N0} tracks" };
                button.Click += async (_, _) => await ShowAlbumAsync(album);
                cards.Children.Add(button);
                _ = LoadArtworkAsync(album.ArtworkPath, cover, request, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) status.Text = "Could not load albums: " + ex.Message; }
    }
    async Task LoadArtworkAsync(string path, Image target, int request, CancellationToken token)
    {
        try
        {
            await artworkGate.WaitAsync(token);
            BitmapImage? bitmap;
            try { bitmap = await Task.Run(() => {
                token.ThrowIfCancellationRequested(); var bytes = AudioTagWriter.ReadArtwork(path); if (bytes == null) return null;
                using var stream = new MemoryStream(bytes); var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 288; image.StreamSource = stream; image.EndInit(); image.Freeze(); return image;
            }, token); } finally { artworkGate.Release(); }
            if (!token.IsCancellationRequested && request == generation) target.Source = bitmap;
        }
        catch (Exception) { /* Missing or unreadable artwork keeps its placeholder. */ }
    }
    async Task ShowAlbumAsync(LibraryStore.VisualAlbum album)
    {
        var token = lifetime.Token; var request = ++generation;
        heading.Text = string.IsNullOrWhiteSpace(album.Album) ? "Unknown album" : album.Album;
        root.Children.Clear();
        var back = new Button { Content = "← All albums", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 6, 12, 6) };
        back.Click += async (_, _) => await ShowAlbumsAsync(); root.Children.Add(back);
        root.Children.Add(new TextBlock { Text = album.Artist, Foreground = Brushes.Silver, FontSize = 16, Margin = new Thickness(0, 14, 0, 12) });
        var message = new TextBlock { Text = "Loading tracks…", Foreground = Brushes.Silver }; root.Children.Add(message);
        try
        {
            var query = System.Text.Json.JsonSerializer.Deserialize<TrackQuery>(System.Text.Json.JsonSerializer.Serialize(baseQuery))!;
            query.Album = album.Album;
            if (groupCompilations && album.Compilation) query.CompilationStates = new() { 1 };
            else { query.AlbumArtist = album.Artist; if (groupCompilations) query.CompilationStates = new() { 0 }; }
            query.Offset = 0; query.Limit = 1000000; query.SortBy = "Album"; query.Desc = false; query.Sorts.Clear();
            var tracks = await Task.Run(() => store.QueryTracks(query, token), token);
            if (token.IsCancellationRequested || request != generation) return;
            root.Children.Remove(message);
            if (tracks.Count == 0) { root.Children.Add(new TextBlock { Text = "No matching tracks.", Foreground = Brushes.Silver }); return; }
            var playAll = new Button { Content = "▶ Play album", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 0, 12) };
            playAll.Click += async (_, _) => await play(query, new QueueEntry(tracks[0].Id, tracks[0].PlaylistPosition)); root.Children.Add(playAll);
            foreach (var track in tracks)
            {
                var button = new Button { Content = $"{(track.TrackNumber > 0 ? track.TrackNumber.ToString() : "–")}    {track.Title}   ·   {track.Artist}", HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 2) };
                button.Click += async (_, _) => await play(query, new QueueEntry(track.Id, track.PlaylistPosition)); root.Children.Add(button);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) message.Text = "Could not load tracks: " + ex.Message; }
    }
}
