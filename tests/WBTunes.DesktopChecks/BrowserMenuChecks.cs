using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WBTunes.Audio;
using WBTunes.Core;
using WBTunes.Desktop;
using static MenuCommandChecks;
using Clipboard = WBTunes.Desktop.Clipboard;

/// <summary>Right-clicking in the column browser: which songs each command gets, what it selects, and when it is grayed out.</summary>
/// <remarks>The songs a command should get are read from the song list itself, page by page, and not from the query the command uses.</remarks>
internal static class BrowserMenuChecks
{
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static async Task RunAsync(MainWindow window)
    {
        var settings = Field<MainWindow.Settings>(window, "settings"); var store = Field<LibraryStore>(window, "store");
        var grid = (DataGrid)window.FindName("TracksGrid"); var tree = (TreeView)window.FindName("PlaylistsTree"); var search = (TextBox)window.FindName("SearchBox"); var searchField = (ComboBox)window.FindName("SearchField"); var searchedField = searchField.SelectedItem;
        var bar = ((Menu)window.FindName("MainMenu")).Items.OfType<MenuItem>().SelectMany(m => m.Items.OfType<MenuItem>()).ToArray();
        var visual = settings.VisualLibraryView; var shownBrowser = settings.ColumnBrowserVisibleSongs; var shownBrowserAlbums = settings.ColumnBrowserVisibleAlbums; var fields = settings.VisibleFacetFields;
        Task Call(string name, params object?[] arguments) => typeof(MainWindow).GetMethod(name, Hidden)!.Invoke(window, arguments) as Task ?? Task.CompletedTask;
        async Task Until(Func<bool> done, string otherwise) { for (var i = 0; i < 200 && !done(); i++) await Task.Delay(25); Expect(done(), otherwise); }
        // A later refresh, such as the one a moment after typing in the search box, takes over from one still running, so wait for the last.
        async Task Refresh()
        {
            _ = Call("RefreshAsync");
            for (Task? seen = null; seen != Latest();) { seen = Latest(); await seen; }
            Task Latest() => (Task?)typeof(MainWindow).GetField("latestRefresh", Hidden)?.GetValue(window) ?? Task.CompletedTask;
        }
        async Task Search(string text)
        {
            search.Text = text; var timer = Field<DispatcherTimer>(window, "searchTimer");
            await Until(() => !timer.IsEnabled, "The search never ran"); await Refresh();
        }

        string Status() { var line = typeof(MainWindow).GetField("Status", Hidden)?.GetValue(window) ?? typeof(MainWindow).GetProperty("Status", Hidden)!.GetValue(window)!; return (string)line.GetType().GetProperty("Text", Hidden)!.GetValue(line)!; }
        ListBox Column(string field) => Field<Dictionary<string, ListBox>>(window, "facetLists")[field];
        static string? Value(object choice) => (string?)choice.GetType().GetProperty("Value")!.GetValue(choice);
        object Choice(string field, string? value) => Column(field).Items.Cast<object>().SingleOrDefault(c => Value(c) == value)
            ?? throw new Exception($"{value} isn't in the {field} column, which holds {Column(field).Items.Count} entries while searching “{search.Text}” in {(searchField.SelectedItem as ComboBoxItem)?.Tag}");
        string?[] Chosen(string field) => Column(field).SelectedItems.Cast<object>().Select(Value).Order().ToArray();
        void Pick(string field, params string?[] values)
        {
            var list = Column(field); list.SelectedItem = Choice(field, values[0]);
            foreach (var value in values.Skip(1)) list.SelectedItems.Add(Choice(field, value));
            Expect(Chosen(field).SequenceEqual(values.Order()), $"Choosing {string.Join(", ", values)} chose {string.Join(", ", Chosen(field))}");
        }
        async Task Choose(string field, params string?[] values) { Pick(field, values); await Refresh(); }
        async Task ClearBrowser() { foreach (var field in settings.VisibleFacetFields!) Column(field).SelectedIndex = 0; await Refresh(); }

        // As the pointer does it: press, release, menu. The release opens the menu, which the check does itself, as a popup needs the real pointer.
        ListBoxItem Entry(string field, string? value)
        {
            var list = Column(field); var choice = Choice(field, value); list.ScrollIntoView(choice); list.UpdateLayout();
            return (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(choice);
        }
        void Press(string field, string? value)
        {
            var entry = Entry(field, value);
            MouseButtonEventArgs Down(RoutedEvent routed, bool handled = false) { var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = routed, Handled = handled }; entry.RaiseEvent(e); return e; }
            // As with a real press, a preview that was dealt with ends the press itself too.
            Down(Mouse.MouseDownEvent, Down(Mouse.PreviewMouseDownEvent).Handled);
        }
        MenuItem[] Open(string field)
        {
            var menu = Column(field).ContextMenu ?? throw new Exception($"The {field} column has no right-click menu");
            menu.PlacementTarget = Column(field); menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            return menu.Items.OfType<MenuItem>().Where(i => i.Visibility == Visibility.Visible).ToArray();
        }
        MenuItem Item(string field, string tag) => Open(field).SingleOrDefault(i => Equals(i.Tag, tag)) ?? throw new Exception($"The {field} column's menu has no {tag}");
        void Available(string state, string field, string expected)
        {
            var items = Open(field); var wanted = expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            Expect(wanted.IsSubsetOf(items.Select(i => (string)i.Tag)), $"{state}: the menu holds only {string.Join(", ", items.Select(Name))}");
            foreach (var item in items)
            {
                Expect(item.IsEnabled == wanted.Contains((string)item.Tag), $"{state}: {Name(item)} is {(item.IsEnabled ? "available" : $"grayed out ({item.ToolTip})")}");
                Expect(item.IsEnabled || item.ToolTip is string { Length: > 0 } && ToolTipService.GetShowOnDisabled(item), $"{state}: {Name(item)} is grayed out without a reason");
            }
        }

        // Every song the list shows, page by page and in its order.
        async Task<Track[]> Listed()
        {
            var all = new List<Track>(); var total = 0L;
            do { Set(window, "offset", all.Count); await Refresh(); all.AddRange(grid.Items.OfType<MainWindow.TrackRow>().Select(r => r.Track)); total = Field<long>(window, "total"); } while (all.Count < total);
            // The commands are then tried from the last page.
            return all.ToArray();
        }
        async Task<(string Title, string Text)?> Dialog(Action run, string? button = null, bool expected = true)
        {
            (string, string)? seen = null; var before = Application.Current.Windows.OfType<Window>().ToHashSet();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) =>
            {
                if (Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && !before.Contains(w)) is not { } dialog) return;
                timer.Stop(); dialog.UpdateLayout();
                seen = (dialog.Title, string.Join("|", Program.Descendants(dialog).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text)));
                if (Program.Descendants(dialog).OfType<Button>().FirstOrDefault(b => button != null && Equals(b.Content, button)) is { } press) press.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); else dialog.Close();
            };
            timer.Start(); run();
            for (var i = 0; i < (expected ? 200 : 12) && seen == null; i++) await Task.Delay(50);
            timer.Stop(); await Task.Delay(50);
            return seen;
        }
        long[] Queued() => Field<IReadOnlyList<QueueEntry>>(window, "queue").Select(q => q.TrackId).ToArray();
        void Quiet() { Set(window, "current", null); Set(window, "sharedPlaybackClient", null); }

        // Songs whose files are silent, and an album of more than a page whose files aren't there.
        var files = Path.Combine(App.DataDirectory, "browser-files"); Directory.CreateDirectory(files);
        string Silence(string name)
        {
            var path = Path.Combine(files, name + ".wav"); using var wav = new BinaryWriter(File.Create(path));
            wav.Write("RIFF"u8); wav.Write(36 + 16000); wav.Write("WAVEfmt "u8); wav.Write(16); wav.Write((short)1); wav.Write((short)1); wav.Write(8000); wav.Write(16000); wav.Write((short)2); wav.Write((short)16);
            wav.Write("data"u8); wav.Write(16000); wav.Write(new byte[16000]); return path;
        }
        var added = new List<long>();
        long Add(string title, string artist, string album, string genre, int number, bool there = true, string composer = "", string grouping = "")
        {
            var id = store.AddTrack(new Track { Title = title, Artist = artist, AlbumArtist = artist, Album = album, Genre = genre, Composer = composer, Grouping = grouping, TrackNumber = number, DurationMs = 1000,
                Location = there ? Silence($"{added.Count}") : Path.Combine(files, "gone", $"{added.Count}.wav") });
            added.Add(id); return id;
        }
        for (var i = 1; i <= 3; i++) Add($"Few {"alpha beta gamma".Split(' ')[i - 1]}", "Browse one", "Browse few", "Browse rock", i, composer: "Browse writer");
        Add("Few elsewhere", "Browse two", "Browse few", "Browse jazz", 1);
        for (var i = 1; i <= 2; i++) Add($"Other {i}", "Browse two", "Browse other", "Browse jazz", i, grouping: "Browse group");
        for (var i = 1; i <= 2; i++) Add($"Blank {i}", "Browse two", "", "Browse jazz", i);
        await Task.Run(() => { for (var i = 1; i <= 620; i++) Add($"Many {i % 7} {i}", "Browse one", "Browse many", "Browse rock", i, there: false); });
        var regular = store.CreatePlaylist("Browse regular"); store.AddToPlaylist(regular, [added[4], added[0], added[1], added[0], added[5]]);
        var smart = store.CreateSmartPlaylist("Browse smart", new TrackQuery { Artist = "Browse two" }); var target = store.CreatePlaylist("Browse target");
        TreeViewItem Node(long id) => tree.Items.OfType<TreeViewItem>().Single(n => n.Tag is Playlist p && p.Id == id);
        async Task Library() { await Call("ShowAllAudioAsync", MediaCategories.Music); await Task.Delay(100); }

        var realStart = Outside.Start; var started = new List<System.Diagnostics.ProcessStartInfo>(); Outside.Start = started.Add; Clipboard.StandIn = new DataObject();
        var queueState = (Field<Track?>(window, "current"), Field<IReadOnlyList<QueueEntry>>(window, "queue"), Field<int>(window, "queueIndex"));
        // Each part runs whatever happened to the others, so a run says everything that is wrong.
        var failures = new List<string>();
        async Task Check(string name, Func<Task> check)
        {
            try { await check(); Console.WriteLine("PASS " + name); }
            catch (Exception e) { failures.Add($"{name}: {(e is TargetInvocationException { InnerException: { } inner } ? inner : e).Message}"); }
        }

        // Runs every command that takes the songs, and compares what each got with what the list shows.
        async Task SameSongs(string state, string field, Track[] listed)
        {
            var ids = listed.Select(t => t.Id).ToArray(); var count = listed.Length; var before = Field<IReadOnlyList<QueueEntry>>(window, "queue");
            foreach (var (tag, expected) in new[] { ("PlayNext", new[] { -1L }.Concat(ids).Append(-2)), ("AddToQueue", new[] { -1L, -2 }.Concat(ids)) })
            {
                Set(window, "current", new Track { Id = -1 }); Set(window, "queue", new[] { new QueueEntry(-1, null), new QueueEntry(-2, null) }); Set(window, "queueIndex", 0);
                Click(Item(field, tag));
                try { await Until(() => Queued().SequenceEqual(expected), $"{state}: {tag} queued {Queued().Length - 2} songs, or in another order, for the {count} in the list"); } finally { Quiet(); }
            }
            Clipboard.StandIn = new DataObject(); Click(Item(field, "CopyPath"));
            await Until(() => Clipboard.ContainsText(), $"{state}: Copy as Path copied nothing");
            Expect(Clipboard.GetText() == string.Join(Environment.NewLine, listed.Select(t => $"\"{t.Location}\"")), $"{state}: Copy as Path copied {Clipboard.GetText().Split('\n').Length} paths, or in another order, for {count} songs");
            foreach (var (tag, title, text) in new[] { ("EditDetails", count == 1 ? "Song Info" : $"Edit {count:N0} Songs", ""), ("Convert", "", $"{count:N0} song"),
                ("RemoveFromLibrary", "Remove from library", $"Remove {ids.Distinct().Count():N0} selected track") })
            {
                var item = Item(field, tag); if (!item.IsEnabled) continue;
                var dialog = await Dialog(() => Click(item));
                Expect(dialog is { } d && d.Title.Contains(title) && d.Text.Contains(text), $"{state}: {Name(item)} opened “{dialog}” for {count} songs");
            }
            started.Clear(); Click(Item(field, "Reveal"));
            if (listed.FirstOrDefault(t => File.Exists(t.Location)) is { } there) await Until(() => started is [{ FileName: "explorer.exe" } info] && info.Arguments == $"/select,\"{there.Location}\"", $"{state}: Show in Explorer didn't show the first song that is there");
            else { await Until(() => Status() == "None of these audio files could be found.", $"{state}: Show in Explorer said “{Status()}”"); Expect(started.Count == 0, "Show in Explorer opened a folder without a song"); }
            store.RemovePlaylistPositions(target, store.QueryQueue(new TrackQuery { PlaylistId = target }).Select(q => q.PlaylistPosition!.Value).ToArray());
            var add = Item(field, "AddToPlaylist"); add.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, add));
            Expect(add.Items.OfType<MenuItem>().Select(Name).ToArray() is ["New playlist…", ..] names && names.Contains("Browse target") && !names.Contains("Browse smart"), $"{state}: Add to playlist offers the wrong playlists");
            Click(add.Items.OfType<MenuItem>().Single(i => Name(i) == "Browse target"));
            await Until(() => store.QueryQueue(new TrackQuery { PlaylistId = target, SortBy = "PlaylistOrder" }).Select(q => q.TrackId).SequenceEqual(ids.Distinct()), $"{state}: Add to playlist added other songs, or in another order");
            await Refresh(); Set(window, "queue", before);
        }

        try
        {
            settings.VisibleFacetFields = ["Genre", "Artist", "Album", "Composer", "Grouping"]; await Call("ReloadPlaylistsAsync"); _ = Call("SetLibraryView", false, false); _ = Call("SetColumnBrowserVisible", true); _ = Call("RebuildFacets");
            searchField.SelectedItem = searchField.Items.OfType<ComboBoxItem>().Single(i => Equals(i.Tag, "All"));
            await Library(); window.UpdateLayout(); Quiet();
            const string songs = "Play Shuffle PlayNext AddToQueue AddToPlaylist EditDetails Convert CopyPath Reveal ", remove = "RemoveFromLibrary ";

            await Check("Every browser column has the same short right-click menu, with the names and handlers used elsewhere", async () =>
            {
                await Choose("Album", "Browse few", "Browse other");
                foreach (var field in settings.VisibleFacetFields!)
                    Expect(string.Join("|", Open(field).Select(Name)) == "Play|Shuffle|Play next|Add to queue|Add to playlist|Edit details|Convert…|Copy as Path|Show in Explorer|Remove from library…", $"The {field} column's menu holds {string.Join("|", Open(field).Select(Name))}");
                var list = grid.ContextMenu!.Items.OfType<MenuItem>().ToArray();
                foreach (var item in Column("Album").ContextMenu!.Items.OfType<MenuItem>())
                {
                    var twin = item.Tag switch
                    {
                        "Shuffle" => null, "EditDetails" => list.Single(i => Name(i) == "Edit details"), "AddToPlaylist" => bar.Last(i => Equals(i.Tag, item.Tag)), _ => bar.First(i => Equals(i.Tag, item.Tag))
                    };
                    if (twin == null) continue;
                    Expect(Handlers(item) == Handlers(twin) && (item.Tag is "Reveal" || Name(item) == Name(twin)), $"{Name(item)} runs {Handlers(item)}, and elsewhere {Name(twin)} runs {Handlers(twin)}");
                }
                Available("Two albums", "Album", songs + remove);
            });
            await Check("Right-clicking inside a multiple selection in the browser keeps it, and outside it selects that entry", async () =>
            {
                await Choose("Album", "Browse few", "Browse other");
                Press("Album", "Browse other"); Expect(Chosen("Album").SequenceEqual(["Browse few", "Browse other"]), $"Right-clicking a selected album left {string.Join(", ", Chosen("Album"))}");
                Press("Album", "Browse many"); Expect(Chosen("Album").SequenceEqual(["Browse many"]), $"Right-clicking another album left {string.Join(", ", Chosen("Album"))}");
                Press("Album", null); Expect(Chosen("Album").SequenceEqual([null]), "Right-clicking All didn't choose it");
                Press("Genre", "Browse jazz"); Expect(Chosen("Genre").SequenceEqual(["Browse jazz"]), "Right-clicking a genre didn't choose it");
                await Refresh(); await ClearBrowser();
            });
            await Check("The Menu key opens the browser's menu on the selection", async () =>
            {
                await Choose("Album", "Browse few", "Browse other"); window.Activate();
                var entry = Entry("Album", "Browse few"); entry.Focus();
                Expect(Keyboard.FocusedElement == entry, $"The keyboard is on {Keyboard.FocusedElement}, so the key can't be tried");
                InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(entry)!, 0, Key.Apps) { RoutedEvent = Keyboard.KeyUpEvent });
                var menu = Column("Album").ContextMenu!; await Until(() => menu.IsOpen, "The Menu key opened nothing");
                try { Expect(ReferenceEquals(menu.PlacementTarget, Column("Album")) && Chosen("Album").Length == 2, "The Menu key changed what is selected"); Expect(Field<List<string>>(window, "browserMenuChoice").Order().SequenceEqual(["Browse few", "Browse other"]), "The menu acts on something else than the selection"); }
                finally { menu.IsOpen = false; }
            });
            await Check("Browser commands take every song of the selected albums, on all pages and in the list's order", async () =>
            {
                await Library(); Set(window, "sortBy", "Title"); var terms = Field<List<SortTerm>>(window, "sortTerms"); var sorted = terms.ToArray(); terms.Clear(); terms.Add(new SortTerm("Title", true)); Set(window, "desc", true);
                try
                {
                    await Choose("Album", "Browse few", "Browse many"); var listed = await Listed();
                    Expect(listed.Length == 624 && listed.Select(t => t.Title).SequenceEqual(listed.Select(t => t.Title).OrderDescending(StringComparer.InvariantCultureIgnoreCase)), $"The list shows {listed.Length} songs, or not by title");
                    // A song picked in the list doesn't narrow it down.
                    grid.SelectedItem = grid.Items[3];
                    await SameSongs("Two albums", "Album", listed);
                }
                finally { terms.Clear(); terms.AddRange(sorted); Set(window, "sortBy", sorted[0].Field); Set(window, "desc", sorted[0].Desc); await Refresh(); }
            });
            await Check("Browser commands follow the other columns and the search", async () =>
            {
                await Library(); await Choose("Artist", "Browse two"); await Choose("Album", "Browse few"); var listed = await Listed();
                Expect(listed is [{ Title: "Few elsewhere" }], "The artist column doesn't narrow the album"); await SameSongs("One artist's part of an album", "Album", listed);
                await ClearBrowser(); await Search("Few beta"); await Choose("Album", "Browse few"); listed = await Listed();
                Expect(listed is [{ Title: "Few beta" }], "The search doesn't narrow the album"); await SameSongs("A search", "Album", listed);
                await Search(""); await ClearBrowser(); await Choose("Album", "Browse many"); listed = await Listed(); await SameSongs("Songs without files", "Album", listed); await ClearBrowser();
                foreach (var (field, value, count) in new[] { ("Genre", "Browse jazz", 5), ("Artist", "Browse two", 5), ("Composer", "Browse writer", 3), ("Grouping", "Browse group", 2) })
                {
                    await Choose(field, value); listed = await Listed(); Expect(listed.Length == count, $"{field} shows {listed.Length} songs");
                    await SameSongs(field, field, listed); await ClearBrowser();
                }
            });
            await Check("A browser command waits for the list to catch up with the browser", async () =>
            {
                await Library(); await Choose("Artist", "Browse one"); await Choose("Album", "Browse many");
                // The other artist has no such album, so the album column falls back to All a moment later.
                Set(window, "current", new Track { Id = -1 }); Set(window, "queue", new[] { new QueueEntry(-1, null) }); Set(window, "queueIndex", 0);
                Press("Artist", "Browse two"); Click(Item("Artist", "AddToQueue")); await Task.Delay(700); Quiet();
                Expect(Queued().Skip(1).Order().SequenceEqual(added.Skip(3).Take(5).Order()), $"{Queued().Length - 1} songs were queued for an artist with five");
                await ClearBrowser();
            });
            await Check("Play and Shuffle in the browser queue all its songs and start one", async () =>
            {
                await Library(); await Choose("Album", "Browse few", "Browse other"); var listed = (await Listed()).Select(t => t.Id).ToArray();
                grid.SelectedItem = grid.Items[2]; Set(window, "queue", Array.Empty<QueueEntry>());
                Click(Item("Album", "Play")); await Until(() => Field<Track?>(window, "current") != null, "Play started nothing");
                Expect(Queued().SequenceEqual(listed) && Field<Track>(window, "current").Id == listed[0], $"Play queued {Queued().Length} songs or started another than the first");
                await Call("Stop_Click", window, new RoutedEventArgs()); Set(window, "queue", Array.Empty<QueueEntry>()); Quiet();
                Click(Item("Album", "Shuffle")); await Until(() => Field<Track?>(window, "current") != null, "Shuffle started nothing");
                Expect(Queued().Order().SequenceEqual(listed.Order()), "Shuffle queued other songs");
                await Call("Stop_Click", window, new RoutedEventArgs()); Quiet();
            });
            await Check("“All” removes nothing, and “(Blank)” is an entry like any other", async () =>
            {
                await Library(); await ClearBrowser(); Press("Album", null); await Refresh(); Available("All", "Album", songs);
                await Choose("Artist", "Browse two"); Press("Album", null); Available("All of an artist", "Album", songs); Available("The artist", "Artist", songs + remove);
                await SameSongs("All of an artist", "Album", await Listed());
                Press("Album", ""); await Refresh(); Available("Blank", "Album", songs + remove); var listed = await Listed();
                Expect(listed.Select(t => t.Title).Order().SequenceEqual(["Blank 1", "Blank 2"]), $"(Blank) shows {listed.Length} songs"); await SameSongs("Blank", "Album", listed);
                await ClearBrowser(); await Search("nothing has this name"); Available("Nothing found", "Album", ""); await Search("");
            });
            await Check("In a playlist the browser's menu removes from that playlist too, and in a smart one only from the library", async () =>
            {
                Node(regular).IsSelected = true; await Task.Delay(400); await Refresh();
                Available("Playlist", "Album", songs); await Choose("Album", "Browse few"); Available("Playlist, an album", "Album", songs + "RemoveOccurrences " + remove);
                var item = Item("Album", "RemoveOccurrences"); Expect(Name(item) == Name(bar.Single(i => Equals(i.Tag, "RemoveOccurrences"))) && item.InputGestureText == "Del", "It is called something else, or shows another key");
                await Choose("Genre", "Browse rock"); Expect(Item("Genre", "RemoveOccurrences").InputGestureText == "", "Delete is shown for a column where it does nothing"); await Choose("Genre", new string?[] { null });
                await Choose("Album", "Browse few"); var listed = await Listed(); Expect(listed.Length == 3, "The song that is there twice isn't listed twice"); await SameSongs("Playlist", "Album", listed);
                Click(Item("Album", "RemoveOccurrences")); await Until(() => store.QueryQueue(new TrackQuery { PlaylistId = regular }).Count == 2, "The album's songs are still in the playlist");
                Expect(store.QueryQueue(new TrackQuery { PlaylistId = regular }).Select(q => q.TrackId).Order().SequenceEqual([added[4], added[5]]) && store.GetTrack(added[0]) != null, "Removing from the playlist removed something else");
                await Task.Delay(300); Node(smart).IsSelected = true; await Task.Delay(400); await Refresh(); await Choose("Album", "Browse other"); Available("Smart playlist", "Album", songs + remove);
            });
            await Check("In a shared library the browser's menu only plays", async () =>
            {
                await Library(); using var server = new HomeShareServer(store); var ticket = server.Ticket("127.0.0.1"); Set(window, "remoteTicket", ticket); Set(window, "remoteClient", new HomeShareClient(ticket));
                try
                {
                    await Refresh(); await Choose("Album", "Browse few", "Browse other"); Available("Shared library", "Album", "Play"); var listed = await Listed();
                    foreach (var item in Open("Album").Where(i => i.Tag is "EditDetails" or "Convert" or "RemoveFromLibrary")) Expect(await Dialog(() => Click(item), expected: false) == null, $"{Name(item)} went ahead in a shared library");
                    Set(window, "queue", Array.Empty<QueueEntry>()); Click(Item("Album", "AddToQueue")); await Task.Delay(200); Expect(Queued().Length == 0, "Shared songs were queued");
                    Click(Item("Album", "Play")); await Until(() => Field<HomeShareClient?>(window, "sharedPlaybackClient") != null, "Play did nothing");
                    Expect(Field<IReadOnlyList<SharedTrack>>(window, "sharedPlaybackPage").Select(t => t.Id).SequenceEqual(listed.Select(t => t.Id)) && Field<int>(window, "sharedPlaybackIndex") == 0, "Play took other shared songs, or didn't start at the first");
                    await Task.Delay(500); await Call("Stop_Click", window, new RoutedEventArgs());
                }
                finally { Set(window, "remoteTicket", null); Set(window, "remoteClient", null); Field<System.Collections.IDictionary>(window, "remoteRows").Clear(); Quiet(); await Library(); await ClearBrowser(); }
            });
            await Check("In Albums the browser's menu acts on the browser, not on what is selected in the hidden list or the gallery", async () =>
            {
                await Library(); await Choose("Album", "Browse few"); var listed = await Listed(); grid.SelectedItem = grid.Items[0];
                _ = Call("VisualAlbums_Click", window, new RoutedEventArgs()); _ = Call("SetColumnBrowserVisible", true); await Refresh(); await Task.Delay(300);
                try { Available("Albums", "Album", songs + remove); await SameSongs("Albums", "Album", listed); }
                finally { _ = Call("SetColumnBrowserVisible", shownBrowserAlbums); _ = Call("SetLibraryView", false, false); await Refresh(); }
            });
            await Check("Remove from library in the browser removes only the chosen songs, and nothing once the choice is gone", async () =>
            {
                await Library(); await Choose("Album", "Browse other"); var item = Item("Album", "RemoveFromLibrary");
                Expect(await Dialog(() => Click(item), "Cancel") != null && store.GetTrack(added[4]) != null, "Cancel removed the songs");
                var question = await Dialog(() => Click(item), "Keep files"); Expect(question?.Text.Contains("Remove 2 selected tracks from the library and all playlists?") == true, $"It asked “{question}”");
                await Until(() => store.GetTrack(added[4]) == null && store.GetTrack(added[5]) == null, "The songs are still there");
                Expect(added.Where((_, i) => i is not (4 or 5)).All(id => store.GetTrack(id) != null), "Other songs were removed"); await Task.Delay(400);
                // The album disappears while its menu is open, which leaves the column on All.
                await Choose("Album", "Browse few"); item = Item("Album", "RemoveFromLibrary"); foreach (var id in added.Take(4)) store.RemoveTracks([id]); await Refresh();
                Expect(Chosen("Album").SequenceEqual([null]), "The album is still chosen"); Expect(await Dialog(() => Click(item), expected: false) == null, "Remove went on to the whole library");
            });
            if (failures.Count > 0) throw new Exception("Column browser menu:\n  " + string.Join("\n  ", failures));
        }
        finally
        {
            Quiet(); (var current, var queue, var index) = queueState; Set(window, "current", current); Set(window, "queue", queue); Set(window, "queueIndex", index);
            Outside.Start = realStart; Clipboard.StandIn = new DataObject(); searchField.SelectedItem = searchedField; await Search("");
            store.DeletePlaylist(regular); store.DeletePlaylist(smart); store.DeletePlaylist(target); store.RemoveTracks(added.Where(id => store.GetTrack(id) != null).ToArray());
            settings.VisibleFacetFields = fields; _ = Call("RebuildFacets"); _ = Call("SetColumnBrowserVisible", shownBrowser);
            await Call("ReloadPlaylistsAsync"); await Library(); _ = Call("SetLibraryView", visual, false); await Refresh();
        }
    }
}
