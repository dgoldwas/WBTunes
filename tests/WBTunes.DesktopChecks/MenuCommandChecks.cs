using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WBTunes.Audio;
using WBTunes.Core;
using WBTunes.Desktop;
using Clipboard = WBTunes.Desktop.Clipboard;

/// <summary>The commands in the menu bar that right-click menus have too: same name, same handler, available at the same times, acting on the same songs.</summary>
/// <remarks>A stand-in takes the place of the clipboard and Explorer, which belong to whoever is using the computer.</remarks>
internal static class MenuCommandChecks
{
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    internal static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Hidden)!.GetValue(owner)!;
    internal static void Set(object owner, string name, object? value) => owner.GetType().GetField(name, Hidden)!.SetValue(owner, value);
    internal static void Expect(bool condition, string message) { if (!condition) throw new Exception(message); }
    internal static string Name(MenuItem item) => item.Header is TextBlock text ? text.Text : item.Header?.ToString() ?? "";
    internal static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));

    /// <summary>The methods a menu item runs when it is clicked or, for a submenu, opened.</summary>
    internal static string Handlers(MenuItem item)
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

        // Presses a button in the next dialog that opens, and gives back the dialog's text.
        async Task<string> Answer(Action run, string button)
        {
            string? seen = null; var before = Application.Current.Windows.OfType<Window>().ToHashSet();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) =>
            {
                if (Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && !before.Contains(w)) is not { } dialog) return;
                timer.Stop(); dialog.UpdateLayout();
                seen = string.Join("|", Program.Descendants(dialog).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text));
                if (Program.Descendants(dialog).OfType<Button>().FirstOrDefault(b => Equals(b.Content, button)) is { } press) press.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); else dialog.Close();
            };
            timer.Start(); run();
            for (var i = 0; i < 100 && seen == null; i++) await Task.Delay(50);
            timer.Stop();
            return seen ?? throw new Exception("No dialog opened");
        }
        async Task Until(Func<bool> done, string otherwise) { for (var i = 0; i < 100 && !done(); i++) await Task.Delay(50); Expect(done(), otherwise); }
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

        // One second of silence each, in a folder of their own.
        var files = Path.Combine(App.DataDirectory, "menu-files"); var managed = Path.Combine(App.DataDirectory, "menu-managed");
        Directory.CreateDirectory(files); Directory.CreateDirectory(managed);
        string Silence(string folder, int i)
        {
            var path = Path.Combine(folder, $"menu-{i}.wav"); using var wav = new BinaryWriter(File.Create(path));
            wav.Write("RIFF"u8); wav.Write(36 + 16000); wav.Write("WAVEfmt "u8); wav.Write(16); wav.Write((short)1); wav.Write((short)1); wav.Write(8000); wav.Write(16000); wav.Write((short)2); wav.Write((short)16);
            wav.Write("data"u8); wav.Write(16000); wav.Write(new byte[16000]); return path;
        }
        var added = Enumerable.Range(1, 3).Select(i => store.AddTrack(new Track { Title = $"Menu {i}", Artist = "Menu artist", AlbumArtist = "Menu artist", Album = "Menu album", TrackNumber = i, Location = Silence(i == 1 ? managed : files, i) }))
            .Append(store.AddTrack(new Track { Title = "Menu 4", Artist = "Menu artist", AlbumArtist = "Menu artist", Album = "Menu other", Location = Silence(files, 4) })).Append(store.AddTrack(new Track { Title = "Menu 5", Artist = "Menu someone", AlbumArtist = "Menu someone", Album = "Menu elsewhere", Location = Silence(files, 5) })).ToArray();
        var regular = store.CreatePlaylist("Menu regular"); store.AddToPlaylist(regular, added.Take(3));
        var smart = store.CreateSmartPlaylist("Menu smart", new TrackQuery { MaximumPlayCount = 0 });
        var folder = store.CreateFolder("Menu folder"); var copies = store.CreatePlaylist("Menu copies"); var cuts = store.CreatePlaylist("Menu cuts");
        TreeViewItem Node(long id) => tree.Items.OfType<TreeViewItem>().Single(n => n.Tag is Playlist p && p.Id == id);
        async Task Library() { await Call("ShowAllAudioAsync", MediaCategories.Music); await Task.Delay(100); }
        void Select(params int[] which)
        {
            grid.UnselectAll();
            foreach (var row in grid.Items.OfType<MainWindow.TrackRow>().ToArray()) if (which.Any(i => added[i] == row.Track.Id)) grid.SelectedItems.Add(row);
            Expect(grid.SelectedItems.Count == which.Length, "The songs to select aren't listed");
        }
        long[] Order(long? list = null) => store.QueryTracks(new TrackQuery { PlaylistId = list ?? regular, SortBy = "PlaylistOrder" }).OrderBy(t => t.PlaylistPosition).Select(t => t.Id).ToArray();
        var realStart = Outside.Start; var realChoose = Outside.ChooseFolder; var mediaRoot = settings.MediaRoot;
        var started = new List<System.Diagnostics.ProcessStartInfo>(); Outside.Start = started.Add; Outside.ChooseFolder = (_, _, _) => null; Clipboard.StandIn = new DataObject();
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

            // Copy, Cut and Paste, against the stand-in clipboard.
            await Library(); Select(0, 1); var picked = grid.Items.OfType<MainWindow.TrackRow>().Select(row => row.Track).Where(t => t.Id == added[0] || t.Id == added[1]).ToArray();
            foreach (var item in new[] { Bar("CopyPath"), Row("CopyPath") })
            {
                Clipboard.StandIn = new DataObject(); Click(item); await Task.Delay(50);
                Expect(Clipboard.GetText() == string.Join(Environment.NewLine, picked.Select(t => $"\"{t.Location}\"")), $"Copy as Path copied {Clipboard.GetText()}");
            }
            Click(Bar("Copy")); await Task.Delay(50);
            Node(copies).IsSelected = true; await Task.Delay(400); Open();
            var pasteHere = tree.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Tag, "PasteHere"));
            Expect(Bar("Paste").IsEnabled && pasteHere.IsEnabled, "Paste is grayed out with songs copied and a playlist open");
            Click(Bar("Paste")); await Until(() => Order(copies).SequenceEqual(picked.Select(t => t.Id)), "Copy and Paste from the menu bar didn't add the songs in their order");
            await Task.Delay(300); Select(1); Click(Bar("Cut")); await Task.Delay(50);
            Expect(Order(copies).Length == 2, "Cut took the song out before it was pasted");
            Node(folder).IsSelected = true; Open(); Expect(!pasteHere.IsEnabled && Bar("Paste").IsEnabled, "Paste on a folder isn't grayed out, or on the open playlist is");
            Node(cuts).IsSelected = true; await Task.Delay(400);
            Click(Bar("Paste")); await Until(() => Order(cuts).SequenceEqual([added[1]]) && Order(copies).SequenceEqual([added[0]]), "Cut and Paste from the menu bar didn't move the song");
            await Task.Delay(300); Open(); Expect(!Bar("Paste").IsEnabled, "A song that was cut can be pasted twice");
            Console.WriteLine("PASS Copy, Cut, Paste and Copy as Path run from the menu bar");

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

            foreach (var item in new[] { Bar("Reveal"), Row("Reveal") })
            {
                started.Clear(); Select(2); Click(item); await Task.Delay(50);
                Expect(started is [{ FileName: "explorer.exe" } info] && info.Arguments == $"/select,\"{store.GetTrack(added[2])!.Location}\"", "Show audio file in Explorer didn't open the selected song's folder");
            }
            var columns = grid.Columns.Where(c => c.Visibility == Visibility.Visible && c.CanUserResize).ToArray(); var widths = columns.Select(c => c.Width).ToArray();
            foreach (var column in columns) column.Width = new DataGridLength(333);
            Click(Bar("AutoSizeColumns")); await Task.Delay(100); grid.UpdateLayout();
            Expect(columns.All(c => c.Width.IsAuto) && columns.Any(c => Math.Abs(c.ActualWidth - 333) > 5), "Auto Size All Columns from the menu bar left the widths alone");
            for (var i = 0; i < columns.Length; i++) columns[i].Width = widths[i];
            var popup = (System.Windows.Controls.Primitives.Popup)window.FindName("BrowserOptionsPopup"); var browser = settings.ColumnBrowserVisibleSongs;
            _ = Call("SetColumnBrowserVisible", false); Click(Bar("BrowserOptions")); await Task.Delay(200);
            Expect(popup.IsOpen && settings.ColumnBrowserVisibleSongs, "Column browser options from the menu bar didn't show the browser and its options");
            popup.IsOpen = false; _ = Call("SetColumnBrowserVisible", browser);

            // Organize moves the file already in the chosen folder, and copies the one from elsewhere.
            string At(int i) => store.GetTrack(added[i])!.Location; var (inside, outside) = (At(0), At(1));
            Select(0, 1); Click(Bar("Organize")); await Task.Delay(200);
            Expect(At(0) == inside && At(1) == outside, "Organize went ahead after the folder was canceled");
            string? offered = null; Outside.ChooseFolder = (_, _, initial) => { offered = initial; return managed; };
            await Answer(() => Click(Bar("Organize")), "Cancel"); await Task.Delay(200);
            Expect(offered == mediaRoot && At(0) == inside && At(1) == outside && File.Exists(inside), "Organize went ahead after Cancel, or started in another folder");
            var plan = await Answer(() => Click(Bar("Organize")), "OK");
            Expect(plan.Contains("Organize 2 selected files") && plan.Contains("1 already in this folder will be moved.") && plan.Contains("1 from elsewhere will be copied"), $"Organize planned something else: {plan}");
            await Until(() => At(0) != inside && At(1) != outside, "Organize from the menu bar left the songs where they were");
            Expect(new[] { At(0), At(1) }.All(path => path.StartsWith(managed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(path)) && !File.Exists(inside) && File.Exists(outside) && At(2).StartsWith(files, StringComparison.OrdinalIgnoreCase), "Organize put the files in the wrong place");
            Outside.ChooseFolder = (_, _, _) => null; await Task.Delay(500); await Library(); Select(0, 1);
            Console.WriteLine("PASS Organize, Show in Explorer, Auto Size All Columns and Column browser options run from the menu bar");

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
            await Library(); _ = Call("VisualAlbums_Click", window, new RoutedEventArgs()); await Refresh(); await Task.Delay(300);
            chosen.Add((LibraryStore.VisualAlbum)Card("Menu album").Tag); Open(); Expect(Name(Bar("ArtistAlbums")) == "Show albums by Menu artist", "Show albums by doesn't name the artist");
            Click(Bar("ArtistAlbums")); for (var i = 0; i < 40 && cards.Count != 2; i++) await Task.Delay(50);
            Expect(cards.Count == 2 && cards.All(c => c.Tag is LibraryStore.VisualAlbum { Artist: "Menu artist" }), $"Show albums by the artist showed {string.Join(", ", cards.Select(c => c.Tag))} for {Field<string?>(gallery, "selectedArtist")}");
            Set(gallery, "selectedArtist", null); chosen.Clear();
            await Library(); _ = Call("SetLibraryView", false, false); await Refresh(); Select(0);

            _ = Call("ShowDiscover"); Available("Discover", ""); _ = Call("SetLibraryView", false, false);
            Console.WriteLine($"PASS Menu bar commands act on the songs or albums visibly selected, as right-clicking does ({compared} states compared)");
        }
        finally
        {
            (var current, var queue, var index) = queueState; Set(window, "current", current); Set(window, "queue", queue); Set(window, "queueIndex", index);
            Outside.Start = realStart; Outside.ChooseFolder = realChoose; Clipboard.StandIn = new DataObject(); Set(window, "trackClipboard", null); settings.MediaRoot = mediaRoot;
            store.DeletePlaylist(copies); store.DeletePlaylist(cuts); store.DeletePlaylist(regular); store.DeletePlaylist(smart); store.DeletePlaylist(folder);
            store.RemoveTracks(added); await Call("ReloadPlaylistsAsync"); await Library();
            _ = Call("SetLibraryView", visual, false); await Refresh();
        }
    }
}
