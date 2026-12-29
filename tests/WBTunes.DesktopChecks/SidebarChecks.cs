using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using WBTunes.Audio;
using WBTunes.Core;
using WBTunes.Desktop;

/// <summary>The sidebar highlights what is open, and one click on a section leaves a playlist or shared library for it.</summary>
internal static class SidebarChecks
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();

    /// <summary>Expects a window showing Songs, and leaves it there.</summary>
    public static async Task RunAsync(MainWindow window)
    {
        object? Get(string field) => typeof(MainWindow).GetField(field, Private)!.GetValue(window);
        object? Call(string method, params object?[] arguments) => typeof(MainWindow).GetMethod(method, Private)!.Invoke(window, arguments);
        T Named<T>(string name) => (T)window.FindName(name);
        var store = (LibraryStore)Get("store")!;
        var settings = (MainWindow.Settings)Get("settings")!;
        var navigation = Named<ListBox>("LibraryNavigation"); var tree = Named<TreeView>("PlaylistsTree"); var library = Named<Button>("LibraryRootButton");
        var title = Named<TextBlock>("ViewTitle"); var search = Named<TextBox>("SearchBox"); var grid = Named<DataGrid>("TracksGrid");
        var songsPane = Named<FrameworkElement>("TracksView"); var albumsPane = Named<FrameworkElement>("VisualLibraryHost"); var discoverPane = Named<FrameworkElement>("DiscoverHost");

        static IEnumerable<TreeViewItem> Nodes(ItemsControl parent) => parent.Items.OfType<TreeViewItem>().SelectMany(node => Nodes(node).Prepend(node));
        TreeViewItem Node(long id) => Nodes(tree).Single(node => node.Tag is Playlist p && p.Id == id);
        ListBoxItem Section(string tag) => navigation.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, tag));
        string[] Titles() => grid.Items.OfType<MainWindow.TrackRow>().Select(row => row.Title).ToArray();
        string Highlighted() => string.Join(", ", new[] { SidebarItem.GetIsCurrent(library) ? "library" : null, (navigation.SelectedItem as ListBoxItem)?.Tag as string }
            .Concat(Named<Panel>("SharedLibrariesPanel").Children.OfType<Button>().Select(button => SidebarItem.GetIsCurrent(button) ? "shared" : null))
            .Concat(Nodes(tree).Select(node => SidebarItem.GetIsCurrent(node) ? ((Playlist)node.Tag).Name : null)).Where(name => name != null));
        async Task Expect(string what, string highlighted, Func<bool> shown)
        {
            for (var retry = 0; retry < 100 && !(Highlighted() == highlighted && shown()); retry++) await Task.Delay(50);
            if (Highlighted() != highlighted) throw new Exception($"{what}: the sidebar highlights {Highlighted()} instead of {highlighted}");
            if (!shown()) throw new Exception($"{what}: the wrong view is showing, titled {title.Text} with {string.Join(", ", Titles().Take(5))}");
        }
        bool IsShown(string section) => section switch
        {
            "Songs" => songsPane.IsVisible && title.Text == settings.LibraryName && Titles().Contains("Section song") && Titles().Contains("Browse 0"),
            "Discover" => discoverPane.IsVisible && !songsPane.IsVisible,
            _ => albumsPane.IsVisible && !songsPane.IsVisible && settings.VisualRecentlyAdded == (section == "RecentlyAdded")
        };
        void Click(UIElement element)
        {
            foreach (var press in new[] { Mouse.MouseDownEvent, Mouse.MouseUpEvent })
                element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = press });
            // With no real button to let go of, Windows would keep the list's mouse capture, which blocks closing the window later.
            ReleaseCapture();
        }
        void Press(UIElement element, Key key) => element.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent });
        void SelectForScreenReader(ListBoxItem item)
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(navigation).GetChildren().Single(child => child is ListBoxItemAutomationPeer listed && ReferenceEquals(listed.Item, item));
            ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
        }

        var song = store.QueryTracks(new TrackQuery { Search = "Section song", Limit = 1 }).Single().Id;
        var folder = store.CreateFolder("Sidebar folder");
        var regular = store.CreatePlaylist("Sidebar list"); store.AddNewTracksToPlaylist(regular, [song]);
        var nested = store.CreatePlaylist("Sidebar nested", store.GetPlaylists().Single(p => p.Id == folder).PersistentId); store.AddNewTracksToPlaylist(nested, [song]);
        var smart = store.CreateSmartPlaylist("Sidebar smart", new TrackQuery { Search = "Section song" });
        await (Task)Call("ReloadPlaylistsAsync")!;
        async Task Open(long id, string name)
        {
            Node(id).IsSelected = true;
            await Expect($"Opening {name}", $"library, {name}", () => songsPane.IsVisible && title.Text == name && Titles().Contains("Section song") && !Titles().Contains("Browse 0"));
        }

        await Expect("Before opening a playlist", "library, Songs", () => IsShown("Songs"));
        foreach (var (id, name) in new[] { (regular, "Sidebar list"), (nested, "Sidebar nested"), (smart, "Sidebar smart") })
            foreach (var section in new[] { "Songs", "RecentlyAdded", "Albums", "Discover" })
                foreach (var way in new Action[] { () => Click(Section(section)), () => Press(Section(section), Key.Space), () => Press(Section(section), Key.Enter), () => SelectForScreenReader(Section(section)) })
                {
                    await Open(id, name);
                    way();
                    await Expect($"{section} from {name}", $"library, {section}", () => IsShown(section));
                }
        Console.WriteLine("PASS One click or key press on Songs, Recently Added, Albums or Discover leaves any playlist, and only what is open is highlighted");

        // The search and column browser choices made in a playlist belong to it.
        await Open(regular, "Sidebar list");
        search.Text = "Section"; await Task.Delay(500);
        grid.SelectAll();
        Click(Section("Songs"));
        await Expect("Songs from a searched playlist", "library, Songs", () => IsShown("Songs"));
        if (search.Text != "" || grid.SelectedItems.Count != 0) throw new Exception("Songs kept the playlist's search or selection");

        // Each list opens at its top, and Songs keeps its place while Albums is shown.
        var scroller = Program.Descendants(grid).OfType<ScrollViewer>().First();
        async Task Scroll() { scroller.ScrollToVerticalOffset(200); await Task.Delay(200); if (scroller.VerticalOffset != 200) throw new Exception("The song list is too short to check scrolling"); }
        await Scroll(); Click(Section("Albums")); await Expect("Albums from a scrolled list", "library, Albums", () => IsShown("Albums"));
        Click(Section("Songs")); await Expect("Songs again", "library, Songs", () => IsShown("Songs"));
        if (scroller.VerticalOffset != 200) throw new Exception($"Songs lost its place: {scroller.VerticalOffset}");
        var everything = store.CreatePlaylist("Sidebar everything"); store.AddNewTracksToPlaylist(everything, store.QueryTracks(new TrackQuery { Limit = 500 }).Select(track => track.Id));
        await (Task)Call("ReloadPlaylistsAsync")!;
        Node(everything).IsSelected = true;
        await Expect("A long playlist", "library, Sidebar everything", () => title.Text == "Sidebar everything" && Titles().Contains("Section chapter") && scroller.VerticalOffset == 0);
        await Scroll(); Click(Section("Songs"));
        await Expect("Songs from a scrolled playlist", "library, Songs", () => IsShown("Songs") && scroller.VerticalOffset == 0);
        store.DeletePlaylist(everything); await (Task)Call("ReloadPlaylistsAsync")!;

        // Opening another view before the last one has loaded keeps the later choice.
        await Open(regular, "Sidebar list");
        Click(Section("Albums")); Node(smart).IsSelected = true;
        await Task.Delay(500);
        await Expect("A playlist opened right after Albums", "library, Sidebar smart", () => songsPane.IsVisible && title.Text == "Sidebar smart");
        Click(Section("Songs")); Click(Section("Albums"));
        await Task.Delay(500);
        await Expect("Albums opened right after Songs", "library, Albums", () => IsShown("Albums"));

        // A folder opens nothing, so clicking it, or collapsing it over the open playlist, doesn't take the highlight from what is open.
        await Open(regular, "Sidebar list");
        Node(folder).IsSelected = true;
        await Expect("Clicking a folder", "library, Sidebar list", () => title.Text == "Sidebar list");
        await Open(nested, "Sidebar nested");
        Node(folder).IsExpanded = false;
        await Expect("Collapsing the open playlist's folder", "library, Sidebar folder", () => title.Text == "Sidebar nested");
        Node(folder).IsExpanded = true;
        await Expect("Expanding it again", "library, Sidebar nested", () => title.Text == "Sidebar nested");
        library.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Expect("The library row from a playlist", "library, Songs", () => IsShown("Songs"));
        Node(folder).IsSelected = true;
        await Expect("Clicking a folder in Songs", "library, Songs", () => IsShown("Songs"));

        // From Audiobooks, a playlist takes the highlight, and Songs goes to the music.
        Click(Section("Audiobooks"));
        await Expect("Audiobooks", "library, Audiobooks", () => title.Text == "Audiobooks");
        await Open(regular, "Sidebar list");
        Click(Section("Songs"));
        await Expect("Songs from a playlist opened from Audiobooks", "library, Songs", () => IsShown("Songs"));
        Console.WriteLine("PASS Folders, searches, Audiobooks and quick changes of mind leave the sidebar highlighting what is open");

        // A shared library is highlighted instead of the local one, and the sections lead back to the local library. Nothing answers at this address.
        var ticket = new ShareTicket("127.0.0.1", 9, new string('0', 64), new string('0', 64), "sidebar-check", "Sidebar shared");
        Call("MountSharedLibraryButton", ticket);
        var sharedButton = Named<Panel>("SharedLibrariesPanel").Children.OfType<Button>().Single(button => ReferenceEquals(button.Tag, ticket));
        foreach (var from in new[] { "Discover", "Albums", "Songs" })
        {
            Click(Section(from)); await Expect(from, $"library, {from}", () => IsShown(from));
            sharedButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Expect($"A shared library from {from}", "shared", () => songsPane.IsVisible && title.Text == "Sidebar shared");
            Click(Section("Songs"));
            await Expect("Songs from a shared library", "library, Songs", () => IsShown("Songs"));
        }
        Named<Panel>("SharedLibrariesPanel").Children.Remove(sharedButton);
        Console.WriteLine("PASS A shared library is highlighted alone, and Songs returns to the local library");

        foreach (var id in new[] { regular, nested, smart, folder }) store.DeletePlaylist(id);
        await (Task)Call("ReloadPlaylistsAsync")!;
    }
}
