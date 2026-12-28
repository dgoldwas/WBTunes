using System.IO;
using System.Windows;
using System.Windows.Controls;
using WBTunes.Audio;
using WBTunes.Core;
using MissingAlbum = WBTunes.Audio.ArtworkCleanupService.MissingAlbum;

namespace WBTunes.Desktop;

internal sealed class MissingArtworkWindow : Window
{
    readonly ListBox list = new();
    readonly Image preview = new() { Width = 250, Height = 250 };
    readonly TextBlock caption = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    readonly Button apply = new() { IsEnabled = false };
    readonly Button reuse = new() { Content = "Use another song’s cover" };
    readonly StackPanel actions = new();
    readonly DockPanel navigation = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };
    readonly TextBlock position = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    readonly Button previous = new() { Content = "Previous" };
    readonly Button next = new() { Content = "Next" };
    CoverSearch.Results? results;
    int index;
    CancellationTokenSource? request;
    byte[]? image;
    bool writing;

    public MissingArtworkWindow(Window owner, MissingAlbum[] albums, int skipped,
        Func<MissingAlbum, byte[], Task<List<ArtworkScanTrack>>> save)
    {
        SetResourceReference(StyleProperty, typeof(Window));
        Owner = owner;
        Title = "Find Missing Artwork";
        WindowStartupLocation = WindowStartupLocation.CenterOwner; WindowPlacement.Remember(this, "MissingArtwork");
        Width = 890; Height = 640; MinHeight = 460; MinWidth = 700;
        var panel = new DockPanel { Margin = new Thickness(16) };
        Content = panel;
        var intro = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12),
            Text = $"Found {albums.Sum(a => a.Songs.Length):N0} selected songs without artwork. Only songs without pictures will change. Covers fit within 800 × 800 pixels." +
                (skipped == 0 ? "" : $" Skipped {skipped:N0} missing or unreadable files.") };
        DockPanel.SetDock(intro, Dock.Top);
        panel.Children.Add(intro);
        var close = new Button { Content = "Close", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(close, Dock.Bottom);
        panel.Children.Add(close);
        var scroll = new ScrollViewer { Content = actions, Width = 330, Margin = new Thickness(16, 0, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(scroll, Dock.Right);
        panel.Children.Add(scroll);
        panel.Children.Add(list);
        var online = new Button { Content = "Search online", ToolTip = "Search MusicBrainz and Cover Art Archive, then try the iTunes album catalog if needed" };
        var local = new Button { Content = "Choose image…" };
        foreach (var button in new[] { reuse, online, local, apply }) button.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(next, Dock.Right);
        navigation.Children.Add(previous);
        navigation.Children.Add(next);
        navigation.Children.Add(position);
        previous.Click += async (_, _) => await BrowseAsync(index - 1);
        next.Click += async (_, _) => await BrowseAsync(index + 1);
        foreach (var child in new UIElement[] { reuse, online, local, navigation, preview, caption, apply }) actions.Children.Add(child);
        var remaining = new System.Collections.ObjectModel.ObservableCollection<MissingAlbum>(albums);
        list.ItemsSource = remaining;
        list.SelectionChanged += (_, _) =>
        {
            Reset();
            var album = list.SelectedItem as MissingAlbum;
            reuse.Visibility = album?.ExistingCoverPath == null ? Visibility.Collapsed : Visibility.Visible;
            local.IsEnabled = album != null;
            online.IsEnabled = album is { Album.Length: > 0 };
            if (album is { Album.Length: 0 }) caption.Text = "Choose a local image. Online search needs an album title.";
            apply.Content = album?.Songs.Length == 1 ? "Add artwork to 1 song" : $"Add artwork to {album?.Songs.Length ?? 0:N0} songs";
        };
        list.SelectedIndex = 0;
        Closing += (_, e) => { e.Cancel = writing; if (!writing) request?.Cancel(); };
        online.Click += async (_, _) =>
        {
            if (list.SelectedItem is MissingAlbum album)
                await LoadAsync(async token =>
                {
                    var found = await CoverSearch.FindAsync(album.Album, album.Artist, token);
                    token.ThrowIfCancellationRequested();
                    results = found;
                    ShowPosition(0, found.Choices.Length);
                    return (found.Image, found.Choices[0].Caption);
                });
        };
        reuse.Click += async (_, _) =>
        {
            if (list.SelectedItem is MissingAlbum { ExistingCoverPath: string path })
                await LoadAsync(token => Task.Run(() => (AudioTagWriter.ReadCoverOnly(path) ?? throw new IOException("Cover unavailable."), Path.GetFileName(path)), token));
        };
        local.Click += async (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Cover images|*.jpg;*.jpeg;*.png;*.bmp" };
            if (picker.ShowDialog(this) == true)
                await LoadAsync(async token => (await File.ReadAllBytesAsync(picker.FileName, token), picker.SafeFileName));
        };
        apply.Click += async (_, _) =>
        {
            if (list.SelectedItem is not MissingAlbum album || image == null) return;
            writing = true;
            actions.IsEnabled = list.IsEnabled = close.IsEnabled = false;
            caption.Text = "Saving artwork…";
            try
            {
                var index = list.SelectedIndex;
                var failed = await save(album, image);
                remaining.RemoveAt(index);
                if (failed.Count > 0) remaining.Insert(index, album with { Songs = failed.ToArray() });

                list.SelectedIndex = Math.Min(index, remaining.Count - 1);
                Reset();
                caption.Text = $"Updated {album.Songs.Length - failed.Count:N0} of {album.Songs.Length:N0} songs on {album.DisplayName}.";
            }
            catch (Exception ex) { caption.Text = ex.Message; }
            finally
            {
                writing = false;
                actions.IsEnabled = list.IsEnabled = close.IsEnabled = true;
            }
        };
    }

    void ShowPosition(int at, int count)
    {
        index = at;
        navigation.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        previous.IsEnabled = at > 0;
        next.IsEnabled = at + 1 < count;
        position.Text = $"{at + 1} of {count}";
    }

    async Task BrowseAsync(int at)
    {
        if (results is not { } found || at < 0 || at >= found.Choices.Length) return;
        ShowPosition(at, found.Choices.Length);
        var choice = found.Choices[at];
        await LoadAsync(async token => (at == 0 ? found.Image : await CoverSearch.DownloadAsync(choice, token), choice.Caption), browsing: true);
    }

    void Reset(bool browsing = false)
    {
        request?.Cancel();
        if (!browsing)
        {
            results = null;
            navigation.Visibility = Visibility.Collapsed;
        }
        apply.IsEnabled = false;
        image = null;
        preview.Source = null;
        caption.Text = "";
    }

    internal async Task LoadAsync(Func<CancellationToken, Task<(byte[] Image, string Caption)>> source, bool browsing = false)
    {
        Reset(browsing);
        using var load = new CancellationTokenSource();
        request = load;
        caption.Text = "Loading preview…";
        try
        {
            var (data, label) = await source(load.Token);
            var encoded = await Task.Run(() => ArtworkCleanupWindow.Encode(data, AudioTagWriter.MissingCoverLimit, 90), load.Token);
            if (load.IsCancellationRequested) return;
            if (encoded == null) throw new InvalidDataException("Choose a readable, opaque RGB image.");
            var bitmap = AlbumArtLoader.DecodeImage(encoded, 0);
            preview.Source = bitmap;
            caption.Text = $"{label} · {bitmap.PixelWidth} × {bitmap.PixelHeight}";
            image = encoded;
            apply.IsEnabled = true;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            if (!load.IsCancellationRequested) caption.Text = "Could not load this cover. Try another result or choose a local image.";
        }
        catch (Exception ex) { if (!load.IsCancellationRequested) caption.Text = ex.Message; }
        finally { if (request == load) request = null; }
    }
}
