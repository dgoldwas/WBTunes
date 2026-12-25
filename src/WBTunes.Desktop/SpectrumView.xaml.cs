using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Album = WBTunes.Core.LibraryStore.VisualAlbum;

namespace WBTunes.Desktop;

internal partial class SpectrumView : UserControl
{
    readonly SpectrumCache cache;
    readonly Action<Button, Album> configure;
    readonly Func<Album, Task> play;
    readonly Func<bool> playing;
    readonly SemaphoreSlim loaders = new(3);
    readonly Dictionary<Album, Button> visible = new();
    readonly Dictionary<string, double> colors = new(StringComparer.OrdinalIgnoreCase);
    Album[] ordered = [];
    internal IReadOnlyList<Album> AlbumOrder => ordered;
    internal IEnumerable<Button> VisibleCards => visible.Values;
    string[] missingPaths = [];
    string[] unavailable = [];
    CancellationTokenSource? session;
    double size = 1;
    int columns = 1;
    bool moving;
    Album? returnTo;
    internal void RememberAlbum(Album album) => returnTo = album;

    public SpectrumView(SpectrumCache cache, Action<Button, Album> configure, Func<Album, Task> play, Func<bool> playing)
    {
        InitializeComponent();
        this.cache = cache;
        this.configure = configure;
        this.play = play;
        this.playing = playing;
        Zoom.ValueChanged += (_, _) => LayoutWall(TopIndex());
        Palette.ValueChanged += (_, _) =>
        {
            if (moving || ordered.Length == 0) return;
            int index = 0, last = ordered.Length - 1;
            while (index < last)
            {
                var middle = (index + last) / 2;
                if (colors[ordered[middle].ArtworkPath] < Palette.Value) index = middle + 1;
                else last = middle;
            }
            if (index > 0 && Math.Abs(colors[ordered[index - 1].ArtworkPath] - Palette.Value) <
                Math.Abs(colors[ordered[index].ArtworkPath] - Palette.Value)) index--;
            Scroll.ScrollToVerticalOffset(index / columns * size);
        };
    }

    public void Stop()
    {
        session?.Cancel();
        session?.Dispose();
        session = null;
        ordered = [];
        colors.Clear();
        visible.Clear();
        Wall.Children.Clear();
        Wall.Height = 0;
        missingPaths = [];
        RefreshMissing.Visibility = Visibility.Collapsed;
        unavailable = [];
        Retry.Visibility = Visibility.Collapsed;
    }

    public event Action? Reload;
    async void RefreshMissing_Click(object sender, RoutedEventArgs e) => await RefreshAsync(missingPaths);
    async void Retry_Click(object sender, RoutedEventArgs e) => await RefreshAsync(unavailable);

    async Task RefreshAsync(string[] retry)
    {
        if (retry.Length == 0) return;
        Stop();
        Status.Text = $"Preparing to refresh {retry.Length:N0} covers…";
        try
        {
            await cache.InvalidateAsync(retry);
            if (IsVisible && session == null) Reload?.Invoke();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    public async Task ShowAsync(IReadOnlyList<Album> albums, CancellationToken cancellation)
    {
        Stop();
        session = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var token = session.Token;
        Status.Text = "Loading colors…";
        try
        {
            var saved = await Task.Run(() => cache.Colors(token), token);
            token.ThrowIfCancellationRequested();
            foreach (var album in albums)
            {
                var file = album.ArtworkPath;
                if (string.IsNullOrWhiteSpace(file)) colors[file] = SpectrumCache.Missing;
                else if (saved.TryGetValue(file, out var color)) colors[file] = color;
            }
            var pending = albums.Select(a => a.ArtworkPath).Where(f => !colors.ContainsKey(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            void RefreshWall()
            {
                var anchor = returnTo ?? (TopIndex() == 0 ? null : ordered.ElementAtOrDefault(TopIndex()));
                ordered = albums.Where(a => colors.ContainsKey(a.ArtworkPath)).OrderBy(a => colors[a.ArtworkPath]).ToArray();
                LayoutWall(anchor == null ? 0 : Math.Max(0, Array.IndexOf(ordered, anchor)));
                returnTo = null;
            }
            RefreshWall();
            if (pending.Length > 0)
            {
                int done = 0;
                var timer = System.Diagnostics.Stopwatch.StartNew();
                Status.Text = $"Indexing {pending.Length:N0} covers…";
                await Task.Run(() => cache.ScanAsync(pending, playing, batch =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        foreach (var pair in batch) colors[pair.Key] = pair.Value;
                        done += batch.Count;
                        Status.Text = $"Indexing covers   {done:N0} / {pending.Length:N0}    ·    Leave Spectrum to pause";
                        if (ordered.Length < 64 || timer.ElapsedMilliseconds >= 2500)
                        {
                            RefreshWall();
                            timer.Restart();
                        }
                    });
                }, token), token);
                token.ThrowIfCancellationRequested();
                RefreshWall();
            }
            // colors contains one entry per representative path across the filtered wall, including offscreen albums.
            missingPaths = colors.Where(p => p.Value >= SpectrumCache.Missing && !string.IsNullOrWhiteSpace(p.Key))
                .Select(p => p.Key).ToArray();
            unavailable = missingPaths.Where(path => colors[path] > SpectrumCache.Missing).ToArray();
            RefreshMissing.Visibility = missingPaths.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            // Only offer a second action when it would retry a smaller set of files.
            Retry.Visibility = unavailable.Length > 0 && unavailable.Length < missingPaths.Length ? Visibility.Visible : Visibility.Collapsed;
            var missing = albums.Count(a => colors[a.ArtworkPath] >= SpectrumCache.Missing);
            Status.Text = albums.Count == 0 ? "No albums match these filters." :
                $"{albums.Count:N0} albums" + (missing > 0 ? $"    ·    {missing:N0} without artwork" : "") + "    ·    Choose a color or Ctrl+scroll to zoom";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) Status.Text = "Could not load Spectrum. " + ex.Message; }
    }

    void Smaller_Click(object sender, RoutedEventArgs e) => Zoom.Value -= 16;
    void Larger_Click(object sender, RoutedEventArgs e) => Zoom.Value += 16;
    void ZoomWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        Zoom.Value += Math.Sign(e.Delta) * 16;
        e.Handled = true;
    }

    int TopIndex() => (int)Math.Floor(Scroll.VerticalOffset / size) * columns;

    void Scroll_Changed(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportWidthChange != 0) LayoutWall(TopIndex());
        else RenderRows();
    }

    void LayoutWall(int index)
    {
        if (Scroll.ViewportWidth <= 0) return;
        columns = Math.Max(1, (int)Math.Round(Scroll.ViewportWidth / Zoom.Value));
        size = Scroll.ViewportWidth / columns;
        Wall.Height = Math.Ceiling(ordered.Length / (double)columns) * size;
        Scroll.ScrollToVerticalOffset(index / columns * size);
        RenderRows();
    }

    // Keep only one row beyond each edge. Reuse overlapping buttons on every scroll.
    void RenderRows()
    {
        if (session == null || session.IsCancellationRequested || ordered.Length == 0) return;
        int top = Math.Min(TopIndex(), ordered.Length - 1);
        if (!Palette.IsMouseCaptureWithin)
        {
            moving = true;
            Palette.Value = colors[ordered[top].ArtworkPath];
            moving = false;
        }
        int start = Math.Max(0, top - columns);
        int end = Math.Min(ordered.Length, top + ((int)Math.Ceiling(Scroll.ViewportHeight / size) + 2) * columns);
        var keep = new HashSet<Album>();
        for (int i = start; i < end; i++) keep.Add(ordered[i]);
        foreach (var album in visible.Keys.Where(a => !keep.Contains(a)).ToArray())
        {
            Wall.Children.Remove(visible[album]);
            visible.Remove(album);
        }
        for (int i = start; i < end; i++)
        {
            var album = ordered[i];
            if (!visible.TryGetValue(album, out var tile))
            {
                var cover = new Image { Stretch = Stretch.UniformToFill };
                var label = $"{album.Album} · {album.Artist} · {album.TrackCount:N0} tracks";
                tile = new Button { Tag = album, Content = cover, ToolTip = label, Margin = new Thickness(0),
                    Padding = new Thickness(0), Template = (ControlTemplate)Resources["Cover"] };
                AutomationProperties.SetName(tile, label);
                configure(tile, album);
                if (tile.ContextMenu != null && !string.IsNullOrWhiteSpace(album.ArtworkPath))
                {
                    var refresh = new MenuItem { Header = "Refresh cover color" };
                    refresh.Click += async (_, _) =>
                    {
                        returnTo = album;
                        await RefreshAsync([album.ArtworkPath]);
                    };
                    tile.ContextMenu.Items.Insert(0, refresh);
                }
                visible[album] = tile;
                Wall.Children.Add(tile);
                if (colors[album.ArtworkPath] < SpectrumCache.Missing)
                    _ = LoadAsync(album, tile, cover, session.Token);
            }
            tile.Width = tile.Height = Math.Max(1, size - 2);
            Canvas.SetLeft(tile, i % columns * size);
            Canvas.SetTop(tile, i / columns * size);
        }
    }

    async Task LoadAsync(Album album, Button tile, Image cover, CancellationToken token)
    {
        try
        {
            await loaders.WaitAsync(token);
            try
            {
                if (visible.GetValueOrDefault(album) != tile) return;
                var image = await Task.Run(() => cache.Thumbnail(album.ArtworkPath, 192), token);
                if (!token.IsCancellationRequested) cover.Source = image;
            }
            finally { loaders.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) tile.ToolTip = ex.Message; }
    }

    async void Play_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: Album album }) await play(album);
    }
}
