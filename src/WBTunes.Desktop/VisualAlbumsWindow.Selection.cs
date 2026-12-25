using System.Windows;
using System.Windows.Controls;
using Selector = System.Windows.Controls.Primitives.Selector;
using System.Windows.Input;
using WBTunes.Core;
using Album = WBTunes.Core.LibraryStore.VisualAlbum;

namespace WBTunes.Desktop;

internal sealed partial class VisualAlbumsWindow
{
    readonly Button selectAlbums = new() { Content = "Select", Height = 32, Margin = new Thickness(8, 0, 0, 0) };
    readonly HashSet<Album> selectedAlbums = [];
    readonly List<Button> pageButtons = [];
    IReadOnlyList<Album> galleryOrder = [];
    IReadOnlyList<Album> AlbumOrder => ShowingSpectrum && spectrum != null ? spectrum.AlbumOrder : galleryOrder;
    Album? anchor;
    bool selecting;

    void InitializeSelection(Panel buttons)
    {
        buttons.Children.Add(selectAlbums);
        selectAlbums.Click += (_, _) =>
        {
            if (selecting || selectedAlbums.Count > 0) ClearSelection();
            else { selecting = true; UpdateSelection(); }
        };
        async void SelectionKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && (selecting || selectedAlbums.Count > 0))
            {
                e.Handled = true;
                ClearSelection();
                selectAlbums.Focus();
            }
            else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && selectAlbums.IsVisible)
            {
                e.Handled = true;
                selectedAlbums.UnionWith(ShowingSpectrum ? AlbumOrder : AlbumOrder.Skip(offset).Take(PageSize));
                UpdateSelection();
            }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && selectedAlbums.Count > 0 && Actions != null)
            {
                e.Handled = true;
                try { Actions.Copy(await SelectedAlbumTracksAsync()); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), ex.Message, "WBTunes", MessageBoxButton.OK, MessageBoxImage.Warning); }
            }
        }
        PreviewKeyDown += SelectionKey;
        selectAlbums.PreviewKeyDown += SelectionKey;
        UpdateSelection();
    }

    void ResetAlbumSelection()
    {
        galleryOrder = [];
        pageButtons.Clear();
        ClearSelection();
    }

    void ClearSelection()
    {
        selectedAlbums.Clear();
        selecting = false;
        anchor = null;
        UpdateSelection();
    }

    void UpdateSelection()
    {
        int count = selectedAlbums.Count;
        selectAlbums.Content = selecting ? $"Done ({count:N0})" : count > 0 ? $"Clear ({count:N0})" : "Select";
        selectAlbums.ToolTip = count > 0 ? $"{count:N0} selected. Right-click a selected album for actions. Esc clears the selection."
            : selecting ? "Click albums to select them. Shift-click selects a range." : "Select multiple albums, or use Ctrl-click and Shift-click.";
        foreach (var button in pageButtons.Concat(spectrum?.VisibleCards ?? []))
            ShowSelected(button, (Album)button.Tag);
    }

    void ShowSelected(Button button, Album album)
    {
        bool selected = selectedAlbums.Contains(album);
        Selector.SetIsSelected(button, selected);
        System.Windows.Automation.AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
    }

    internal bool SelectAlbum(Album album, ModifierKeys modifiers)
    {
        bool toggle = modifiers.HasFlag(ModifierKeys.Control);
        bool range = modifiers.HasFlag(ModifierKeys.Shift);
        if (!selecting && !toggle && !range) return false;
        if (range)
        {
            var order = AlbumOrder;
            int start = -1, end = -1;
            for (int i = 0; i < order.Count; i++)
            {
                if (order[i] == anchor) start = i;
                if (order[i] == album) end = i;
            }
            if (end < 0) return true;
            if (start < 0) { start = end; anchor = album; }
            if (!toggle) selectedAlbums.Clear();
            for (int i = Math.Min(start, end); i <= Math.Max(start, end); i++) selectedAlbums.Add(order[i]);
        }
        else
        {
            anchor = album;
            if (!selectedAlbums.Add(album)) selectedAlbums.Remove(album);
        }
        UpdateSelection();
        return true;
    }

    // Snapshot before leaving the UI thread. A Spectrum tile may be recycled while the query runs.
    Func<IReadOnlyList<Track>> SelectionReader()
    {
        var albums = AlbumOrder.Where(selectedAlbums.Contains).ToArray();
        var query = System.Text.Json.JsonSerializer.Deserialize<TrackQuery>(System.Text.Json.JsonSerializer.Serialize(baseQuery))!;
        if (selectedArtist != null) { query.AlbumArtist = null; query.AlbumArtists = [selectedArtist]; }
        bool grouped = groupCompilations && selectedArtist == null;
        var token = lifetime.Token;
        return () => store.QueryAlbumSelection(query, grouped, albums, token);
    }

    Task<IReadOnlyList<Track>> SelectedAlbumTracksAsync() => Task.Run(SelectionReader(), lifetime.Token);

    void ConfigureSelectionMenu(Button button, Album album)
    {
        ShowSelected(button, album);
        var single = AlbumMenu(album);
        button.ContextMenu = single;
        button.ContextMenuOpening += (_, _) =>
        {
            if (!selectedAlbums.Contains(album) && selectedAlbums.Count > 0) ClearSelection();
            if (selectedAlbums.Count < 2) { button.ContextMenu = single; return; }
            var read = SelectionReader();
            var menu = new ContextMenu();
            menu.Items.Add(new MenuItem { Header = $"{selectedAlbums.Count:N0} albums selected", IsEnabled = false });
            FillMenu(menu, () => Task.Run(read, lifetime.Token), (tracks, shuffle) => Actions!.PlayAlbumsAsync(tracks, shuffle),
                null, null, multipleAlbums: true);
            button.ContextMenu = menu;
        };
    }

    void DragAlbums(Button button, Album album)
    {
        if (!selectedAlbums.Contains(album) || selectedAlbums.Count < 2)
        {
            BeginAlbumDrag(store, button, CardQuery(album), AlbumName(album), string.IsNullOrWhiteSpace(album.Artist) ? "Unknown artist" : album.Artist);
            return;
        }
        var read = SelectionReader();
        var tracks = read();
        if (tracks.Count > 0) BeginTrackDrag(button, tracks, $"{selectedAlbums.Count:N0} albums", $"{tracks.Count:N0} tracks");
    }
}
