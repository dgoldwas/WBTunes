using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WBTunes.Audio;
using WBTunes.Core;
using WBTunes.Desktop;

/// <summary>The commands in the menu bar that right-click menus have too: same name, same handler, available at the same times, acting on the same songs.</summary>
/// <remarks>Copy, Cut and Paste are compared but not run, because the clipboard belongs to whoever is using the computer.</remarks>
internal static class MenuCommandChecks
{
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Hidden)!.GetValue(owner)!;
    static void Set(object owner, string name, object? value) => owner.GetType().GetField(name, Hidden)!.SetValue(owner, value);
    static void Expect(bool condition, string message) { if (!condition) throw new Exception(message); }
    static string Name(MenuItem item) => item.Header is TextBlock text ? text.Text : item.Header?.ToString() ?? "";
    static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));

    /// <summary>The methods a menu item runs when it is clicked or, for a submenu, opened.</summary>
    static string Handlers(MenuItem item)
    {
        var store = typeof(UIElement).GetProperty("EventHandlersStore", Hidden)!.GetValue(item);
        IEnumerable<string> For(RoutedEvent routed) => store == null ? [] :
            ((RoutedEventHandlerInfo[]?)store.GetType().GetMethod("GetRoutedEventHandlers", Hidden)!.Invoke(store, [routed]) ?? []).Select(info => info.Handler.Method.Name);
        return string.Join(",", For(MenuItem.ClickEvent).Concat(For(MenuItem.SubmenuOpenedEvent)));
    }

    public static async Task RunAsync(MainWindow window)
    {
        var settings = Field<MainWindow.Settings>(window, "settings"); var store = Field<LibraryStore>(window, "store");
        var grid = (DataGrid)window.FindName("TracksGrid"); var tree = (TreeView)window.FindName("PlaylistsTree");
        var bar = ((Menu)window.FindName("MainMenu")).Items.OfType<MenuItem>().ToArray();
        var rightClick = new[] { grid.ContextMenu!, tree.ContextMenu!, ((Button)window.FindName("MoreActionsButton")).ContextMenu!, ((Button)window.FindName("PauseButton")).ContextMenu! };
        var visual = settings.VisualLibraryView;
        Task Call(string name, params object?[] arguments) => typeof(MainWindow).GetMethod(name, Hidden)!.Invoke(window, arguments) as Task ?? Task.CompletedTask;
        async Task Refresh() { await Call("RefreshAsync"); await Task.Delay(100); }

        MenuItem Bar(string tag, int index = 0) => bar.SelectMany(m => m.Items.OfType<MenuItem>()).Where(i => Equals(i.Tag, tag)).ElementAt(index);
        MenuItem Row(string tag, int index = 0) => grid.ContextMenu!.Items.OfType<MenuItem>().Where(i => Equals(i.Tag, tag)).ElementAt(index);
        void Open()
        {
            foreach (var menu in bar) menu.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, menu));
            foreach (var menu in rightClick) menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
        }
        string[] Tags() => bar.SelectMany(m => m.Items.OfType<MenuItem>()).Select(i => i.Tag as string).OfType<string>().Distinct().ToArray();

        void CheckNames()
        {
            Open();
            var pairs = 0;
            foreach (var group in rightClick.SelectMany(m => m.Items.OfType<MenuItem>().Where(i => i.Tag is string).Select((item, _) => (Menu: m, Item: item))))
            {
                var tag = (string)group.Item.Tag;
                var twins = group.Menu.Items.OfType<MenuItem>().Where(i => Equals(i.Tag, tag)).ToList();
                var match = Bar(tag == "PasteHere" ? "Paste" : tag, twins.IndexOf(group.Item));
                // On the sidebar the command says what is pasted, as nothing there is a song.
                Expect(tag == "PasteHere" || Name(match) == Name(group.Item), $"{Name(group.Item)} is called {Name(match)} in the menu bar");
                Expect(Handlers(match) is { Length: > 0 } run && run == Handlers(group.Item) || match.Items.Count > 1, $"{Name(match)} runs {Handlers(match)}, and right-clicking runs {Handlers(group.Item)}");
                if (match.Items.Count > 1)
                    Expect(match.Items.OfType<MenuItem>().Select(i => Name(i) + Handlers(i)).SequenceEqual(group.Item.Items.OfType<MenuItem>().Select(i => Name(i) + Handlers(i))), $"{Name(match)} holds other commands than its right-click version");
                Expect(match.InputGestureText == group.Item.InputGestureText, $"{Name(match)} shows the shortcut {match.InputGestureText}, and right-clicking {group.Item.InputGestureText}");
                pairs++;
            }
            // Every command of the song and playlist menus is in the menu bar, so one added to them later isn't forgotten.
            var known = bar.SelectMany(m => m.Items.OfType<MenuItem>()).Select(Handlers).ToHashSet();
            foreach (var item in rightClick.SelectMany(m => m.Items.OfType<MenuItem>()).Where(i => i.Items.Count == 0 || i.Tag is "Columns"))
                Expect(known.Contains(Handlers(item)), $"{Name(item)} is only in a right-click menu");
            Console.WriteLine($"PASS Every song, playlist, More actions and Stop right-click command is in the menu bar with the same name, shortcut and handler ({pairs} compared)");
        }

        var compared = 0;
        void Available(string state, string expected)
        {
            Open();
            var wanted = expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            foreach (var tag in Tags())
            {
                var item = Bar(tag);
                Expect(item.IsEnabled == wanted.Contains(tag), $"{state}: {Name(item)} is {(item.IsEnabled ? "available" : $"grayed out ({item.ToolTip})")}");
                Expect(item.IsEnabled || item.ToolTip is string { Length: > 0 } && ToolTipService.GetShowOnDisabled(item), $"{state}: {Name(item)} is grayed out without a reason");
            }
            foreach (var item in rightClick.SelectMany(m => m.Items.OfType<MenuItem>()).Where(i => i.Tag is string and not "PasteHere"))
            {
                compared++;
                Expect(item.IsEnabled == Bar((string)item.Tag).IsEnabled && Equals(item.ToolTip, Bar((string)item.Tag).ToolTip), $"{state}: {Name(item)} is available in one menu and not in the other");
            }
        }

        // Runs a command and reports the dialog it opens: its title and text. Null when none opens. The dialog is always canceled.
        async Task<string?> Dialog(Action run, bool expected = true)
        {
            string? seen = null; var before = Application.Current.Windows.OfType<Window>().ToHashSet();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) =>
            {
                if (Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && !before.Contains(w)) is not { } dialog) return;
                timer.Stop(); dialog.UpdateLayout();
                seen = dialog.Title + "|" + string.Join("|", Program.Descendants(dialog).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text));
                dialog.Close();
            };
            timer.Start(); run();
            for (var i = 0; i < (expected ? 100 : 8) && seen == null; i++) await Task.Delay(50);
            timer.Stop(); await Task.Delay(50);
            return seen;
        }
        async Task SameDialog(string what, Action fromBar, Action fromRightClick, string contains)
        {
            var first = await Dialog(fromBar); var second = await Dialog(fromRightClick);
            Expect(first != null && first == second && first.Contains(contains), $"{what} opened “{first}” from the menu bar and “{second}” from the right-click menu");
        }

        var added = Enumerable.Range(1, 3).Select(i => store.AddTrack(new Track { Title = $"Menu {i}", Artist = "Menu artist", AlbumArtist = "Menu artist", Album = "Menu album", TrackNumber = i, Location = Path.Combine(App.DataDirectory, $"menu-{i}.mp3") }))
            .Append(store.AddTrack(new Track { Title = "Menu 4", Artist = "Menu artist", AlbumArtist = "Menu artist", Album = "Menu other", Location = Path.Combine(App.DataDirectory, "menu-4.mp3") })).ToArray();
        var regular = store.CreatePlaylist("Menu regular"); store.AddToPlaylist(regular, added.Take(3));
        var smart = store.CreateSmartPlaylist("Menu smart", new TrackQuery { MaximumPlayCount = 0 });
        var folder = store.CreateFolder("Menu folder");
        TreeViewItem Node(long id) => tree.Items.OfType<TreeViewItem>().Single(n => n.Tag is Playlist p && p.Id == id);
        async Task Library() { await Call("ShowAllAudioAsync", MediaCategories.Music); await Task.Delay(100); }
        void Select(params int[] which)
        {
            grid.UnselectAll();
            foreach (var row in grid.Items.OfType<MainWindow.TrackRow>().ToArray()) if (which.Any(i => added[i] == row.Track.Id)) grid.SelectedItems.Add(row);
            Expect(grid.SelectedItems.Count == which.Length, "The songs to select aren't listed");
        }
        long[] Order() => store.QueryTracks(new TrackQuery { PlaylistId = regular, SortBy = "PlaylistOrder" }).OrderBy(t => t.PlaylistPosition).Select(t => t.Id).ToArray();
        var queueState = (Field<Track?>(window, "current"), Field<IReadOnlyList<QueueEntry>>(window, "queue"), Field<int>(window, "queueIndex"));
        try
        {
            await Call("ReloadPlaylistsAsync"); _ = Call("SetLibraryView", false, false); await Library();
            CheckNames();

            Set(window, "current", null); Set(window, "sharedPlaybackClient", null);
            const string list = "BrowserOptions Columns AutoSizeColumns ", songs = "Convert Organize Reveal CopyPath Copy EditArtwork Play PlayNext AddToQueue AddToPlaylist PlayCount RemoveFromLibrary ";
            const string album = "Reveal CopyPath Copy EditArtwork Play PlayNext AddToQueue AddToPlaylist ShowInSongs BrowserOptions ";
            grid.UnselectAll(); Available("Library, nothing selected", list);
            Set(window, "current", new Track { Id = added[3], Title = "Playing" }); Available("Library while a song plays", list + "Stop"); Set(window, "current", null);
            Select(0, 1); Available("Library, two songs selected", list + songs);
            Expect(Bar("RemoveFromLibrary").InputGestureText == "Del" && Bar("Play").InputGestureText == "Enter", "The song list's Delete and Enter keys aren't shown");

            // A shared library is read-only. Nothing is awaited here, so nothing tries to reach it.
            var ticket = new ShareTicket("127.0.0.1", 9, "", "", "menu-check");
            Set(window, "remoteTicket", ticket); Set(window, "remoteClient", new HomeShareClient(ticket));
            try { Available("Shared library", list + "Play Disconnect"); }
            finally { Set(window, "remoteTicket", null); Set(window, "remoteClient", null); }

            Node(regular).IsSelected = true; await Task.Delay(400); grid.UnselectAll();
            Available("Playlist, nothing selected", list + "RenamePlaylist DeletePlaylist");
            Select(1); Available("Playlist, a song selected", list + songs + "RenamePlaylist DeletePlaylist Cut RemoveOccurrences MoveOccurrence");
            Expect(Bar("RemoveFromLibrary").InputGestureText == "", "Delete is shown for the library where it only removes from the playlist");
            _ = Call("SetSidebarCollapsed", true, false); Available("Playlist with the sidebar hidden", list + songs + "DeletePlaylist Cut RemoveOccurrences MoveOccurrence");
            Node(folder).IsSelected = true; Available("Folder selected in the hidden sidebar", list + songs + "Cut RemoveOccurrences MoveOccurrence");
            _ = Call("SetSidebarCollapsed", false, false); Available("Folder selected", list + songs + "RenamePlaylist DeletePlaylist Cut RemoveOccurrences MoveOccurrence");
            Node(smart).IsSelected = true; await Task.Delay(400); Select(0);
            Available("Smart playlist, a song selected", list + songs + "EditSmart RenamePlaylist DeletePlaylist");
            Console.WriteLine("PASS Song and playlist commands are available, or grayed out with a reason, alike in the menu bar and right-click menus");

            // Playlist commands act on the open playlist and its selected songs.
            Node(regular).IsSelected = true; await Task.Delay(400);
            Select(1); Click(Bar("MoveOccurrence")); await Task.Delay(400);
            Expect(Order().SequenceEqual([added[1], added[0], added[2]]), "Move selected occurrence up from the menu bar moved the wrong song");
            Select(1); Click(Row("MoveOccurrence", 1)); await Task.Delay(400);
            Expect(Order().SequenceEqual([added[0], added[1], added[2]]), "Move selected occurrence down didn't undo it");
            Select(2); Click(Bar("RemoveOccurrences")); await Task.Delay(400);
            Expect(Order().SequenceEqual([added[0], added[1]]) && store.GetTrack(added[2]) != null, "Remove from this playlist removed more than the selected song");
            Click(Bar("RenamePlaylist")); await Task.Delay(100);
            Expect(Field<TreeViewItem?>(window, "renamingNode")?.Tag is Playlist { Name: "Menu regular" }, "Rename from the menu bar didn't edit the selected playlist's name");
            var box = Program.Descendants(Field<TreeViewItem>(window, "renamingNode")).OfType<TextBox>().Single(); box.Text = "Menu renamed";
            box.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, System.Windows.Input.Key.Enter) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
            for (var i = 0; i < 40 && store.GetPlaylists().Single(p => p.Id == regular).Name != "Menu renamed"; i++) await Task.Delay(50);
            Expect(store.GetPlaylists().Single(p => p.Id == regular).Name == "Menu renamed", "Rename from the menu bar didn't save the name");
            await Task.Delay(300);
            var deleteHere = tree.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Tag, "DeletePlaylist"));
            await SameDialog("Delete playlist", () => Click(Bar("DeletePlaylist")), () => Click(deleteHere), "Remove Menu renamed from WBTunes?");
            Expect(store.GetPlaylists().Any(p => p.Id == regular), "Delete went ahead after Cancel");
            Console.WriteLine("PASS Playlist commands from the menu bar move, remove, rename and ask before deleting what is selected");

            // Song commands open the same dialog for the same songs from both menus.
            await Library(); Select(0, 1);
            await SameDialog("Remove from library", () => Click(Bar("RemoveFromLibrary")), () => Click(Row("RemoveFromLibrary")), "Remove 2 selected tracks from the library");
            await SameDialog("Add selection to playlist", () => Click(Bar("AddToPlaylist")), () => Click(Row("AddToPlaylist")), "Choose a playlist");
            for (var i = 0; i < 2; i++)
                await SameDialog("Play count", () => Click((MenuItem)Bar("PlayCount").Items[i]!), () => Click((MenuItem)Row("PlayCount").Items[i]!), "each of 2 selected tracks");
            await SameDialog("Edit artwork", () => Click(Bar("EditArtwork")), () => Click(Row("EditArtwork")), "");
            Expect(added.All(id => store.GetTrack(id) != null), "A canceled removal removed songs");
            async Task Queue(MenuItem item, params long[] expected)
            {
                Set(window, "current", new Track { Id = added[3] }); Set(window, "queue", new[] { new QueueEntry(added[3], null), new QueueEntry(added[2], null) }); Set(window, "queueIndex", 0);
                Click(item); await Task.Delay(300);
                var queue = Field<IReadOnlyList<QueueEntry>>(window, "queue").Select(q => q.TrackId);
                Expect(queue.SequenceEqual(expected), $"{Name(item)} left the wrong queue: {string.Join(", ", queue)}");
                Set(window, "current", null);
            }
            var shown = grid.Items.OfType<MainWindow.TrackRow>().Select(r => r.Track.Id).Where(id => id == added[0] || id == added[1]).ToArray();
            await Queue(Bar("PlayNext"), [added[3], .. shown, added[2]]); await Queue(Bar("AddToQueue"), [added[3], added[2], .. shown]);

            // The album view: a selection left in the hidden song list is never acted on.
            _ = Call("VisualAlbums_Click", window, new RoutedEventArgs()); await Refresh();
            var gallery = Field<VisualAlbumsWindow>(window, "visualLibrary"); var chosen = Field<HashSet<LibraryStore.VisualAlbum>>(gallery, "selectedAlbums"); var cards = Field<List<Button>>(gallery, "pageButtons");
            gallery.SelectSpectrum(false); await (Task)typeof(VisualAlbumsWindow).GetMethod("ShowAlbumsAsync", Hidden)!.Invoke(gallery, [false])!; await Task.Delay(300);
            Expect(grid.SelectedItems.Count > 0, "The song list's selection is gone, so hiding it proves nothing");
            Available("Albums, nothing selected", "BrowserOptions");
            foreach (var tag in new[] { "RemoveFromLibrary", "AddToPlaylist", "PlayCount" })
                Expect(await Dialog(() => Click(tag == "PlayCount" ? (MenuItem)Bar(tag).Items[0]! : Bar(tag)), expected: false) == null, $"{tag} took songs selected in the hidden song list");
            await Queue(Bar("PlayNext"), added[3], added[2]);
            Button Card(string name) => cards.Single(c => c.Tag is LibraryStore.VisualAlbum a && a.Album == name);
            var card = Card("Menu album"); var made = (LibraryStore.VisualAlbum)card.Tag; chosen.Add(made);
            Available("One album selected", songs + "ShowInSongs ArtistAlbums BrowserOptions");
            var cardMenu = card.ContextMenu!.Items.OfType<MenuItem>().ToDictionary(Name);
            foreach (var item in bar.SelectMany(m => m.Items.OfType<MenuItem>()).Where(i => i.IsEnabled && i.Visibility == Visibility.Visible && i.Tag is string and not ("Convert" or "Organize" or "CopyPath" or "PlayCount" or "BrowserOptions" or "Stop")))
                Expect(cardMenu.ContainsKey(Name(item)), $"{Name(item)} isn't what an album's right-click menu calls it");
            await SameDialog("Remove an album", () => Click(Bar("RemoveFromLibrary")), () => Click(cardMenu["Remove from library…"]), "the 3 tracks of “Menu album”");
            await SameDialog("Edit an album's artwork", () => Click(Bar("EditArtwork")), () => Click(cardMenu["Edit artwork…"]), "");
            await Queue(Bar("PlayNext"), added[3], added[0], added[1], added[2], added[2]); await Queue(cardMenu["Play next"], added[3], added[0], added[1], added[2], added[2]);
            var target = Bar("AddToPlaylist", 1); target.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, target));
            var targets = target.Items.OfType<MenuItem>().Select(Name).ToArray();
            Expect(targets[0] == "New playlist…" && targets.Contains("Menu renamed") && !targets.Contains("Menu smart") && !targets.Contains("Menu folder"), "Add to playlist offers the wrong playlists");
            Click(target.Items.OfType<MenuItem>().Single(i => Name(i) == "Menu renamed")); await Task.Delay(500);
            Expect(Order().Distinct().Count() == 3, "Add to playlist from the menu bar didn't add the selected album");
            chosen.Add((LibraryStore.VisualAlbum)Card("Menu other").Tag);
            Available("Two albums selected", songs + "BrowserOptions");
            chosen.Clear(); chosen.Add(made with { Album = "On another page" });
            Available("Albums selected on another page", songs.Replace("RemoveFromLibrary ", "") + "ShowInSongs ArtistAlbums BrowserOptions");
            chosen.Clear();

            await (Task)typeof(VisualAlbumsWindow).GetMethod("ShowAlbumAsync", Hidden)!.Invoke(gallery, [made])!;
            Available("Open album, no song selected", album);
            var page = Field<ListBox>(gallery, "shownTrackList"); page.SelectedIndex = 1;
            Available("Open album, a song selected", songs + "ShowInSongs BrowserOptions");
            var pageMenu = page.ContextMenu!.Items.OfType<MenuItem>().ToDictionary(Name);
            await SameDialog("Remove a song on an album's page", () => Click(Bar("RemoveFromLibrary")), () => Click(pageMenu["Remove from library…"]), "Remove 1 selected track from");
            await Queue(Bar("AddToQueue"), added[3], added[2], added[1]);
            Click(Bar("ShowInSongs")); await Task.Delay(600);
            Expect(grid.IsVisible && grid.Items.OfType<MainWindow.TrackRow>().Select(r => r.Track.Id).ToHashSet().SetEquals(added.Take(3)), "Show in Songs from the menu bar didn't list the album");
            await Library(); Select(0);

            _ = Call("ShowDiscover"); Available("Discover", ""); _ = Call("SetLibraryView", false, false);
            Console.WriteLine($"PASS Menu bar commands act on the songs or albums visibly selected, as right-clicking does ({compared} states compared)");
        }
        finally
        {
            (var current, var queue, var index) = queueState; Set(window, "current", current); Set(window, "queue", queue); Set(window, "queueIndex", index);
            store.DeletePlaylist(regular); store.DeletePlaylist(smart); store.DeletePlaylist(folder);
            store.RemoveTracks(added); await Call("ReloadPlaylistsAsync"); await Library();
            _ = Call("SetLibraryView", visual, false); await Refresh();
        }
    }
}
