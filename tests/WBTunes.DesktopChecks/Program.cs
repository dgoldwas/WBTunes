using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using WBTunes.Desktop;
using WBTunes.Core;
using WBTunes.Audio;

internal static class Program
{
    internal static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
    [STAThread]
    private static int Main()
    {
        // App.DataDirectory defaults to the user's real Music/WBTunes library. Never run checks there:
        // without an explicit --data, relaunch against a disposable library and remove it afterwards.
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--data") < 0) return RunIsolated();
        if (WBTunes.DesktopChecks.HiddenDesktop.Rerun() is { } code) return code; // every window opens on a desktop nobody sees
        WBTunes.Desktop.Clipboard.StandIn = new DataObject(); // all desktops share the real one
        WBTunes.Audio.Dlna.LocalNetwork.ListenOn = System.Net.IPAddress.Loopback; // no firewall question on the screen
        var realLibrary = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "WBTunes");
        if (!IsRealLibrary(realLibrary, realLibrary) || !IsRealLibrary(realLibrary.ToUpperInvariant() + @"\Media\..\", realLibrary) || !IsRealLibrary(System.IO.Path.Combine(realLibrary, "Copy"), realLibrary) || IsRealLibrary(realLibrary + "Test", realLibrary))
            throw new Exception("The guard for the real library doesn't recognize it");
        if (IsRealLibrary(App.DataDirectory, realLibrary)) { Console.Error.WriteLine($"Refusing to run checks on the real library: {App.DataDirectory}"); return 2; }
        Console.WriteLine("PASS Checks refuse to run on the real library");
        CheckUpdateParsing();
        CheckLegacyInstallation();
        var application = new Application();
        // Load the same app-wide styles the real App merges, so checks exercise them.
        application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/WBTunes;component/Theme.xaml") });
        if (Environment.GetCommandLineArgs().Contains(LockedSettingsChecks.Argument)) return LockedSettingsChecks.Run(application);
        CheckDlnaImages();
        foreach (var (w, h, expectedW, expectedH) in new[] { (1600, 900, 800, 450), (900, 1600, 450, 800), (32, 32, 32, 32) })
        {
            var jpeg = ArtworkCleanupWindow.Encode(SolidPng(80, 90, 100, w, h), AudioTagWriter.MissingCoverLimit, 90);
            if (jpeg == null || ImageHeader.Read(jpeg) is not { } info || info.Width != expectedW || info.Height != expectedH)
                throw new Exception("Missing artwork did not fit within 800 pixels at its original aspect ratio");
        }
        Console.WriteLine("PASS Missing artwork fits without cropping or enlarging");
        var cleanJpeg = ArtworkCleanupWindow.Encode(SolidPng(80, 90, 100, 320, 160), 800, 90)!;
        // The EXIF header points to a directory just beyond the end of its segment.
        byte[] brokenExif = [0xFF, 0xD8, 0xFF, 0xE1, 0, 16, 69, 120, 105, 102, 0, 0, 77, 77, 0, 42, 0, 0, 0, 8, .. cleanJpeg[2..]];
        var originalBytes = brokenExif.ToArray();
        if (AlbumArtLoader.DecodeImage(brokenExif, 192) is not { PixelWidth: 192, PixelHeight: 96, IsFrozen: true } ||
            AlbumArtLoader.DecodeImage(brokenExif, 0) is not { PixelWidth: 320, PixelHeight: 160 } ||
            !brokenExif.SequenceEqual(originalBytes))
            throw new Exception("Broken EXIF prevented display or changed the original artwork");
        Console.WriteLine("PASS Truncated EXIF is ignored for thumbnails and full-size covers without changing the original");
        var window = new MainWindow { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
        int exitCode = 1;
        window.Loaded += async (_, _) =>
        {
            try
            {
                // "--updates" runs only the update window's checks, for a quick answer while working on them.
                if (Environment.GetCommandLineArgs().Contains("--updates")) { await UpdateWindowChecks.RunAsync(window); exitCode = 0; window.Close(); return; }
                await SharedFileDragChecks.RunAsync(window);
                var song = new ArtworkScanTrack(1, "sample.mp3", "Test", "Band", "Band", false, null);
                var firstAlbum = new ArtworkCleanupService.MissingAlbum("Test", "Band", [song], null);
                var secondAlbum = firstAlbum with { Album = "Next" };
                var savedCovers = 0;
                var missingDialog = new MissingArtworkWindow(window, [firstAlbum, secondAlbum], 0, (album, image) =>
                {
                    if (album == firstAlbum && ImageHeader.Read(image) is { Width: 800, Height: 400 }) savedCovers++;
                    return Task.FromResult(new List<ArtworkScanTrack>());
                }) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
                missingDialog.Show();
                missingDialog.UpdateLayout();
                var applyCover = Descendants(missingDialog).OfType<Button>().Single(b => b.Content?.ToString() == "Add artwork to 1 song");
                if (applyCover.IsEnabled) throw new Exception("Artwork can be applied before preview");
                await missingDialog.LoadAsync(_ => Task.FromResult((SolidPng(1, 2, 3, 1000, 500), "Test")));
                if (!applyCover.IsEnabled) throw new Exception("Artwork preview failed");
                applyCover.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (savedCovers != 1 || applyCover.IsEnabled || !ReferenceEquals(Descendants(missingDialog).OfType<ListBox>().Single().SelectedItem, secondAlbum))
                    throw new Exception("Missing artwork did not advance safely to the next album");
                missingDialog.Close();
                Console.WriteLine("PASS Missing artwork requires a separate preview for each album");
                AlbumCleanupChecks.Run(window);
                DuplicateEntriesChecks.Run(window);
                SideTabChecks.Run(window);
                await WindowPlacementChecks.RunAsync(window);
                await CheckCoverSearch();
                CheckAlbumIdentities();
                await CheckSpectrum();
                window.UpdateLayout();
                await Task.Delay(200);
                CheckHelpWindow(window);
                var sharedFolder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "WBTunes-shares-check-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(sharedFolder);
                try
                {
                    var shares = new ShareServer(sharedFolder);
                    foreach (var name in new[] { "Band - Album.zip", "WBTunes share 2026-11-20 1015.zip" }) { System.IO.File.WriteAllBytes(System.IO.Path.Combine(sharedFolder, name), new byte[2048]); shares.Add(System.IO.Path.Combine(sharedFolder, name), "pc.tail.ts.net"); }
                    var locked = shares.Shares().Single(share => share.Name == "Band - Album.zip"); shares.SetPassword(locked.Token, "open sesame");
                    var sharesType = typeof(MainWindow).Assembly.GetType("WBTunes.Desktop.SharesWindow", throwOnError: true)!;
                    var sharesWindow = (Window)Activator.CreateInstance(sharesType, window, shares)!;
                    sharesWindow.ShowActivated = false; sharesWindow.Opacity = 0; sharesWindow.ShowInTaskbar = false; sharesWindow.Show(); sharesWindow.UpdateLayout();
                    var shareList = Descendants(sharesWindow).OfType<ListView>().Single();
                    if (shareList.Items.Count != 2) throw new Exception($"Active Shares listed {shareList.Items.Count} shares instead of 2");
                    shareList.SelectedItem = shareList.Items.Cast<object>().Single(row => row.ToString()!.Contains("Band - Album.zip")); sharesWindow.UpdateLayout();
                    var shareButtons = Descendants(sharesWindow).OfType<Button>().ToArray();
                    if (!shareButtons.Any(button => button.Content as string == "Copy link and password" && button.IsEnabled) || !shareButtons.Any(button => button.Content as string == "Stop sharing…" && button.IsEnabled))
                        throw new Exception("Active Shares doesn't offer the link and password, or stopping, for a protected share");
                    // The system ListView is white in either theme; in dark mode its rows and headings must be light on dark.
                    var applyTheme = typeof(MainWindow).Assembly.GetType("WBTunes.Desktop.ThemePalette", throwOnError: true)!.GetMethod("Apply", new[] { typeof(bool), typeof(string), typeof(bool) })!;
                    applyTheme.Invoke(null, new object[] { true, "Butter", true }); sharesWindow.UpdateLayout();
                    static double Lightness(Brush brush) => brush is SolidColorBrush { Color: var c } ? (.2126 * c.R + .7152 * c.G + .0722 * c.B) / 255 : -1;
                    var heading = Descendants(shareList).OfType<GridViewColumnHeader>().First(header => header.Content as string == "Name");
                    var shareRow = Descendants(shareList).OfType<ListViewItem>().First();
                    var darkReadable = Lightness(shareList.Background) is >= 0 and < .3 && Lightness(heading.Foreground) > .5 && Lightness(shareRow.Foreground) > .5;
                    applyTheme.Invoke(null, new object[] { false, "Butter", true });
                    if (!darkReadable) throw new Exception("Active Shares isn't light text on a dark list in dark mode");
                    sharesWindow.Close(); shares.Dispose();
                }
                finally { System.IO.Directory.Delete(sharedFolder, recursive: true); }
                Console.WriteLine("PASS Active Shares lists each share, offers its link, password and Stop sharing, and is readable in dark mode");
                {
                    // Another program holds the list of shares: WBTunes says so, keeps it, and reads it at the next try.
                    var serverField = typeof(MainWindow).GetField("shareServer", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var startShares = typeof(MainWindow).GetMethod("StartShareServer", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    (serverField.GetValue(window) as IDisposable)?.Dispose(); serverField.SetValue(window, null);
                    System.IO.Directory.CreateDirectory(MainWindow.SharedFilesFolder);
                    var shareList = System.IO.Path.Combine(MainWindow.SharedFilesFolder, "shares.json"); System.IO.File.WriteAllText(shareList, "{\"Secret\":\"AAAA\",\"Shares\":[]}");
                    string? problem;
                    using (new System.IO.FileStream(shareList, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.None)) problem = (string?)startShares.Invoke(window, null);
                    if (problem?.Contains(shareList) != true || serverField.GetValue(window) != null) throw new Exception("A held list of shares was not reported, or an empty one took its place");
                    if (startShares.Invoke(window, null) != null || serverField.GetValue(window) == null) throw new Exception("A list of shares was not read after the other program let go");
                    Console.WriteLine("PASS A held list of shares is reported once and read at the next try");
                }
                var originalWindowWidth = window.Width;
                var originalWindowHeight = window.Height;
                window.Width = 860; window.Height = 700; window.UpdateLayout();
                var compactSearch = (TextBox)window.FindName("SearchBox");
                var compactSeek = (Slider)window.FindName("SeekBar");
                var compactPlaylists = (TreeView)window.FindName("PlaylistsTree");
                var compactPill = (Border)window.FindName("SearchPill"); if (compactPill.ActualWidth < 30 || compactSeek.ActualWidth < 120 || compactPlaylists.ActualHeight < 30) throw new Exception($"Player or playlist controls are clipped at a compact logical size (search {compactPill.ActualWidth:0}, seek {compactSeek.ActualWidth:0}, playlists {compactPlaylists.ActualHeight:0})");
                window.Width = originalWindowWidth; window.Height = originalWindowHeight; window.UpdateLayout();
                await TopBarChecks.RunAsync(window);
                var mainMenu = (Menu)window.FindName("MainMenu");
                var menus = mainMenu.Items.OfType<MenuItem>().ToDictionary(m => m.Header.ToString()!);
                var fileItems = menus["_File"].Items;
                if (fileItems.Count != 11 || fileItems[4] is not MenuItem { Header: "Convert…" } || fileItems[9] is not Separator || fileItems[10] is not MenuItem { Header: "Quit", InputGestureText: "Alt+F4" } quit)
                    throw new Exception("File should have Convert… and end with a separator and Quit (Alt+F4)");
                if (!menus.ContainsKey("_Playlists") || !menus.ContainsKey("_Sharing") ||
                    !menus["_Library"].Items.OfType<MenuItem>().Any(m => Equals(m.Header, "Find Missing Artwork…")) ||
                    !menus["_Library"].Items.OfType<MenuItem>().Any(m => Equals(m.Header, "Clean Up Album Folders…")) ||
                    !menus["_Library"].Items.OfType<MenuItem>().Any(m => Equals(m.Header, "Clean Up All Album Folders…")) ||
                    !menus["_Library"].Items.OfType<MenuItem>().Any(m => Equals(m.Header, "Find Duplicate Entries…")))
                    throw new Exception("Library, playlist or sharing commands are misplaced");
                Console.WriteLine("PASS Main menu fits and groups library, playlist and sharing commands");
                Console.WriteLine("PASS Player and playlist controls fit at 860 by 700 logical pixels");
                var grid = (DataGrid)window.FindName("TracksGrid");
                var presets = new ContextMenu();
                typeof(MainWindow).GetMethod("PopulateColumnMenu", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { presets, true });
                int VisibleFields() => grid.Columns.Count(c => !string.IsNullOrEmpty(c.SortMemberPath) && c.Visibility == Visibility.Visible);
                if (VisibleFields() != 9) throw new Exception("A new library should start with nine song fields");
                foreach (var (label, expected) in new[] { ("Detailed columns", 17), ("Compact columns", 9) })
                {
                    presets.Items.OfType<MenuItem>().Single(item => Equals(item.Header, label)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    if (VisibleFields() != expected) throw new Exception(label + " showed the wrong fields");
                }
                Console.WriteLine("PASS Song column presets switch between nine and seventeen fields");
                var header = Descendants(grid).OfType<DataGridColumnHeader>().FirstOrDefault(h => h.Column is { CanUserResize: true });
                if (header?.ContextMenu == null || ReferenceEquals(header.ContextMenu, grid.ContextMenu)) throw new Exception("Column header did not get its own context menu");
                Console.WriteLine("PASS Column headers have a dedicated context menu separate from track actions");
                if (grid.ContextMenu == null || !grid.ContextMenu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Remove from library…"))) throw new Exception("Remove from library action is missing");
                Console.WriteLine("PASS Track menu exposes removal from the library");
                var songsView = (System.Windows.Controls.Primitives.ButtonBase)window.FindName("SongsViewButton");
                var albumsView = (System.Windows.Controls.Primitives.ButtonBase)window.FindName("AlbumsViewButton");
                var tracksView = (FrameworkElement)window.FindName("TracksView");
                var visualHost = (ContentControl)window.FindName("VisualLibraryHost");
                albumsView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(100); window.UpdateLayout();
                if (tracksView.Visibility != Visibility.Collapsed || visualHost.Visibility != Visibility.Visible || visualHost.Content is not UserControl || songsView.IsEnabled == false)
                    throw new Exception("Albums view did not replace the song table with an embedded visual browser");
                Console.WriteLine("PASS Albums view is embedded beside the existing song table");
                {
                    const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                    var gallery = visualHost.Content;
                    var sortBox = (ComboBox)gallery.GetType().GetField("sortBox", fields)!.GetValue(gallery)!;
                    var cache = (System.Collections.IList)gallery.GetType().GetField("albumGroups", fields)!.GetValue(gallery)!;
                    for (int retry = 0; retry < 40 && cache.Count == 0; retry++) await Task.Delay(50);
                    typeof(MainWindow).GetMethod("ReleaseIdleCaches", fields)!.Invoke(window, null);
                    var groups = cache[0];
                    var original = sortBox.SelectedItem;
                    sortBox.SelectedItem = sortBox.Items.OfType<ComboBoxItem>().First(i => Equals(i.Tag, "Year"));
                    await Task.Delay(150);
                    if (cache.Count != 1 || !Equals(groups, cache[0])) throw new Exception("Album sort repeated grouping");
                    sortBox.SelectedItem = original;
                    Console.WriteLine("PASS Changing album sort reuses the existing groups");
                }
                songsView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); window.UpdateLayout();
                if (tracksView.Visibility != Visibility.Visible || visualHost.Visibility != Visibility.Collapsed || albumsView.IsEnabled == false)
                    throw new Exception("Songs view did not restore the song table");
                typeof(MainWindow).GetMethod("ReleaseIdleCaches", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                if (((System.Collections.IList)visualHost.Content.GetType().GetField("albumGroups", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(visualHost.Content)!).Count != 0)
                    throw new Exception("Hidden album groups remained cached after idle cleanup");
                Console.WriteLine("PASS Songs and Albums view selection restores the matching library pane");
                header.ApplyTemplate();
                var gripper = (Thumb?)header.Template.FindName("PART_RightHeaderGripper", header);
                if (!grid.CanUserResizeColumns || gripper == null || gripper.Width < 8 || gripper.ToolTip == null) throw new Exception("Column resize grip is unavailable or not discoverable");
                var originalWidth = header.Column.ActualWidth;
                gripper.RaiseEvent(new DragStartedEventArgs(0, 0)); gripper.RaiseEvent(new DragDeltaEventArgs(40, 0)); gripper.RaiseEvent(new DragCompletedEventArgs(40, 0, false));
                window.UpdateLayout();
                if (header.Column.ActualWidth <= originalWidth) throw new Exception("Column resize grip did not change the column width");
                Console.WriteLine("PASS Column boundaries expose a working resize grip");
                if (window.FindName("ElapsedText") is not TextBlock || window.FindName("RemainingText") is not TextBlock || window.FindName("SeekBar") is not Slider) throw new Exception("Playback status bar controls are missing");
                Console.WriteLine("PASS Player bar exposes elapsed time, remaining time and seek controls");
                var seek = (Slider)window.FindName("SeekBar"); seek.Maximum = 100; seek.Value = 20; seek.ApplyTemplate(); window.UpdateLayout();
                var seekTrack = (System.Windows.Controls.Primitives.Track?)seek.Template.FindName("PART_Track", seek);
                if (seekTrack?.Thumb == null || seekTrack.Thumb.ActualWidth < 10 || seek.ActualHeight < 8) throw new Exception("Seek thumb or track is too small");
                seekTrack.Thumb.RaiseEvent(new DragStartedEventArgs(0, 0)); seekTrack.Thumb.RaiseEvent(new DragDeltaEventArgs(60, 0)); seekTrack.Thumb.RaiseEvent(new DragCompletedEventArgs(60, 0, false));
                if (seek.Value <= 20) throw new Exception("Dragging the seek thumb did not move the slider");
                var mute = (Button)window.FindName("MuteButton"); mute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (mute.ToolTip?.ToString() != "Unmute") throw new Exception("Mute button did not toggle");
                mute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Console.WriteLine("PASS Seek thumb moves and mute toggles without changing volume");
                var sidebarGrip = (GridSplitter)window.FindName("SidebarSplitter");
                sidebarGrip.ApplyTemplate();
                var gripBackground = sidebarGrip.Template.FindName("GripBackground", sidebarGrip) as Border;
                var gripMark = sidebarGrip.Template.FindName("GripMark", sidebarGrip) as Border;
                if (sidebarGrip.ActualWidth < 8 || gripBackground?.Background is not SolidColorBrush || gripMark?.Background is not SolidColorBrush || gripMark.ActualHeight < 35)
                    throw new Exception("Sidebar resize grip is not visible or lacks a full-width hit target");
                Console.WriteLine("PASS Sidebar has a resize grip with a full-height hit target");
                var darkMenu = (MenuItem)window.FindName("DarkModeMenu");
                darkMenu.IsChecked = true; darkMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (Application.Current.Resources["SurfaceBackground"] is not SolidColorBrush darkBrush || darkBrush.Color.R > 80) throw new Exception("Dark mode palette did not apply");
                if (((TextBox)window.FindName("SearchBox")).CaretBrush is not SolidColorBrush darkCaret || darkCaret.Color.R < 180) throw new Exception("The text cursor is not visible in dark mode");
                var darkField = new TextBox(); ((Panel)((Border)window.FindName("TracksView")).Parent).Children.Add(darkField); darkField.ApplyTemplate();
                var darkFieldCaret = darkField.CaretBrush as SolidColorBrush; ((Panel)darkField.Parent).Children.Remove(darkField);
                if (darkFieldCaret == null || darkFieldCaret.Color.R < 180) throw new Exception("Text fields do not use a visible cursor in dark mode");
                Console.WriteLine("PASS The text cursor is visible in dark mode");

                window.IsEnabled = false; window.UpdateLayout();
                var disabledFacet = Descendants((DependencyObject)window.FindName("FacetGrid")).OfType<ListBox>().First();
                if (Descendants(disabledFacet).OfType<Border>().FirstOrDefault()?.Background is not SolidColorBrush disabledFacetBrush || disabledFacetBrush.Color.A > 0 && disabledFacetBrush.Color.R > 80) throw new Exception("Column browser lists lose the dark theme while the window is disabled");
                window.IsEnabled = true;
                if (gripMark.Background is not SolidColorBrush darkMark || darkMark.Color.A < 0x20) throw new Exception("Sidebar grip has no visible mark in dark mode");
                darkMenu.IsChecked = false; darkMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (Application.Current.Resources["SurfaceBackground"] is not SolidColorBrush lightBrush || lightBrush.Color.R < 220) throw new Exception("Light mode palette did not restore");
                Console.WriteLine("PASS Dark and light palettes switch at runtime");
                var groupedRows = new[] { new MainWindow.TrackRow(new WBTunes.Core.Track { Title = "One", Album = "Group A" }, "Album", new Dictionary<string, long>()), new MainWindow.TrackRow(new WBTunes.Core.Track { Title = "Two", Album = "Group A" }, "Album", new Dictionary<string, long>()) };
                grid.ItemsSource = groupedRows;
                var groupedView = System.Windows.Data.CollectionViewSource.GetDefaultView(grid.ItemsSource);
                groupedView.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(MainWindow.TrackRow.GroupLabel)));
                grid.UpdateLayout();
                var groupExpander = Descendants(grid).OfType<Expander>().FirstOrDefault() ?? throw new Exception("Grouped tracks did not show an expander");
                groupExpander.IsExpanded = false;
                if (groupExpander.IsExpanded) throw new Exception("Song group did not collapse");
                Console.WriteLine("PASS Grouped songs have collapsible headers");
                var windowType = typeof(MainWindow);
                var sortField = windowType.GetField("sortBy", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var directionField = windowType.GetField("desc", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var termsField = windowType.GetField("sortTerms", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var playlistField = windowType.GetField("playlistId", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var remember = windowType.GetMethod("RememberViewSort", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var restore = windowType.GetMethod("RestoreViewSort", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var terms = (List<SortTerm>)termsField.GetValue(window)!;
                if ((string)sortField.GetValue(window)! != "Album") throw new Exception("New library did not default to album sorting");
                terms.Clear(); terms.Add(new SortTerm("Artist", true)); sortField.SetValue(window, "Artist"); directionField.SetValue(window, true); remember.Invoke(window, null);
                playlistField.SetValue(window, (long?)42); restore.Invoke(window, null);
                if ((string)sortField.GetValue(window)! != "Album") throw new Exception("New playlist did not default to album sorting");
                terms.Clear(); terms.Add(new SortTerm("PlaylistOrder")); sortField.SetValue(window, "PlaylistOrder"); directionField.SetValue(window, false); remember.Invoke(window, null);
                playlistField.SetValue(window, null); restore.Invoke(window, null);
                if ((string)sortField.GetValue(window)! != "Artist" || !(bool)directionField.GetValue(window)!) throw new Exception("Library sort was not restored");
                playlistField.SetValue(window, (long?)42); restore.Invoke(window, null);
                if ((string)sortField.GetValue(window)! != "PlaylistOrder") throw new Exception("Playlist sort was not restored");
                playlistField.SetValue(window, null); restore.Invoke(window, null);
                Console.WriteLine("PASS Library and playlists remember independent sort orders with album as default");
                var liveStore = (LibraryStore)windowType.GetField("store", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                var playlistA = liveStore.CreatePlaylist("UI A"); var playlistB = liveStore.CreatePlaylist("UI B"); var smartTarget = liveStore.CreateSmartPlaylist("UI Smart", new TrackQuery());
                var reload = windowType.GetMethod("ReloadPlaylistsAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
                await (Task)reload.Invoke(window, null)!;
                var tree = (TreeView)window.FindName("PlaylistsTree");
                TreeViewItem Node(long id) => tree.Items.OfType<TreeViewItem>().First(x => x.Tag is Playlist p && p.Id == id);
                Node(playlistA).IsSelected = true; await Task.Delay(400);
                var visualType = typeof(MainWindow).Assembly.GetType("WBTunes.Desktop.VisualAlbumsWindow", throwOnError: true)!;
                var dpiWidth = visualType.GetMethod("ArtworkPixelWidth", BindingFlags.Static | BindingFlags.NonPublic)!;
                int Pixels(double scale) => (int)dpiWidth.Invoke(null, new object[] { 184d, scale })!;
                if (Pixels(1) != 192 || Pixels(1.5) != 320 || Pixels(2) != 384 || Pixels(8) != 768) throw new Exception("Artwork decode size does not follow DPI or the memory cap");
                Console.WriteLine("PASS Album artwork decode resolution follows DPI with a memory cap");
                var noOpPlay = new Func<TrackQuery, QueueEntry, bool, Task>((_, _, _) => Task.CompletedTask);
                var visualControl = Activator.CreateInstance(visualType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                    new object?[] { liveStore, new TrackQuery(), true, noOpPlay, "Artist", (Action<string>)(_ => { }), null, false, 0, (Action<string?, bool, int>)((_, _, _) => { }) }, null)!;
                var artworkCache = (System.Collections.IDictionary)visualType.GetField("artworkCache", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(visualControl)!;
                var artworkBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/aWQAAAAASUVORK5CYII=");
                var cachedCover = new System.Windows.Media.Imaging.BitmapImage(); using (var artworkStream = new System.IO.MemoryStream(artworkBytes)) { cachedCover.BeginInit(); cachedCover.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; cachedCover.StreamSource = artworkStream; cachedCover.EndInit(); cachedCover.Freeze(); }
                if (visualType.GetMethod("UpdateNowPlaying") != null || visualType.GetField("nowPlayingPanel", BindingFlags.Instance | BindingFlags.NonPublic) != null)
                    throw new Exception("Removed Now Playing panel is still present");
                Console.WriteLine("PASS Visual library does not expose a redundant Now Playing panel");
                var artworkPath = System.IO.Path.Combine(App.DataDirectory, "cached-cover.mp3"); var unrelatedArtworkPath = System.IO.Path.Combine(App.DataDirectory, "other-cover.mp3");
                artworkCache[artworkPath] = cachedCover; artworkCache[unrelatedArtworkPath] = cachedCover;
                visualType.GetMethod("InvalidateArtwork")!.Invoke(visualControl, new object[] { new[] { artworkPath } });
                var invalidationPassed = !artworkCache.Contains(artworkPath) && artworkCache.Contains(unrelatedArtworkPath);
                visualType.GetMethod("Shutdown")!.Invoke(visualControl, null);
                if (!invalidationPassed) throw new Exception("Artwork invalidation did not evict only the edited source");
                Console.WriteLine("PASS Artwork edits evict only affected album-cover cache entries");
                var firstPlaylistFile = System.IO.Path.Combine(App.DataDirectory, "playlist-first.mp3");
                var secondPlaylistFile = System.IO.Path.Combine(App.DataDirectory, "playlist-second.mp3");
                System.IO.File.WriteAllText(firstPlaylistFile, "test fixture"); System.IO.File.WriteAllText(secondPlaylistFile, "test fixture");
                var firstPlaylistTrack = liveStore.AddTrack(new WBTunes.Core.Track { Title = "First occurrence", Artist = "Playlist artist", Album = "Playlist album", Location = firstPlaylistFile });
                var secondPlaylistTrack = liveStore.AddTrack(new WBTunes.Core.Track { Title = "Second occurrence", Artist = "Playlist artist", Album = "Playlist album", Location = secondPlaylistFile });
                liveStore.AddToPlaylist(playlistA, new[] { firstPlaylistTrack, secondPlaylistTrack, firstPlaylistTrack });
                liveStore.AddToPlaylist(playlistA, Enumerable.Repeat(firstPlaylistTrack, 60));
                var playlistOccurrenceCountBeforeShare = liveStore.CountTracks(new TrackQuery { PlaylistId = playlistA });
                await (Task)windowType.GetMethod("RefreshAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                ((System.Windows.Controls.Primitives.ButtonBase)window.FindName("AlbumsViewButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(200); window.UpdateLayout();
                var playlistEntryNames = Descendants((DependencyObject)visualHost.Content!).OfType<Button>().Select(b => System.Windows.Automation.AutomationProperties.GetName(b)).Where(n => n.StartsWith("Playlist position ", StringComparison.Ordinal)).ToArray();
                if (playlistEntryNames.Length != 60 || !playlistEntryNames.Take(3).SequenceEqual(new[] { "Playlist position 1, First occurrence, Playlist artist", "Playlist position 2, Second occurrence, Playlist artist", "Playlist position 3, First occurrence, Playlist artist" }))
                    throw new Exception("Visual playlist did not preserve the first page of ordered duplicate occurrences");
                var nextVisualPage = (Button)window.FindName("NextPageButton");
                if (!nextVisualPage.IsEnabled) throw new Exception("Visual playlist did not enable the next page");
                nextVisualPage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(150); window.UpdateLayout();
                playlistEntryNames = Descendants((DependencyObject)visualHost.Content!).OfType<Button>().Select(b => System.Windows.Automation.AutomationProperties.GetName(b)).Where(n => n.StartsWith("Playlist position ", StringComparison.Ordinal)).ToArray();
                if (!playlistEntryNames.SequenceEqual(new[] { "Playlist position 61, First occurrence, Playlist artist", "Playlist position 62, First occurrence, Playlist artist", "Playlist position 63, First occurrence, Playlist artist" }))
                    throw new Exception("Visual playlist did not preserve occurrence identities on the next page");
                Console.WriteLine("PASS Visual playlist pages ordered repeated occurrences without building the full list UI");
                ((System.Windows.Controls.Primitives.ButtonBase)window.FindName("SongsViewButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(100);
                var dropData = new DataObject(); dropData.SetData(DataFormats.FileDrop, new[] { @"C:\example\album" });
                var dragConstructor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single();
                DragEventArgs DragArgs(DependencyObject target) { var value = (DragEventArgs)dragConstructor.Invoke(new object[] { dropData, DragDropKeyStates.LeftMouseButton, DragDropEffects.Copy, target, new Point() }); value.RoutedEvent = DragDrop.DragOverEvent; value.Source = target; return value; }
                var libraryDrop = DragArgs((Button)window.FindName("LibraryRootButton"));
                windowType.GetMethod("Library_DragOver", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { window, libraryDrop });
                if (libraryDrop.Effects != DragDropEffects.Copy) throw new Exception("Library did not accept an Explorer folder drop");
                var playlistDrop = DragArgs(Node(playlistA));
                windowType.GetMethod("Playlist_DragOver", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { tree, playlistDrop });
                if (playlistDrop.Effects != DragDropEffects.Copy) throw new Exception("Playlist did not accept an Explorer folder drop");
                var gridDrop = DragArgs(grid);
                windowType.GetMethod("Tracks_DragOver", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { grid, gridDrop });
                if (gridDrop.Effects != DragDropEffects.Copy) throw new Exception("Song list did not accept an Explorer folder drop");
                var smartDrop = DragArgs(Node(smartTarget));
                windowType.GetMethod("Playlist_DragOver", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { tree, smartDrop });
                if (smartDrop.Effects != DragDropEffects.None) throw new Exception("Smart playlist incorrectly accepted manually dropped tracks");
                Console.WriteLine("PASS Library, regular playlist and song list accept Explorer file drops; smart playlists reject them");
                // Songs dragged out carry their files for Explorer, but WBTunes' own targets must not take them for an import.
                var payload = new DataObject(); payload.SetData("WBTunesTracks", new[] { firstPlaylistTrack });
                var lookups = 0;
                IEnumerable<string> DraggedFiles() { lookups++; return new[] { firstPlaylistFile, secondPlaylistFile, firstPlaylistFile, "", System.IO.Path.Combine(App.DataDirectory, "missing.mp3") }; }
                dropData = (DataObject)windowType.Assembly.GetType("WBTunes.Desktop.TrackFileDrag")!.GetMethod("Create")!.Invoke(null, new object[] { payload, (Func<IEnumerable<string>>)DraggedFiles })!;
                var ownLibraryDrop = DragArgs((Button)window.FindName("LibraryRootButton"));
                windowType.GetMethod("Library_DragOver", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { window, ownLibraryDrop });
                var ownGridDrop = DragArgs(grid);
                windowType.GetMethod("Tracks_DragOver", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { grid, ownGridDrop });
                var ownPlaylistDrop = DragArgs(Node(playlistA));
                windowType.GetMethod("Playlist_DragOver", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { tree, ownPlaylistDrop });
                if (ownLibraryDrop.Effects != DragDropEffects.None || ownGridDrop.Effects != DragDropEffects.None || ownPlaylistDrop.Effects != DragDropEffects.Copy)
                    throw new Exception("Songs dragged within WBTunes were treated as files from Explorer");
                if (lookups != 0) throw new Exception("A drag within WBTunes looked up the songs' files");
                // Read the files the way Explorer does, through OLE.
                var hdrop = new System.Runtime.InteropServices.ComTypes.FORMATETC { cfFormat = 15, dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL };
                ((System.Runtime.InteropServices.ComTypes.IDataObject)dropData).GetData(ref hdrop, out var medium);
                var fileList = System.Runtime.InteropServices.Marshal.PtrToStringUni(GlobalLock(medium.unionmember) + 20, (firstPlaylistFile + secondPlaylistFile).Length + 3)!;
                GlobalUnlock(medium.unionmember); ReleaseStgMedium(ref medium);
                if (fileList != firstPlaylistFile + "\0" + secondPlaylistFile + "\0\0") throw new Exception("Explorer was not given exactly the songs' existing files: " + fileList.Replace('\0', '|'));
                Console.WriteLine("PASS Songs dragged out give Explorer their audio files, and drags within WBTunes are not taken for imports");
                var orderColumn = grid.Columns.First(x => x.SortMemberPath == "PlaylistOrder");
                if (orderColumn.Visibility != Visibility.Visible || (string)sortField.GetValue(window)! != "Album") throw new Exception("Playlist order column or default sort did not appear");
                var sorting = windowType.GetMethod("Tracks_Sorting", BindingFlags.NonPublic | BindingFlags.Instance)!;
                sorting.Invoke(window, new object[] { grid, new DataGridSortingEventArgs(orderColumn) }); await Task.Delay(400);
                Node(playlistB).IsSelected = true; await Task.Delay(400);
                if ((string)sortField.GetValue(window)! != "Album") throw new Exception("New playlist reused another playlist sort");
                Node(playlistA).IsSelected = true; await Task.Delay(400);
                if ((string)sortField.GetValue(window)! != "PlaylistOrder") throw new Exception("Switching playlists lost playlist order sort");
                windowType.GetMethod("AllAudio_Click", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { window, new RoutedEventArgs() }); await Task.Delay(400);
                if (orderColumn.Visibility != Visibility.Collapsed || (string)sortField.GetValue(window)! != "Artist") throw new Exception("Returning to library did not restore its sort");
                Node(playlistA).IsSelected = true; await Task.Delay(400);
                if ((string)sortField.GetValue(window)! != "PlaylistOrder") throw new Exception("Selecting the same playlist after the library failed");
                grid.UpdateLayout();
                var liveHeader = Descendants(grid).OfType<DataGridColumnHeader>().FirstOrDefault(x => x.Column?.SortMemberPath == "Title") ?? throw new Exception("Title header disappeared");
                liveHeader.ApplyTemplate();
                var liveGrip = (Thumb?)liveHeader.Template.FindName("PART_RightHeaderGripper", liveHeader) ?? throw new Exception("Resize grip disappeared");
                var liveWidth = liveHeader.Column.ActualWidth;
                liveGrip.RaiseEvent(new DragStartedEventArgs(0, 0)); liveGrip.RaiseEvent(new DragDeltaEventArgs(25, 0)); liveGrip.RaiseEvent(new DragCompletedEventArgs(25, 0, false)); grid.UpdateLayout();
                if (liveHeader.Column.ActualWidth <= liveWidth) throw new Exception("Column resize failed after switching views");
                Console.WriteLine("PASS Playlist switches restore sorting and preserve usable column resizing");
                var otherAlbumTrack = liveStore.AddTrack(new WBTunes.Core.Track { Title = "Keep", Album = "Keep album", Location = System.IO.Path.Combine(App.DataDirectory, "keep.mp3") });
                liveStore.AddToPlaylist(playlistB, Enumerable.Repeat(firstPlaylistTrack, 501).Append(secondPlaylistTrack).Append(otherAlbumTrack));
                Node(playlistB).IsSelected = true; await Task.Delay(400);
                await (Task)windowType.GetMethod("RefreshAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                async Task<IReadOnlyList<WBTunes.Core.Track>> CleanUpSelection() => await (Task<IReadOnlyList<WBTunes.Core.Track>>)windowType.GetMethod("CleanUpSelectionAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                grid.SelectAll(); var wholeList = await CleanUpSelection();
                if (grid.SelectedItems.Count != 500 || wholeList.Count != 503 || !wholeList.Any(x => x.Id == secondPlaylistTrack) || !wholeList.Any(x => x.Id == otherAlbumTrack)) throw new Exception("Clean Up Album Folders left out selected albums after the first page");
                grid.UnselectAll(); grid.SelectedItem = grid.Items[0];
                if ((await CleanUpSelection()).Count != 1) throw new Exception("Clean Up Album Folders took more than the selected song");
                Console.WriteLine("PASS Clean Up Album Folders covers the whole list once every song on the page is selected");
                var albumFacet = ((Dictionary<string, ListBox>)windowType.GetField("facetLists", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!)["Album"];
                var targetAlbum = albumFacet.Items.Cast<object>().First(x => Equals(x.GetType().GetProperty("Value")!.GetValue(x), "Playlist album"));
                if (MainWindow.PathText(new[] { liveStore.GetTrack(firstPlaylistTrack)!, liveStore.GetTrack(secondPlaylistTrack)! }) != $"\"{firstPlaylistFile}\"{Environment.NewLine}\"{secondPlaylistFile}\"") throw new Exception("Copy as Path did not give each full path on its own line");
                Console.WriteLine("PASS Copy as Path gives each song's full path on its own line");
                albumFacet.SelectedItems.Clear(); albumFacet.SelectedItems.Add(targetAlbum);
                var keySource = PresentationSource.FromVisual(window) ?? throw new Exception("No presentation source for album Delete key");
                albumFacet.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.Delete) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                for (var attempt = 0; attempt < 100 && liveStore.CountTracks(new TrackQuery { PlaylistId = playlistB }) != 1; attempt++) await Task.Delay(50);
                if (liveStore.CountTracks(new TrackQuery { PlaylistId = playlistB }) != 1 || liveStore.QueryTracks(new TrackQuery { PlaylistId = playlistB }).Single().Id != otherAlbumTrack || liveStore.GetTrack(firstPlaylistTrack) == null || liveStore.CountTracks(new TrackQuery { PlaylistId = playlistA }) != playlistOccurrenceCountBeforeShare)
                    throw new Exception("Album Delete did not remove all matching occurrences only from the selected playlist");
                await Task.Delay(500);
                Console.WriteLine("PASS Delete on an album removes every matching playlist occurrence without deleting library tracks or changing other playlists");
                windowType.GetMethod("AllAudio_Click", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { window, new RoutedEventArgs() }); await Task.Delay(400);
                var dragRows = new[] { new MainWindow.TrackRow(new WBTunes.Core.Track { Id = 11, Title = "First" }), new MainWindow.TrackRow(new WBTunes.Core.Track { Id = 12, Title = "Second" }) };
                grid.ItemsSource = dragRows; grid.UpdateLayout(); grid.SelectedItems.Clear(); grid.SelectedItems.Add(dragRows[0]); grid.SelectedItems.Add(dragRows[1]);
                grid.ScrollIntoView(dragRows[0]); grid.UpdateLayout();
                var dragRow = grid.ItemContainerGenerator.ContainerFromItem(dragRows[0]) as DataGridRow ?? throw new Exception("Drag test row was not realized");
                var mouseDown = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
                typeof(System.Windows.Input.MouseButtonEventArgs).GetProperty("ClickCount")!.GetSetMethod(true)!.Invoke(mouseDown, new object[] { 1 });
                mouseDown.Source = dragRow;
                windowType.GetMethod("Tracks_Pressed", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { grid, mouseDown });
                if (!mouseDown.Handled || grid.SelectedItems.Count != 2) throw new Exception($"Press state: handled={mouseDown.Handled}, selected={grid.SelectedItems.Count}, rowSelected={dragRow.IsSelected}");
                var mouseUp = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent };
                typeof(System.Windows.Input.MouseButtonEventArgs).GetProperty("ClickCount")!.GetSetMethod(true)!.Invoke(mouseUp, new object[] { 1 });
                mouseUp.Source = dragRow;
                windowType.GetMethod("Tracks_Released", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { grid, mouseUp });
                if (grid.SelectedItems.Count != 1 || !ReferenceEquals(grid.SelectedItem, dragRows[0])) throw new Exception("A normal click did not collapse the selection after release");
                Console.WriteLine("PASS Selected-row press preserves the group for dragging and an ordinary click selects one row");
                var previewType = windowType.Assembly.GetType("WBTunes.Desktop.TrackDragPreview")!;
                var preview = (IDisposable)Activator.CreateInstance(previewType, window, new[] { dragRows[0].Track, dragRows[1].Track })!;
                var previewPopup = (Popup)previewType.GetField("popup", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(preview)!;
                var previewBorder = (Border)previewPopup.Child; var previewPanel = (StackPanel)previewBorder.Child;
                if (!previewPopup.IsOpen || ((TextBlock)((Border)previewPanel.Children[0]).Child).Text != "2") throw new Exception("Track drag preview did not show the group count");
                preview.Dispose(); if (previewPopup.IsOpen) throw new Exception("Drag preview was not closed");
                Console.WriteLine("PASS Track drag preview shows the selection count and closes cleanly");
                var editorType = typeof(MainWindow).Assembly.GetType("WBTunes.Desktop.SmartPlaylistEditor")!;
                var smartQuery = new TrackQuery { RuleGroup = new SmartRuleGroup { Rules = { new SmartRule { Field = "DateAdded", Operator = "withinLast", Value = "1209600" } } } };
                var editor = (Window)Activator.CreateInstance(editorType, window, "Test rules", "Test", smartQuery, Array.Empty<Playlist>(), (Func<string, IReadOnlyList<string>>)(_ => Array.Empty<string>()))!;
                editor.ShowActivated = false; editor.Opacity = 0; editor.ShowInTaskbar = false; editor.Show(); editor.UpdateLayout();
                if (!Descendants(editor).OfType<TextBox>().Any(x => x.Text == "2") || !Descendants(editor).OfType<ComboBox>().Any(x => Equals(x.SelectedItem, "weeks")))
                    throw new Exception("Relative date was not shown in weeks");
                var limitBox = Descendants(editor).OfType<CheckBox>().First(x => Equals(x.Content, "Limit to"));
                limitBox.IsChecked = true; limitBox.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                if (smartQuery.SelectionLimit is not { Unit: "items", Value: 25 }) throw new Exception("Limit option did not apply");
                Console.WriteLine("PASS Smart playlist editor shows relative dates in plain units and edits random limits");
                var addGroup = Descendants(editor).OfType<Button>().First(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Add group");
                addGroup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); editor.UpdateLayout();
                if (smartQuery.RuleGroup?.Groups.Count != 1) throw new Exception("Nested smart rule group was not added");
                // The nested group draws its buttons before the outer group's, which sit at the bottom.
                var addRule = Descendants(editor).OfType<Button>().First(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Add rule");
                addRule.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (smartQuery.RuleGroup.Groups[0].Rules.Count != 1) throw new Exception("Nested smart rule was not added");
                editor.Close();
                Console.WriteLine("PASS Smart playlist editor adds nested groups and rules");
                var builtInQuery = new TrackQuery { RuleGroup = new SmartRuleGroup { Rules = { new SmartRule { Field = "MediaKind", Operator = "is", Value = "Music", SourceLibraryId = "LIB" }, new SmartRule { Field = "Location", Operator = "is", Value = "Computer" }, new SmartRule { Field = "Playlist", Operator = "is", Value = "GONE", SourceLibraryId = "LIB" } } } };
                var viewer = (Window)Activator.CreateInstance(editorType, window, "Rules", "Downloaded", builtInQuery, Array.Empty<Playlist>(), (Func<string, IReadOnlyList<string>>)(_ => Array.Empty<string>()), "Shown for reference")!;
                viewer.ShowActivated = false; viewer.Opacity = 0; viewer.ShowInTaskbar = false; viewer.Show(); viewer.UpdateLayout();
                var viewerTexts = Descendants(viewer).OfType<TextBlock>().Select(x => x.Text).ToArray();
                if (!viewerTexts.Contains("Shown for reference") || !viewerTexts.Contains("Missing playlist or folder")) throw new Exception("Rule view did not explain itself or flag the missing reference");
                if (!viewerTexts.Contains("on this computer") || !viewerTexts.Contains("music") || !viewerTexts.Contains("Media kind")) throw new Exception("Rule dropdowns did not show readable labels");
                var viewerButtons = Descendants(viewer).OfType<Button>().Where(x => x.IsVisible && x.Content is string).Select(x => (string)x.Content).ToArray();
                if (viewerButtons.Contains("Save") || Descendants(viewer).OfType<Button>().Any(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Add rule") || !viewerButtons.Contains("Close")) throw new Exception("Rule view offered a way to change rules");
                viewer.Close();
                Console.WriteLine("PASS Built-in and folder rules are visible, flag missing references and cannot be changed");
                var unitRules = new SmartRuleGroup { Rules =
                {
                    new SmartRule { Field = "DurationMs", Operator = "greaterThan", Value = "210000" }, new SmartRule { Field = "FileSizeBytes", Operator = "lessThan", Value = "10485760" },
                    new SmartRule { Field = "Rating", Operator = "atLeast", Value = "80" }, new SmartRule { Field = "Rating", Operator = "is", Value = "50" },
                    new SmartRule { Field = "Compilation", Operator = "is", Value = "1" }, new SmartRule { Field = "DurationMs", Operator = "is", Value = "1234567" }
                } };
                var unitEditor = (Window)Activator.CreateInstance(editorType, window, "Unit rules", "Units", new TrackQuery { RuleGroup = unitRules }, Array.Empty<Playlist>(), (Func<string, IReadOnlyList<string>>)(_ => Array.Empty<string>()))!;
                unitEditor.ShowActivated = false; unitEditor.Opacity = 0; unitEditor.ShowInTaskbar = false; unitEditor.Show(); unitEditor.UpdateLayout();
                var unitTexts = Descendants(unitEditor).OfType<TextBox>().Select(x => x.Text).ToArray();
                var unitLabels = Descendants(unitEditor).OfType<TextBlock>().Select(x => x.Text).ToArray();
                if (!unitTexts.Contains("3:30") || !unitTexts.Contains("20:34.567") || !unitTexts.Contains(10.ToString(System.Globalization.CultureInfo.CurrentCulture)) || !unitLabels.Contains("m:ss") || !unitLabels.Contains("MB"))
                    throw new Exception("Time and size rules were not shown in minutes and megabytes");
                if (!unitLabels.Contains("Time") || !unitLabels.Contains("is greater than") || !unitLabels.Contains("★★★★") || !unitLabels.Contains("50 of 100") || !unitLabels.Contains("yes"))
                    throw new Exception("Rating, compilation and operator rules were not shown in plain words");
                if (unitRules.Rules[5].Value != "1234567") throw new Exception("Showing a time rule changed its stored value");
                Descendants(unitEditor).OfType<TextBox>().First(x => x.Text == "3:30").Text = "1:02:03";
                Descendants(unitEditor).OfType<TextBox>().First(x => x.Text == 10.ToString(System.Globalization.CultureInfo.CurrentCulture)).Text = 2.5.ToString(System.Globalization.CultureInfo.CurrentCulture);
                if (unitRules.Rules[0].Value != "3723000" || unitRules.Rules[1].Value != "2621440") throw new Exception("Edited time and size rules were not stored in milliseconds and bytes");
                Descendants(unitEditor).OfType<TextBox>().First(x => x.Text == "1:02:03").Text = "3:75";
                if (unitRules.Rules[0].Value != "") throw new Exception("An invalid time was accepted");
                var compilationOperators = Descendants(unitEditor).OfType<ComboBox>().First(x => Equals(x.SelectedValue, "1")).Parent is Panel compilationRow ? compilationRow.Children.OfType<ComboBox>().ElementAt(1).Items.Count : 0;
                if (compilationOperators != 2) throw new Exception("Compilation offered operators other than is and is not");
                unitEditor.Close();
                Console.WriteLine("PASS Smart playlist editor shows time, size, rating and compilation rules in plain units");
                var sectionRules = new SmartRuleGroup { Rules = { new SmartRule { Field = "Section", Operator = "isNot", Value = WBTunes.Core.MediaCategories.VoiceMemo } } };
                var sectionEditor = (Window)Activator.CreateInstance(editorType, window, "Section rules", "Sections", new TrackQuery { RuleGroup = sectionRules }, Array.Empty<Playlist>(), (Func<string, IReadOnlyList<string>>)(_ => Array.Empty<string>()))!;
                sectionEditor.ShowActivated = false; sectionEditor.Opacity = 0; sectionEditor.ShowInTaskbar = false; sectionEditor.Show(); sectionEditor.UpdateLayout();
                var sectionPicker = Descendants(sectionEditor).OfType<ComboBox>().First(x => Equals(x.SelectedValue, WBTunes.Core.MediaCategories.VoiceMemo));
                var sectionRow = (Panel)sectionPicker.Parent;
                if (sectionPicker.Items.Count != 3 || sectionRow.Children.OfType<ComboBox>().ElementAt(1).Items.Count != 2 || !Equals(sectionRow.Children.OfType<ComboBox>().First().SelectedValue, "Section"))
                    throw new Exception("The Section rule did not offer Music, Audiobook and Voice Memo with is and is not");
                sectionPicker.SelectedValue = WBTunes.Core.MediaCategories.Audiobook;
                if (sectionRules.Rules[0].Value != WBTunes.Core.MediaCategories.Audiobook) throw new Exception("Choosing a section did not update the rule");
                sectionEditor.Close();
                Console.WriteLine("PASS Smart playlist editor offers rules by library section");
                var savedLimitPlaylist = liveStore.CreateSmartPlaylist("Limit before", new TrackQuery { SelectionLimit = new SmartLimit { Unit = "hours", Value = 10 } });
                await (Task)windowType.GetMethod("ReloadPlaylistsAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                var selectedBeforeEdit = tree.Items.OfType<TreeViewItem>().FirstOrDefault(x => x.IsSelected)?.Tag as Playlist;
                Node(savedLimitPlaylist).IsSelected = true; await Task.Delay(300);
                async Task SaveEditedRules()
                {
                    for (var retry = 0; retry < 100; retry++)
                    {
                        if (Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.Title == "Edit smart playlist") is { } rulesEditor)
                        {
                            rulesEditor.UpdateLayout();
                            Descendants(rulesEditor).OfType<TextBox>().First(x => x.Text == "Limit before").Text = "Limit after";
                            Descendants(rulesEditor).OfType<ComboBox>().First(x => Equals(x.SelectedValue, "random")).SelectedValue = "highestRated";
                            Descendants(rulesEditor).OfType<Button>().First(x => Equals(x.Content, "Save")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            return;
                        }
                        await Task.Delay(50);
                    }
                    throw new Exception("The smart playlist editor did not open");
                }
                var savingRules = SaveEditedRules();
                windowType.GetMethod("EditSmart_Click", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { window, new RoutedEventArgs() });
                await savingRules;
                Playlist? savedRules = null;
                for (var retry = 0; retry < 50 && savedRules?.Name != "Limit after"; retry++) { await Task.Delay(50); savedRules = liveStore.GetPlaylists().Single(p => p.Id == savedLimitPlaylist); }
                if (savedRules?.Name != "Limit after" || !savedRules.SmartRulesJson.Contains("\"highestRated\"")) throw new Exception("Saving edited smart rules did not store the name and limit selection");
                if (selectedBeforeEdit != null) Node(selectedBeforeEdit.Id).IsSelected = true; else ((Button)window.FindName("LibraryRootButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(300);
                Console.WriteLine("PASS Saving a smart playlist from the editor stores its name and limit selection");
                var refreshButton = (Button)window.FindName("RefreshSelectionButton");
                for (var i = 0; i < 12; i++) liveStore.AddTrack(new WBTunes.Core.Track { Title = $"Refresh {i}", Location = System.IO.Path.Combine(App.DataDirectory, $"refresh-{i}.mp3") });
                var randomPlaylist = liveStore.CreateSmartPlaylist("Random picks", new TrackQuery { SelectionLimit = new SmartLimit { Unit = "items", Value = 3 } });
                await (Task)windowType.GetMethod("ReloadPlaylistsAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                long[] ShownPicks() => liveStore.QueryTracks(new TrackQuery { PlaylistId = randomPlaylist }).Select(t => t.Id).OrderBy(x => x).ToArray();
                var selectedBeforeRandom = tree.Items.OfType<TreeViewItem>().FirstOrDefault(x => x.IsSelected)?.Tag as Playlist;
                Node(playlistA).IsSelected = true; await Task.Delay(400);
                if (refreshButton.Visibility == Visibility.Visible) throw new Exception("Refresh Selection showed on a regular playlist");
                var firstPicks = ShownPicks();
                Node(randomPlaylist).IsSelected = true; await Task.Delay(400);
                if (refreshButton.Visibility != Visibility.Visible) throw new Exception("Refresh Selection is missing on a random-limit playlist");
                Node(playlistA).IsSelected = true; await Task.Delay(300); Node(randomPlaylist).IsSelected = true; await Task.Delay(300);
                if (!ShownPicks().SequenceEqual(firstPicks)) throw new Exception("Reopening the playlist changed its random selection");
                var refreshedPicks = false;
                for (var attempt = 0; attempt < 20 && !refreshedPicks; attempt++)
                {
                    refreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(150);
                    refreshedPicks = !ShownPicks().SequenceEqual(firstPicks);
                }
                if (!refreshedPicks) throw new Exception("Refresh Selection did not pick new songs");
                if (selectedBeforeRandom != null) Node(selectedBeforeRandom.Id).IsSelected = true; else ((Button)window.FindName("LibraryRootButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(300);
                Console.WriteLine("PASS Reopening keeps a random selection and Refresh Selection picks new songs");
                var occurrencesItem = (MenuItem)windowType.GetField("RemoveOccurrencesMenuItem", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                ((Button)window.FindName("LibraryRootButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(400);
                if (occurrencesItem.Visibility == Visibility.Visible) throw new Exception("The playlist remove item showed in the library");
                Node(randomPlaylist).IsSelected = true; await Task.Delay(400);
                if (occurrencesItem.Visibility == Visibility.Visible) throw new Exception("The playlist remove item showed on a smart playlist");
                Node(playlistA).IsSelected = true; await Task.Delay(400);
                if (occurrencesItem.Visibility != Visibility.Visible) throw new Exception("The playlist remove item is missing on a playlist");
                var moveUpItem = (MenuItem)windowType.GetField("MoveOccurrenceUpMenuItem", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!; var moveDownItem = (MenuItem)windowType.GetField("MoveOccurrenceDownMenuItem", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                if (moveUpItem.Visibility != Visibility.Visible || moveDownItem.Visibility != Visibility.Visible) throw new Exception("The playlist move items are missing on a playlist");
                Node(randomPlaylist).IsSelected = true; await Task.Delay(400);
                if (moveUpItem.Visibility == Visibility.Visible || moveDownItem.Visibility == Visibility.Visible) throw new Exception("The playlist move items showed on a smart playlist");
                if (grid.Columns.First(x => x.SortMemberPath == "PlaylistOrder").Visibility != Visibility.Visible || (string)sortField.GetValue(window)! != "PlaylistOrder" || !grid.Items.OfType<MainWindow.TrackRow>().Select(r => r.PlaylistOrderText).SequenceEqual(new[] { "1", "2", "3" })) throw new Exception("A smart playlist did not show its generated order");
                ((Button)window.FindName("LibraryRootButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(400);
                if (moveUpItem.Visibility == Visibility.Visible) throw new Exception("The playlist move items showed in the library");
                Node(playlistA).IsSelected = true; await Task.Delay(400);
                Console.WriteLine("PASS Playlist-only menu items hide elsewhere, and smart playlists show their generated order");
                var inlineFile = System.IO.Path.Combine(App.DataDirectory, "inline-edit.wav");
                var inlineSamples = new byte[8000]; using (var wav = new System.IO.BinaryWriter(System.IO.File.Create(inlineFile)))
                { wav.Write("RIFF"u8); wav.Write(36 + inlineSamples.Length); wav.Write("WAVEfmt "u8); wav.Write(16); wav.Write((short)1); wav.Write((short)1); wav.Write(8000); wav.Write(8000); wav.Write((short)1); wav.Write((short)8); wav.Write("data"u8); wav.Write(inlineSamples.Length); wav.Write(inlineSamples); }
                var inlineId = liveStore.AddTrack(new WBTunes.Core.Track { Title = "Inline before", Artist = "Inline artist", Location = inlineFile });
                var missingId = liveStore.AddTrack(new WBTunes.Core.Track { Title = "Inline missing", Artist = "Inline artist", Location = System.IO.Path.Combine(App.DataDirectory, "inline-missing.wav") });
                var inlineList = liveStore.CreatePlaylist("Inline list"); liveStore.AddToPlaylist(inlineList, new[] { inlineId, missingId });
                await (Task)windowType.GetMethod("ReloadPlaylistsAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                Node(inlineList).IsSelected = true; await Task.Delay(500);
                async Task InlineEdit(string title, string columnField, string value)
                {
                    var row = grid.Items.OfType<MainWindow.TrackRow>().First(x => x.Title == title); grid.SelectedItems.Clear(); grid.SelectedItem = row; grid.UpdateLayout();
                    windowType.GetMethod("BeginInlineEdit", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { row, grid.Columns.First(c => c.SortMemberPath == columnField) });
                    grid.UpdateLayout();
                    var editor = Descendants(grid).OfType<TextBox>().FirstOrDefault() ?? throw new Exception("Inline edit did not open a text box");
                    if (editor.Text != title && columnField == "Title") throw new Exception("Inline edit did not start from the current value");
                    editor.Text = value; grid.CommitEdit(DataGridEditingUnit.Cell, true); await Task.Delay(800);
                }
                await InlineEdit("Inline before", "Title", "Inline after");
                if (liveStore.GetTrack(inlineId)!.Title != "Inline after" || (await WBTunes.Audio.AudioMetadata.ReadAsync(inlineFile)).Title != "Inline after") throw new Exception("Inline title edit did not reach the library and file");
                grid.Columns.First(c => c.SortMemberPath == "Composer").Visibility = Visibility.Visible;
                await InlineEdit("Inline after", "Composer", "Inline composer");
                if (liveStore.GetTrack(inlineId)!.Composer != "Inline composer") throw new Exception("Inline composer edit did not save");
                await InlineEdit("Inline missing", "Title", "Should not save");
                if (liveStore.GetTrack(missingId)!.Title != "Inline missing" || !grid.Items.OfType<MainWindow.TrackRow>().Any(x => x.Title == "Inline missing")) throw new Exception("A failed inline edit was not undone");
                var inlineRow = grid.Items.OfType<MainWindow.TrackRow>().First(x => x.Title == "Inline after"); grid.SelectedItem = inlineRow; grid.CurrentCell = new DataGridCellInfo(inlineRow, grid.Columns.First(c => c.SortMemberPath == "Album"));
                if (grid.BeginEdit()) throw new Exception("A read-only column allowed inline editing");
                grid.CurrentCell = new DataGridCellInfo(inlineRow, grid.Columns.First(c => c.SortMemberPath == "Title"));
                if (grid.BeginEdit() && Descendants(grid).OfType<TextBox>().Any()) throw new Exception("Inline editing started without a slow click or F2");
                Console.WriteLine("PASS Inline edits save titles and composers to the file and library, and undo on failure");
                KeyEventArgs PressKey(Key key) => new(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                var keyDown = windowType.GetMethod("Tracks_KeyDown", BindingFlags.NonPublic | BindingFlags.Instance)!;
                // The list reloads after an edit ends. Wait for that, or the rows picked here could be replaced midway through this check.
                var inlineSettle = windowType.GetField("inlineEditsPending", BindingFlags.NonPublic | BindingFlags.Instance)!;
                for (var retry = 0; retry < 100 && (bool)inlineSettle.GetValue(window)!; retry++) await Task.Delay(50);
                await (Task)windowType.GetMethod("RefreshAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                var firstRow = grid.Items.OfType<MainWindow.TrackRow>().First(x => x.Title == "Inline after"); var nextRow = (MainWindow.TrackRow)grid.Items[grid.Items.IndexOf(firstRow) + 1];
                grid.SelectedItem = firstRow; grid.CurrentCell = new DataGridCellInfo(firstRow, grid.Columns.First(c => c.SortMemberPath == "Album")); grid.UpdateLayout();
                var f2 = PressKey(Key.F2); keyDown.Invoke(window, new object[] { grid, f2 }); grid.UpdateLayout();
                var f2Editor = Descendants(grid).OfType<TextBox>().FirstOrDefault();
                if (!f2.Handled || f2Editor?.Text != "Inline after") throw new Exception("F2 did not edit the title of the selected song");
                f2Editor.Text = "Inline entered";
                keyDown.Invoke(window, new object[] { grid, PressKey(Key.Enter) }); await Task.Delay(900); grid.UpdateLayout();
                var enterEditor = Descendants(grid).OfType<TextBox>().FirstOrDefault();
                if (liveStore.GetTrack(inlineId)!.Title != "Inline entered") throw new Exception("Enter did not save the inline edit");
                if (enterEditor?.Text != nextRow.Title || (enterEditor.DataContext as MainWindow.TrackRow)?.Track.Id != nextRow.Track.Id) throw new Exception("Enter did not open the same field on the next song");
                grid.CancelEdit(DataGridEditingUnit.Row); await Task.Delay(200);
                if (Descendants(grid).OfType<TextBox>().Any()) throw new Exception("Cancelling the next song's edit left it open");
                Console.WriteLine("PASS F2 edits the selected song, and Enter saves and edits the same field on the next song");
                var longIds = new List<long>();
                for (var i = 0; i < 150; i++) longIds.Add(liveStore.AddTrack(new WBTunes.Core.Track { Title = $"Long {i:D3}", Location = System.IO.Path.Combine(App.DataDirectory, $"long-{i}.mp3") }));
                var farFile = System.IO.Path.Combine(App.DataDirectory, "inline-far.wav"); System.IO.File.Copy(inlineFile, farFile);
                var farId = liveStore.AddTrack(new WBTunes.Core.Track { Title = "Far before", Location = farFile }); longIds.Add(farId);
                var afterFarId = liveStore.AddTrack(new WBTunes.Core.Track { Title = "After far", Location = System.IO.Path.Combine(App.DataDirectory, "after-far.mp3") }); longIds.Add(afterFarId);
                var longList = liveStore.CreatePlaylist("Long inline"); liveStore.AddToPlaylist(longList, longIds);
                await (Task)windowType.GetMethod("ReloadPlaylistsAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                Node(longList).IsSelected = true; await Task.Delay(600);
                var farRow = grid.Items.OfType<MainWindow.TrackRow>().First(x => x.Track.Id == farId); grid.SelectedItem = farRow; grid.ScrollIntoView(farRow); await Task.Delay(300); grid.UpdateLayout();
                grid.CurrentCell = new DataGridCellInfo(farRow, grid.Columns.First(c => c.SortMemberPath == "Title"));
                keyDown.Invoke(window, new object[] { grid, PressKey(Key.F2) }); await Task.Delay(200); grid.UpdateLayout();
                var farEditor = Descendants(grid).OfType<TextBox>().FirstOrDefault() ?? throw new Exception("F2 did not edit a song far down a long list");
                farEditor.Text = "Far after";
                keyDown.Invoke(window, new object[] { grid, PressKey(Key.Enter) });
                TextBox? afterFarEditor = null;
                for (var retry = 0; retry < 5 && afterFarEditor == null; retry++) { await Task.Delay(100); afterFarEditor = Descendants(grid).OfType<TextBox>().FirstOrDefault(x => (x.DataContext as MainWindow.TrackRow)?.Track.Id == afterFarId); }
                if (liveStore.GetTrack(farId)!.Title != "Far after") throw new Exception("Enter did not save an edit far down a long list");
                if (afterFarEditor == null) throw new Exception("Enter did not open the next song far down a long list");
                grid.CancelEdit(DataGridEditingUnit.Row); await Task.Delay(200);
                await Task.Delay(800);
                if (liveStore.GetTrack(farId)!.Title != "Far after") throw new Exception("The edit was not saved after moving on");
                Console.WriteLine("PASS Enter moves to the next song right away, far down a long list");
                var refreshing = (Task)windowType.GetMethod("RefreshAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                var racingRow = grid.Items.OfType<MainWindow.TrackRow>().First(x => x.Track.Id == afterFarId);
                windowType.GetMethod("BeginInlineEdit", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { racingRow, grid.Columns.First(c => c.SortMemberPath == "Title") });
                await refreshing; await Task.Delay(100); grid.UpdateLayout();
                if (!Descendants(grid).OfType<TextBox>().Any() || !ReferenceEquals(grid.SelectedItem, racingRow)) throw new Exception("A refresh already running closed the inline edit");
                grid.CancelEdit(DataGridEditingUnit.Row); await Task.Delay(500);
                Console.WriteLine("PASS A refresh already running doesn't interrupt an inline edit");
                Node(inlineList).IsSelected = true; await Task.Delay(500);
                var songInfoRow = grid.Items.OfType<MainWindow.TrackRow>().First(x => x.Track.Id == inlineId); grid.SelectedItem = songInfoRow; grid.UpdateLayout();
                var songInfoEdit = windowType.GetMethod("Edit_Click", BindingFlags.NonPublic | BindingFlags.Instance)!;
                async Task<Window> OpenSongInfo(string title)
                {
                    for (var retry = 0; retry < 60; retry++)
                    {
                        if (Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.Title == "Song Info" && x.IsVisible && Descendants(x).OfType<TextBlock>().Any(text => text.Text == title)) is { } info) { info.UpdateLayout(); return info; }
                        await Task.Delay(50);
                    }
                    throw new Exception($"Song Info did not open on {title}");
                }
                Button StepButton(Window info, string tip) => Descendants(info).OfType<Button>().First(x => Equals(x.ToolTip, tip));
                var firstTitle = liveStore.GetTrack(inlineId)!.Title; var neighborTitle = liveStore.GetTrack(missingId)!.Title;
                async Task StepThroughSongInfo()
                {
                    var firstInfo = await OpenSongInfo(firstTitle);
                    if (StepButton(firstInfo, "Previous song").IsEnabled || !StepButton(firstInfo, "Next song").IsEnabled) throw new Exception("Song Info previous and next did not match the list position");
                    var infoLeft = firstInfo.Left; Descendants(firstInfo).OfType<TextBox>().First(x => x.Text == firstTitle).Text = "Stepped title";
                    Descendants(firstInfo).OfType<TabControl>().First().SelectedIndex = 4;
                    StepButton(firstInfo, "Next song").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var secondInfo = await OpenSongInfo(neighborTitle);
                    if (!ReferenceEquals(firstInfo, secondInfo) || !firstInfo.IsVisible) throw new Exception("Song Info closed and reopened instead of staying open");
                    if (Descendants(secondInfo).OfType<TabControl>().First().SelectedIndex != 4) throw new Exception("Song Info did not stay on the same tab");
                    if (liveStore.GetTrack(inlineId)!.Title != "Stepped title") throw new Exception("Next did not save the song being edited");
                    if (StepButton(secondInfo, "Next song").IsEnabled || !StepButton(secondInfo, "Previous song").IsEnabled || Math.Abs(secondInfo.Left - infoLeft) > 2) throw new Exception("The next song's Song Info opened in the wrong state or place");
                    StepButton(secondInfo, "Previous song").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var backInfo = await OpenSongInfo("Stepped title");
                    backInfo.Close();
                }
                var songInfoSteps = StepThroughSongInfo();
                songInfoEdit.Invoke(window, new object[] { window, new RoutedEventArgs() });
                await songInfoSteps; await Task.Delay(500);
                if ((grid.SelectedItem as MainWindow.TrackRow)?.Track.Id != inlineId) throw new Exception("The list selection did not follow Song Info");
                if (Application.Current.Windows.OfType<Window>().Any(x => x.Title == "Song Info" && x.IsVisible)) throw new Exception("Song Info stayed open after Cancel");
                Console.WriteLine("PASS Song Info stays open while previous and next save and swap the song");
                foreach (var (album, title) in new[] { ("Star Wars Episode I", "Menace"), ("Star Wars Episode II", "Clones"), ("Stardust", "Dust"), ("A Star Wars Episode Tribute", "Tribute") })
                    liveStore.AddTrack(new WBTunes.Core.Track { Title = title, Album = album, Location = System.IO.Path.Combine(App.DataDirectory, title + "-pulldown.mp3") });
                async Task CheckSongInfoPulldown()
                {
                    var info = await OpenSongInfo("Stepped title"); await Task.Delay(100); info.UpdateLayout();
                    var album = Descendants(info).OfType<ComboBox>().First(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Album");
                    string[] Listed() => album.Items.Cast<string>().ToArray();
                    // The hidden check window never shows the popup, so WPF has no popup closing to report.
                    void CloseList() { album.IsDropDownOpen = false; typeof(ComboBox).GetMethod("OnDropDownClosed", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(album, new object[] { EventArgs.Empty }); album.UpdateLayout(); }
                    var original = album.Text;
                    if (Listed().Length != 0) throw new Exception("The album pulldown listed values before anything was typed");
                    album.Text = "s"; album.IsDropDownOpen = true; album.UpdateLayout();
                    if (Listed().Length != 0) throw new Exception("The album pulldown listed values after one letter: " + string.Join(", ", Listed()));
                    CloseList();
                    album.Text = "st"; album.IsDropDownOpen = true; album.UpdateLayout();
                    if (!Listed().Contains("Stardust") || !Listed().Contains("Star Wars Episode I") || Listed().Any(x => !x.StartsWith("st", StringComparison.CurrentCultureIgnoreCase))) throw new Exception("The album pulldown did not list the values starting with two typed letters: " + string.Join(", ", Listed()));
                    CloseList();
                    album.Text = "star wars epi"; album.IsDropDownOpen = true; album.UpdateLayout();
                    if (!Listed().OrderBy(x => x).SequenceEqual(new[] { "Star Wars Episode I", "Star Wars Episode II" }) || album.Text != "star wars epi") throw new Exception("The album pulldown did not list only values starting with the typed text: " + string.Join(", ", Listed()));
                    CloseList();
                    if (Listed().Length != 0 || album.Text != "star wars epi") throw new Exception($"Closing the album pulldown did not empty it and keep the text: open={album.IsDropDownOpen} listed={Listed().Length} text={album.Text}");
                    var editor = (TextBox)album.Template.FindName("PART_EditableTextBox", album);
                    album.RaiseEvent(new System.Windows.Input.TextCompositionEventArgs(Keyboard.PrimaryDevice, new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, album, "i")) { RoutedEvent = UIElement.PreviewTextInputEvent });
                    album.Text = "Star Wars Episode II"; editor.Select(13, 7); await Task.Delay(100); album.IsDropDownOpen = true; album.UpdateLayout();
                    if (Listed().Length != 2 || album.Text != "Star Wars Episode II") throw new Exception("The album pulldown counted automatically completed text as typed");
                    CloseList();
                    album.Text = "Star Wars Episode II"; editor.SelectAll(); album.IsDropDownOpen = true; album.UpdateLayout();
                    if (Listed().Length != 1) throw new Exception("A fully selected value was not treated as the typed text");
                    CloseList();
                    album.Text = ""; album.IsDropDownOpen = true; album.UpdateLayout();
                    if (Listed().Length != 0) throw new Exception("An empty field listed values");
                    CloseList(); album.Text = original; info.Close();
                }
                var pulldownChecks = CheckSongInfoPulldown().ContinueWith(check => { foreach (var open in Application.Current.Windows.OfType<Window>().Where(x => x.Title == "Song Info").ToArray()) open.Close(); return check; }, TaskScheduler.FromCurrentSynchronizationContext()).Unwrap();
                songInfoEdit.Invoke(window, new object[] { window, new RoutedEventArgs() });
                await pulldownChecks; await Task.Delay(300);
                Console.WriteLine("PASS Song Info pulldowns list nothing until two letters are typed, then only values starting with them");
                var writeSettings = windowType.GetMethod("TryWriteSettingsFile", BindingFlags.NonPublic | BindingFlags.Static)!;
                var busySettings = System.IO.Path.Combine(App.DataDirectory, "busy-settings.json"); System.IO.File.WriteAllText(busySettings, "old");
                var briefHold = new System.IO.FileStream(busySettings, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.None);
                var releasing = Task.Run(async () => { await Task.Delay(60); briefHold.Dispose(); });
                var savedAfterRetry = (bool)writeSettings.Invoke(null, new object[] { busySettings, "new" })!; await releasing;
                if (!savedAfterRetry || System.IO.File.ReadAllText(busySettings) != "new") throw new Exception("Settings were not saved after a file was busy briefly");
                bool savedWhileHeld; using (new System.IO.FileStream(busySettings, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.None)) savedWhileHeld = (bool)writeSettings.Invoke(null, new object[] { busySettings, "blocked" })!;
                if (savedWhileHeld || System.IO.File.ReadAllText(busySettings) != "new") throw new Exception("A settings file that stayed busy was not reported or was damaged");
                if (!(bool)writeSettings.Invoke(null, new object[] { busySettings, "later" })! || System.IO.File.ReadAllText(busySettings) != "later") throw new Exception("Settings did not save once the file was free");
                Console.WriteLine("PASS Settings retry when the file is busy and never raise an error");
                var finishSettings = windowType.GetMethod("FinishSettingsSave", BindingFlags.NonPublic | BindingFlags.Static)!;
                bool Finish(Queue<bool> saves, Queue<bool> answers, out int asked)
                {
                    var count = 0;
                    var saved = (bool)finishSettings.Invoke(null, new object[] { new Func<bool>(() => saves.Dequeue()), new Func<bool>(() => { count++; return answers.Dequeue(); }) })!;
                    asked = count; return saved;
                }
                if (!Finish(new(new[] { true }), new(), out var askedNone) || askedNone != 0) throw new Exception("A successful final settings save asked the user anything");
                if (!Finish(new(new[] { false, false, true }), new(new[] { true, true }), out var askedTwice) || askedTwice != 2) throw new Exception("Retrying the final settings save did not try again until it worked");
                if (Finish(new(new[] { false }), new(new[] { false }), out var askedOnce) || askedOnce != 1) throw new Exception("Choosing to close without saving settings did not stop retrying");
                var saveSettings = windowType.GetMethod("SaveSettings", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var noticeBox = (Border)window.FindName("NoticeBox"); var noticeText = (TextBlock)window.FindName("Notice");
                var settingsFile = System.IO.Path.Combine(App.DataDirectory, "settings.json");
                bool savedLocked; using (new System.IO.FileStream(settingsFile, System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.Read, System.IO.FileShare.None)) savedLocked = (bool)saveSettings.Invoke(window, null)!;
                windowType.GetMethod("ShowStatus", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { "Ready" });
                if (savedLocked || noticeBox.Visibility != Visibility.Visible || !noticeText.Text.Contains("settings couldn't be saved")) throw new Exception("A failed settings save was not shown as a lasting warning");
                if (!(bool)saveSettings.Invoke(window, null)! || noticeBox.Visibility == Visibility.Visible) throw new Exception("The settings warning stayed after the settings saved");
                Console.WriteLine("PASS A failed settings save stays visible until it saves, and closing offers to retry or close without saving");
                var dragList = liveStore.CreatePlaylist("UI Drag order");
                var dragIds = liveStore.QueryTracks(new TrackQuery { Limit = 4 }).Select(t => t.Id).ToArray();
                if (dragIds.Length != 4) throw new Exception("The drag reorder check needs four tracks");
                liveStore.AddToPlaylist(dragList, dragIds);
                await (Task)reload.Invoke(window, null)!;
                Node(dragList).IsSelected = true; await Task.Delay(400);
                var dragTerms = (List<SortTerm>)termsField.GetValue(window)!; dragTerms.Clear(); dragTerms.Add(new SortTerm("PlaylistOrder")); sortField.SetValue(window, "PlaylistOrder"); directionField.SetValue(window, false);
                await (Task)windowType.GetMethod("RefreshAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                grid.SelectedItems.Clear(); grid.SelectedItems.Add(grid.Items[0]); grid.SelectedItems.Add(grid.Items[1]); grid.UpdateLayout();
                var dropRow = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(3);
                var occurrenceType = windowType.GetNestedType("PlaylistDrag", BindingFlags.NonPublic)!;
                var reorderData = new DataObject(); reorderData.SetData("WBTunesPlaylistOccurrences", Activator.CreateInstance(occurrenceType, dragList, new long[] { 0, 1 })!);
                var reorderDrop = (DragEventArgs)dragConstructor.Invoke(new object[] { reorderData, DragDropKeyStates.LeftMouseButton, DragDropEffects.Move, dropRow, new Point(0, dropRow.ActualHeight - 1) });
                reorderDrop.RoutedEvent = DragDrop.DropEvent; reorderDrop.Source = dropRow;
                windowType.GetMethod("Tracks_Drop", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { grid, reorderDrop }); await Task.Delay(600);
                var reordered = grid.Items.Cast<MainWindow.TrackRow>().Select(r => r.Track.Id).ToArray();
                var stillSelected = grid.SelectedItems.Cast<MainWindow.TrackRow>().Select(r => (r.Track.Id, r.Track.PlaylistPosition)).OrderBy(x => x.PlaylistPosition).ToArray();
                if (!reordered.SequenceEqual(new[] { dragIds[2], dragIds[3], dragIds[0], dragIds[1] })) throw new Exception("Dragging two playlist tracks did not move them");
                if (!stillSelected.SequenceEqual(new (long, long?)[] { (dragIds[0], 2), (dragIds[1], 3) })) throw new Exception($"Dragged tracks were not still selected after the move: {string.Join(", ", stillSelected)}");
                Console.WriteLine("PASS Tracks dragged to a new place in a playlist stay selected");
                {
                    // Album blocks: a list sorted by album shows each album under a heading with its cover beside its songs.
                    ((Button)window.FindName("LibraryRootButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(400);
                    var blockTracks = new[] { 3, 1, 2 }.Select(n => liveStore.AddTrack(new WBTunes.Core.Track { Title = $"Blockette {n}", Artist = "Blockette Artist", Album = "Blockette Album", TrackNumber = n, Year = 2001, DurationMs = 60000, Location = System.IO.Path.Combine(App.DataDirectory, $"blockette-{n}.mp3") })).ToArray();
                    var single = liveStore.AddTrack(new WBTunes.Core.Track { Title = "Blockette single", Artist = "Blockette Artist", Album = "Blockette Single", TrackNumber = 1, Location = System.IO.Path.Combine(App.DataDirectory, "blockette-single.mp3") });
                    var savedTerms = ((List<SortTerm>)termsField.GetValue(window)!).ToList(); var savedSort = (string)sortField.GetValue(window)!; var savedDesc = (bool)directionField.GetValue(window)!;
                    var blockTerms = (List<SortTerm>)termsField.GetValue(window)!; blockTerms.Clear(); blockTerms.Add(new SortTerm("Album")); sortField.SetValue(window, "Album"); directionField.SetValue(window, false);
                    var searchField = (ComboBox)window.FindName("SearchField"); var savedSearchField = searchField.SelectedIndex; searchField.SelectedIndex = 0;
                    var searchBox = (TextBox)window.FindName("SearchBox"); searchBox.Text = "Blockette";
                    var refresh = windowType.GetMethod("RefreshAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    await (Task)refresh.Invoke(window, null)!; await Task.Delay(500); grid.UpdateLayout();
                    var gutter = (DataGridColumn)window.FindName("ArtworkGutterColumn");
                    System.Collections.ObjectModel.ReadOnlyObservableCollection<object>? Groups() => System.Windows.Data.CollectionViewSource.GetDefaultView(grid.ItemsSource).Groups;
                    AlbumBlock[] Blocks() => Groups()?.OfType<System.Windows.Data.CollectionViewGroup>().Select(g => g.Name).OfType<AlbumBlock>().ToArray() ?? Array.Empty<AlbumBlock>();
                    var blocks = Blocks();
                    if (blocks.Length != 2 || blocks[0].Title != "Blockette Album" || blocks[1].Title != "Blockette Single" || gutter.Visibility != Visibility.Visible || gutter.DisplayIndex != 0)
                        throw new Exception($"Sorting by album did not show album blocks with the artwork column first ({blocks.Length} blocks, column {gutter.Visibility} at {gutter.DisplayIndex})");
                    var albumRows = Groups()!.OfType<System.Windows.Data.CollectionViewGroup>().First().Items.Cast<MainWindow.TrackRow>().Select(r => r.Track.Id).ToArray();
                    if (!albumRows.SequenceEqual(new[] { blockTracks[1], blockTracks[2], blockTracks[0] })) throw new Exception("An album block did not list its songs in track order");
                    if (blocks[0].Meta != "Blockette Artist · 2001 · 3 songs · 3 min" || blocks[1].Meta != "Blockette Artist · 1 song") throw new Exception($"Album headings were wrong: '{blocks[0].Meta}', '{blocks[1].Meta}'");
                    if (blocks[0].CoverSize < 100 || blocks[1].CoverSize > 60 || blocks[0].CanShuffle == false || blocks[1].CanShuffle) throw new Exception($"Covers did not fit their albums ({blocks[0].CoverSize}, {blocks[1].CoverSize})");
                    Console.WriteLine("PASS Sorting by album shows each album under a heading with its totals, in track order, with covers sized to the album");
                    var albumItem = Descendants(grid).OfType<GroupItem>().First(g => (g.DataContext as System.Windows.Data.CollectionViewGroup)?.Name == blocks[0]);
                    albumItem.ApplyTemplate(); albumItem.UpdateLayout();
                    var coverHost = albumItem.Template.FindName("CoverHost", albumItem) as FrameworkElement ?? throw new Exception("An album block did not use the cover layout");
                    var titleHeader = Descendants(grid).OfType<DataGridColumnHeader>().First(h => h.Column?.SortMemberPath == "Title");
                    var titleLeft = titleHeader.TranslatePoint(new Point(0, 0), grid).X; var coverRight = coverHost.TranslatePoint(new Point(coverHost.ActualWidth, 0), grid).X;
                    if (titleLeft - coverRight < 6 || titleLeft - coverRight > 20) throw new Exception($"The cover did not sit beside the first column (cover ends at {coverRight:0}, Title starts at {titleLeft:0})");
                    Console.WriteLine("PASS Album covers sit in the artwork column beside the songs, and the headings stay aligned with the columns");
                    coverHost.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                    if (grid.SelectedItems.Count != 3 || grid.SelectedItems.Cast<MainWindow.TrackRow>().Any(r => r.Block != blocks[0])) throw new Exception("Clicking a cover did not select the album's songs");
                    Console.WriteLine("PASS Clicking an album's cover selects its songs");
                    var playButton = Descendants(albumItem).OfType<Button>().First(b => Equals(b.ToolTip, "Play album"));
                    playButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(600);
                    var queued = ((IReadOnlyList<QueueEntry>)windowType.GetField("queue", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!).Select(e => e.TrackId).ToArray();
                    if (!queued.SequenceEqual(new[] { blockTracks[1], blockTracks[2], blockTracks[0] })) throw new Exception($"Play on an album's cover queued {string.Join(",", queued)}");
                    windowType.GetMethod("Stop_Click", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { window, new RoutedEventArgs() });
                    Console.WriteLine("PASS Play on an album's cover plays the album in track order");
                    var playingField = windowType.GetField("current", BindingFlags.NonPublic | BindingFlags.Instance)!; var markers = windowType.GetMethod("UpdatePlayingMarkers", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    var savedCurrent = playingField.GetValue(window);
                    playingField.SetValue(window, liveStore.GetTrack(blockTracks[2])); markers.Invoke(window, new object[] { true });
                    // Starting playback can refresh the list and replace its album headings.
                    blocks = Blocks();
                    var rowsNow = grid.Items.Cast<MainWindow.TrackRow>().ToArray();
                    if (rowsNow.Count(r => r.IsPlaying) != 1 || !rowsNow.Single(r => r.IsPlaying).Track.Id.Equals(blockTracks[2]) || !blocks[0].IsPlaying || blocks[1].IsPlaying) throw new Exception("The playing song or its album was not marked");
                    playingField.SetValue(window, savedCurrent); markers.Invoke(window, new object[] { true });
                    Console.WriteLine("PASS The playing song is marked, and so is its album's heading");
                    var columnMenu = new ContextMenu(); windowType.GetMethod("PopulateColumnMenu", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object?[] { columnMenu, true });
                    if (columnMenu.Items.OfType<MenuItem>().Any(item => item.Tag == gutter)) throw new Exception("The artwork column was offered in the column chooser");
                    windowType.GetMethod("SaveSettings", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                    var savedSettings = (MainWindow.Settings)windowType.GetField("settings", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                    if (savedSettings.Columns.Any(c => string.IsNullOrEmpty(c.Field))) throw new Exception("The artwork column was saved with the song columns");
                    grid.Columns.First(c => c.SortMemberPath == "Genre").DisplayIndex = 0;
                    windowType.GetMethod("Tracks_ColumnReordered", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object?[] { grid, new DataGridColumnEventArgs(grid.Columns.First(c => c.SortMemberPath == "Genre")) });
                    if (gutter.DisplayIndex != 0) throw new Exception("A column dragged in front of the covers stayed there");
                    Console.WriteLine("PASS The artwork column stays first and out of the column chooser and saved layout");
                    var groupBy = (ComboBox)window.FindName("GroupBy");
                    groupBy.SelectedItem = groupBy.Items.Cast<ComboBoxItem>().First(i => Equals(i.Content, "Genre")); await Task.Delay(300);
                    await (Task)refresh.Invoke(window, null)!; await Task.Delay(300);
                    if (Blocks().Length != 0 || (Groups()?.Count ?? 0) == 0 || gutter.Visibility != Visibility.Collapsed) throw new Exception("Grouping by another field still showed album blocks");
                    groupBy.SelectedIndex = 0; await Task.Delay(300);
                    blockTerms.Clear(); blockTerms.Add(new SortTerm("Title")); sortField.SetValue(window, "Title");
                    await (Task)refresh.Invoke(window, null)!; await Task.Delay(300);
                    if (Blocks().Length != 0 || gutter.Visibility != Visibility.Collapsed) throw new Exception("Sorting by title still showed album blocks");
                    blockTerms.Clear(); blockTerms.Add(new SortTerm("AlbumArtist")); sortField.SetValue(window, "AlbumArtist");
                    await (Task)refresh.Invoke(window, null)!; await Task.Delay(300);
                    if (Blocks().Length != 2) throw new Exception("Sorting by album artist did not show album blocks");
                    var artworkMenu = (MenuItem)window.FindName("AlbumArtworkMenu");
                    artworkMenu.IsChecked = false; windowType.GetMethod("AlbumArtworkMenu_Click", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { artworkMenu, new RoutedEventArgs() }); await Task.Delay(500);
                    if (Blocks().Length != 0 || gutter.Visibility != Visibility.Collapsed || savedSettings.AlbumArtworkInSongList) throw new Exception("Turning off album artwork in the song list kept the album blocks");
                    artworkMenu.IsChecked = true; windowType.GetMethod("AlbumArtworkMenu_Click", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { artworkMenu, new RoutedEventArgs() }); await Task.Delay(500);
                    if (Blocks().Length != 2) throw new Exception("Turning album artwork back on did not bring the album blocks back");
                    Console.WriteLine("PASS Album blocks follow album and album artist sorts only, give way to Group by, and turn off from the View menu");
                    blockTerms.Clear(); blockTerms.AddRange(savedTerms); sortField.SetValue(window, savedSort); directionField.SetValue(window, savedDesc);
                    searchBox.Text = ""; searchField.SelectedIndex = savedSearchField;
                    await (Task)refresh.Invoke(window, null)!; await Task.Delay(300);
                }
                {
                    // Discover: a view of picks from the whole library, opened from the sidebar and never on launch.
                    var navigation = (ListBox)window.FindName("LibraryNavigation");
                    ListBoxItem Section(string tag) => navigation.Items.OfType<ListBoxItem>().First(item => Equals(item.Tag, tag));
                    var discoverHost = (ContentControl)window.FindName("DiscoverHost"); var tracksPane = (FrameworkElement)window.FindName("TracksView");
                    var settingsNow = (MainWindow.Settings)windowType.GetField("settings", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                    var visualBefore = settingsNow.VisualLibraryView;
                    var heard = liveStore.QueryTracks(new TrackQuery { Album = "Blockette Album", MaximumPlayCount = 0, Limit = 1 }).First().Id; liveStore.RecordPlay(heard);
                    navigation.SelectedItem = Section("Discover");
                    object? picksNow = null;
                    for (var retry = 0; retry < 100 && picksNow == null; retry++) { await Task.Delay(50); picksNow = discoverHost.Content?.GetType().GetProperty("Picks", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(discoverHost.Content); }
                    if (discoverHost.Visibility != Visibility.Visible || tracksPane.Visibility != Visibility.Collapsed || ((FrameworkElement)window.FindName("ViewActions")).Visibility != Visibility.Collapsed || ((FrameworkElement)window.FindName("FacetScroller")).Visibility != Visibility.Collapsed || picksNow is not DiscoverPicks shown)
                        throw new Exception("Discover did not replace the song list and its filters with its picks");
                    if (shown.LastPlayed == null || shown.NeverPlayedAlbums == 0) throw new Exception("Discover did not show the last-played album or the never-played albums");
                    discoverHost.UpdateLayout();
                    liveStore.SetSetting("unrelated", "value");
                    windowType.GetMethod("ShowDiscover", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                    await Task.Delay(200);
                    if (!ReferenceEquals(shown, discoverHost.Content!.GetType().GetProperty("Picks", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(discoverHost.Content)))
                        throw new Exception("Unchanged Discover rebuilt its shelves");
                    if (((TextBlock)window.FindName("ViewTitle")).Text != "Discover" ||
                        Descendants(discoverHost).OfType<TextBlock>().Any(x => x.Text == "Discover"))
                        throw new Exception("Discover should have one heading in the main window");
                    var shuffleUnheard = Descendants(discoverHost).OfType<Button>().First(b => Descendants(b).OfType<TextBlock>().Any(t => t.Text == "Shuffle unplayed songs"));
                    shuffleUnheard.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(800);
                    var unheardQueue = ((IReadOnlyList<QueueEntry>)windowType.GetField("queue", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!).Select(e => e.TrackId).ToArray();
                    var unplayed = liveStore.QueryQueue(new TrackQuery { MaximumPlayCount = 0 }).Select(e => e.TrackId).ToHashSet();
                    if (unheardQueue.Length != unplayed.Count || !unheardQueue.All(unplayed.Contains) || unheardQueue.Contains(heard)) throw new Exception("Shuffling unplayed songs queued songs that have been played, or left some out");
                    windowType.GetMethod("Stop_Click", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { window, new RoutedEventArgs() });
                    Console.WriteLine("PASS Discover replaces the song list with picks from the library, and shuffles exactly the songs never played");
                    windowType.GetMethod("SaveSettings", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                    var savedJson = System.IO.File.ReadAllText(System.IO.Path.Combine(App.DataDirectory, "settings.json"));
                    if (settingsNow.VisualLibraryView != visualBefore || !settingsNow.LastViewDiscover || !savedJson.Contains("\"LastViewDiscover\": true")) throw new Exception("Opening Discover was not saved as the view to open on");
                    navigation.SelectedItem = Section("Songs"); await Task.Delay(300);
                    if (discoverHost.Visibility != Visibility.Collapsed || tracksPane.Visibility != Visibility.Visible || ((FrameworkElement)window.FindName("ViewActions")).Visibility != Visibility.Visible) throw new Exception("Choosing Songs did not leave Discover");
                    navigation.SelectedItem = Section("Discover"); await Task.Delay(300);
                    Node(dragList).IsSelected = true; await Task.Delay(400);
                    if (discoverHost.Visibility != Visibility.Collapsed || navigation.SelectedItem == Section("Discover")) throw new Exception("Choosing a playlist did not leave Discover");
                    Console.WriteLine("PASS Discover is remembered, and Songs and playlists leave it");
                }
                if (selectedBeforeRandom != null) Node(selectedBeforeRandom.Id).IsSelected = true; else ((Button)window.FindName("LibraryRootButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(400);
                var dialogsType = windowType.Assembly.GetType("WBTunes.Desktop.Dialogs")!;
                object? AskDuplicates(string button)
                {
                    string[] seen = Array.Empty<string>();
                    _ = window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
                    {
                        var prompt = Application.Current.Windows.OfType<Window>().Single(x => x.Title == "Already in your library"); prompt.UpdateLayout();
                        seen = Descendants(prompt).OfType<TextBlock>().Select(x => x.Text).ToArray();
                        Descendants(prompt).OfType<Button>().First(x => Equals(x.Content, button)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    });
                    var answer = dialogsType.GetMethod("SharedDuplicates")!.Invoke(null, new object[] { window, new[] { "Song A", "Song B" }, 5 });
                    if (!seen.Any(x => x.Contains("2 of the 5")) || !seen.Any(x => x.Contains("Song B"))) throw new Exception("Duplicate prompt did not name the existing tracks");
                    return answer;
                }
                if (!Equals(AskDuplicates("Overwrite"), SharedDuplicateAction.Overwrite) || !Equals(AskDuplicates("Add as new copy"), SharedDuplicateAction.AddCopy) || !Equals(AskDuplicates("Keep existing"), SharedDuplicateAction.KeepExisting) || AskDuplicates("Cancel") != null)
                    throw new Exception("Duplicate prompt returned the wrong choice");
                Console.WriteLine("PASS Copying tracks already in the library asks to overwrite or add a new copy");
                var dragStore = (LibraryStore)windowType.GetField("store", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                foreach (var (album, title) in new[] { ("Drag One", "One A"), ("Drag One", "One B"), ("Drag Two", "Two A"), ("Drag Three", "Three A") })
                    dragStore.AddTrack(new WBTunes.Core.Track { Title = title, Album = album, Location = System.IO.Path.Combine(App.DataDirectory, title + ".mp3") });
                await (Task)windowType.GetMethod("RefreshAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                var facetLists = (Dictionary<string, ListBox>)windowType.GetField("facetLists", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                var albumList = facetLists["Album"]; var albumChoices = albumList.Items.Cast<object>().ToArray();
                object AlbumChoice(string label) => albumChoices.First(x => x.GetType().GetProperty("Value")!.GetValue(x) as string == label);
                albumList.SelectedItems.Clear(); albumList.SelectedItems.Add(AlbumChoice("Drag One")); albumList.SelectedItems.Add(AlbumChoice("Drag Two"));
                var dragTarget = dragStore.CreatePlaylist("Album drop");
                var browserDrag = windowType.GetMethod("CurrentBrowserDrag", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                await (Task<(int Added, int Skipped)>)windowType.GetMethod("AddBrowserSelectionToPlaylistAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new[] { browserDrag, dragTarget })!;
                var droppedTitles = dragStore.QueryTracks(new TrackQuery { PlaylistId = dragTarget }).Select(t => t.Title).OrderBy(t => t).ToArray();
                if (!droppedTitles.SequenceEqual(new[] { "One A", "One B", "Two A" })) throw new Exception("Album selection added the wrong tracks: " + string.Join(", ", droppedTitles));
                albumList.SelectedItems.Clear(); albumList.SelectedIndex = 0;
                Console.WriteLine("PASS A multi-album selection adds every track from those albums to a playlist");
                var refreshLibrary = windowType.GetMethod("RefreshAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var browserMenu = (MenuItem)window.FindName("ColumnBrowserMenu");
                albumList.SelectedIndex = -1;
                albumList.SelectedItem = AlbumChoice("Drag One");
                await (Task)refreshLibrary.Invoke(window, null)!;
                grid.SelectedItem = grid.Items.OfType<MainWindow.TrackRow>().Single(row => row.Track.Title == "One A");
                var shownRows = grid.ItemsSource;
                var shownAlbums = albumList.ItemsSource;
                albumsView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dragStore.AddTrack(new WBTunes.Core.Track { Title = "One C", Album = "Drag One", Location = System.IO.Path.Combine(App.DataDirectory, "one-c.mp3") });
                dragStore.AddTrack(new WBTunes.Core.Track { Title = "New facet", Album = "New album facet", Location = System.IO.Path.Combine(App.DataDirectory, "new-facet.mp3") });
                await (Task)refreshLibrary.Invoke(window, null)!;
                if (!ReferenceEquals(shownRows, grid.ItemsSource) || !ReferenceEquals(shownAlbums, albumList.ItemsSource))
                    throw new Exception("Refreshing Albums rebuilt a hidden song grid or Column Browser");
                if (albumList.SelectedItem?.GetType().GetProperty("Value")!.GetValue(albumList.SelectedItem) as string != "Drag One")
                    throw new Exception("The hidden Column Browser lost its active album filter");
                songsView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (var attempt = 0; attempt < 100 && ReferenceEquals(shownRows, grid.ItemsSource); attempt++) await Task.Delay(20);
                if (!grid.Items.OfType<MainWindow.TrackRow>().Select(row => row.Track.Title).OrderBy(title => title).SequenceEqual(new[] { "One A", "One B", "One C" })
                    || !albumList.Items.Cast<object>().Any(choice => choice.GetType().GetProperty("Value")!.GetValue(choice) as string == "New album facet")
                    || grid.SelectedItem is not MainWindow.TrackRow { Track.Title: "One A" }
                    || !browserMenu.IsChecked)
                    throw new Exception("Returning to Songs did not refresh the grid and browser with the active album filter");
                albumList.SelectedItems.Clear(); albumList.SelectedIndex = 0;
                await (Task)refreshLibrary.Invoke(window, null)!;
                Console.WriteLine("PASS Hidden panes defer refresh and catch up with filters intact when Songs is shown");
                var preferencesType = windowType.Assembly.GetType("WBTunes.Desktop.PreferencesWindow")!;
                var currentSettings = (MainWindow.Settings)windowType.GetField("settings", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                var preferences = (Window)Activator.CreateInstance(preferencesType, window, currentSettings, Array.Empty<AudioOutputDevice>(), App.DataDirectory, new Func<WBTunes.Audio.Dlna.DlnaStatus?>(() => null))!;
                preferences.ShowActivated = false; preferences.Opacity = 0; preferences.ShowInTaskbar = false; preferences.Show(); preferences.UpdateLayout();
                var tabs = Descendants(preferences).OfType<TabControl>().First(); tabs.SelectedItem = tabs.Items.OfType<TabItem>().First(tab => Equals(tab.Header, "Files")); preferences.UpdateLayout();
                var labels = Descendants(preferences).OfType<TextBlock>().Select(x => x.Text).ToArray();
                if (labels.Contains("Converted audio destination") || !labels.Contains("Managed music folder")) throw new Exception("Preferences still exposes a separate conversion destination");
                preferences.Close(); Console.WriteLine("PASS Conversion uses the managed folder without a separate destination preference");
                if (currentSettings.DlnaEnabled) throw new Exception("The DLNA media server should be off until it is chosen");
                var dlnaStatus = new WBTunes.Audio.Dlna.DlnaStatus(true, 47825, new[] { "http://192.168.0.2:47825/" }, null,
                    new[] { new WBTunes.Audio.Dlna.DlnaClient(System.Net.IPAddress.Parse("192.168.0.40"), "Kodi/21.1 (Linux; Android 11; SHIELD Android TV)", DateTime.UtcNow, DateTime.UtcNow) });
                var dlnaPreferences = (Window)Activator.CreateInstance(preferencesType, window, currentSettings, Array.Empty<AudioOutputDevice>(), App.DataDirectory, new Func<WBTunes.Audio.Dlna.DlnaStatus?>(() => dlnaStatus))!;
                dlnaPreferences.ShowActivated = false; dlnaPreferences.Opacity = 0; dlnaPreferences.ShowInTaskbar = false; dlnaPreferences.Show(); dlnaPreferences.UpdateLayout();
                var dlnaTabs = Descendants(dlnaPreferences).OfType<TabControl>().First(); dlnaTabs.SelectedItem = dlnaTabs.Items.OfType<TabItem>().First(tab => Equals(tab.Header, "Sharing")); dlnaPreferences.UpdateLayout();
                var dlnaTexts = Descendants(dlnaPreferences).OfType<TextBlock>().Select(x => x.Text).ToArray();
                var dlnaBox = Descendants(dlnaPreferences).OfType<CheckBox>().SingleOrDefault(box => (box.Content as string)?.Contains("DLNA") == true);
                if (dlnaBox == null || dlnaBox.IsChecked == true || !dlnaTexts.Contains("DLNA media server") || !dlnaTexts.Any(t => t.Contains("http://192.168.0.2:47825/")) || !dlnaTexts.Any(t => t.Contains("192.168.0.40") && t.Contains("SHIELD")))
                    throw new Exception("Preferences → Sharing doesn't show the DLNA switch, address and connected devices");
                dlnaPreferences.Close(); Console.WriteLine("PASS Preferences → Sharing offers the DLNA media server, off by default, with its address and connected devices");
                var conversionType = typeof(MainWindow).Assembly.GetType("WBTunes.Desktop.ConversionSettingsWindow")!;
                var conversion = (Window)Activator.CreateInstance(conversionType, window, Array.Empty<ConversionPreset>(), "aac", new ConversionOptions(), null, null, Array.Empty<WBTunes.Core.Track>())!;
                conversion.ShowActivated = false; conversion.Opacity = 0; conversion.ShowInTaskbar = false; conversion.Show(); conversion.UpdateLayout();
                var presetField = conversionType.GetField("preset", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var presetSelector = (ComboBox)presetField.GetValue(conversion)!; presetSelector.SelectedIndex = 0;
                var optionsMethod = conversionType.GetMethod("TryOptions", BindingFlags.NonPublic | BindingFlags.Instance)!;
                object?[] conversionArgs = { null };
                if (!(bool)optionsMethod.Invoke(conversion, conversionArgs)! || conversionArgs[0] is not ConversionOptions { RateMode: "vbr", VbrQuality: 2, BitRateKbps: null, SampleRate: 44100, Channels: 2 }) throw new Exception("AAC VBR preset did not configure the encoder");
                var chooseFormat = conversionType.GetMethod("ChooseFormat", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var bitrateSelector = (ComboBox)conversionType.GetField("bitrate", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(conversion)!;
                var depthSelector = (ComboBox)conversionType.GetField("depth", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(conversion)!;
                if (bitrateSelector.IsVisible || depthSelector.IsVisible) throw new Exception("Conversion settings shows settings that do not apply");
                chooseFormat.Invoke(conversion, new object[] { "flac" }); conversion.UpdateLayout();
                if (bitrateSelector.IsVisible || !depthSelector.IsVisible) throw new Exception("Conversion settings did not adapt to a lossless format");
                var serialized = System.Text.Json.JsonSerializer.Serialize(new ConversionPreset { Name = "My VBR", Format = "aac", Options = (ConversionOptions)conversionArgs[0]! });
                var savedPreset = System.Text.Json.JsonSerializer.Deserialize<ConversionPreset>(serialized)!;
                if (savedPreset.Name != "My VBR" || savedPreset.Options.RateMode != "vbr" || savedPreset.Options.VbrQuality != 2 || savedPreset.Options.BitRateKbps != null) throw new Exception("Conversion preset did not round-trip");
                conversion.Close(); Console.WriteLine("PASS Conversion dialog adapts by format and preserves the AAC VBR preset");
                var sharingType = typeof(MainWindow).Assembly.GetType("WBTunes.Desktop.HomeSharingWindow")!;
                var sharingStore = (LibraryStore)windowType.GetField("store", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                var sharing = (Window)Activator.CreateInstance(sharingType, window, sharingStore, currentSettings.MediaRoot)!;
                sharing.ShowActivated = false; sharing.Opacity = 0; sharing.ShowInTaskbar = false; sharing.Show(); sharing.UpdateLayout();
                var sharingButtons = Descendants(sharing).OfType<Button>().ToArray();
                if (!sharingButtons.Any(b => Equals(b.Content, "Paste connection code")) || sharingButtons.Single(b => Equals(b.Content, "Search")).IsEnabled) throw new Exception("Home Sharing paste button or initial search state is incorrect");
                sharing.Close(); Console.WriteLine("PASS Home Sharing has a dedicated paste button and disables search until connected");
                var sharedSession = windowType.GetField("sharingSession", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                var sessionType = sharedSession.GetType();
                sessionType.GetMethod("Start")!.Invoke(sharedSession, new object[] { sharingStore, "127.0.0.1" });
                var shareCode = (string)sessionType.GetProperty("Code")!.GetValue(sharedSession)!;
                var shareDialog = (Window)Activator.CreateInstance(sharingType, window, sharingStore, currentSettings.MediaRoot, sharedSession)!;
                shareDialog.ShowActivated = false; shareDialog.Opacity = 0; shareDialog.ShowInTaskbar = false; shareDialog.Show(); shareDialog.Close();
                await new HomeShareClient(HomeShareCode.Parse(shareCode)).ListPageAsync(0);
                sessionType.GetMethod("Stop")!.Invoke(sharedSession, null);
                Console.WriteLine("PASS Sharing remains active after its setup window closes");
                var restartStore = new LibraryStore(System.IO.Path.Combine(App.DataDirectory, "sharing-restart.db"));
                var firstSession = Activator.CreateInstance(sessionType, true)!;
                sessionType.GetMethod("Initialize")!.Invoke(firstSession, new object[] { restartStore });
                sessionType.GetMethod("Start")!.Invoke(firstSession, new object[] { restartStore, "127.0.0.1" });
                var restartCode = (string)sessionType.GetProperty("Code")!.GetValue(firstSession)!;
                ((IDisposable)firstSession).Dispose();
                var secondSession = Activator.CreateInstance(sessionType, true)!;
                sessionType.GetMethod("Initialize")!.Invoke(secondSession, new object[] { restartStore });
                if (!(bool)sessionType.GetProperty("IsSharing")!.GetValue(secondSession)! || (string)sessionType.GetProperty("Code")!.GetValue(secondSession)! != restartCode) throw new Exception("Sharing did not resume with the same code after restart");
                await new HomeShareClient(HomeShareCode.Parse(restartCode)).PingAsync();
                sessionType.GetMethod("Stop")!.Invoke(secondSession, null); ((IDisposable)secondSession).Dispose();
                var thirdSession = Activator.CreateInstance(sessionType, true)!;
                sessionType.GetMethod("Initialize")!.Invoke(thirdSession, new object[] { restartStore });
                if ((bool)sessionType.GetProperty("IsSharing")!.GetValue(thirdSession)!) throw new Exception("Explicitly stopped sharing restarted");
                ((IDisposable)thirdSession).Dispose();
                Console.WriteLine("PASS Sharing resumes after restart and stays stopped after an explicit stop");
                var sampleFile = System.IO.Path.Combine(App.DataDirectory, "shared-test.mp3"); System.IO.File.WriteAllText(sampleFile, "fixture");
                var sampleId = sharingStore.AddTrack(new WBTunes.Core.Track { Title = "Remote fixture", Artist = "Remote artist", Album = "Remote album", Location = sampleFile });
                using (var server = new HomeShareServer(sharingStore, persistent: true))
                {
                    var ticket = server.Ticket("127.0.0.1");
                    sessionType.GetMethod("Remember")!.Invoke(sharedSession, new object[] { ticket });
                    var sharedPanel = (StackPanel)window.FindName("SharedLibrariesPanel");
                    for (var retry = 0; retry < 50 && sharedPanel.Children.Count == 0; retry++) await Task.Delay(100);
                    if (sharedPanel.Children.Count != 1) throw new Exception("Remembered online computer did not appear in the sidebar");
                    var sharedButton = sharedPanel.Children.OfType<Button>().Single();
                    sharedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for (var retry = 0; retry < 50 && !grid.Items.OfType<MainWindow.TrackRow>().Any(r => r.Title == "Remote fixture"); retry++) await Task.Delay(100);
                    var remoteRow = grid.Items.OfType<MainWindow.TrackRow>().FirstOrDefault(r => r.Title == "Remote fixture") ?? throw new Exception("Shared track did not appear in the mounted library");
                    grid.SelectedItems.Add(remoteRow);
                    windowType.GetMethod("RemoveFromLibrary_Click", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { window, new RoutedEventArgs() });
                    if (sharingStore.GetTrack(sampleId) == null) throw new Exception("Read-only shared view removed a local track with the same ID");
                    var sharedRows = (Dictionary<long, SharedTrack>)windowType.GetField("remoteRows", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                    var drag = new MainWindow.RemoteDrag(ticket, [sharedRows[sampleId]]);
                    var dragPayload = drag.CreateData(CancellationToken.None, new Progress<string>());
                    if (!ReferenceEquals(SharedFileDrag.Payload(dragPayload).GetData("WBTunesRemoteTracks"), drag) || TrackFileDrag.HasOutsideFiles(dragPayload))
                        throw new Exception("Remote drag lost its in-app copy or was treated as an Explorer import");
                    DragEventArgs RemoteDragArgs(DependencyObject target) { var arg = (DragEventArgs)dragConstructor.Invoke(new object[] { dragPayload, DragDropKeyStates.LeftMouseButton, DragDropEffects.Copy, target, new Point() }); arg.RoutedEvent = DragDrop.DragOverEvent; arg.Source = target; return arg; }
                    var localTarget = (Button)window.FindName("LibraryRootButton"); var remoteLibraryDrop = RemoteDragArgs(localTarget);
                    windowType.GetMethod("Library_DragOver", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { window, remoteLibraryDrop });
                    var remotePlaylistDrop = RemoteDragArgs(Node(playlistA)); windowType.GetMethod("Playlist_DragOver", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { tree, remotePlaylistDrop });
                    if (remoteLibraryDrop.Effects != DragDropEffects.Copy || remotePlaylistDrop.Effects != DragDropEffects.Copy) throw new Exception("Remote tracks cannot be dragged to local targets");
                    var previousRoot = currentSettings.MediaRoot; currentSettings.MediaRoot = System.IO.Path.Combine(App.DataDirectory, "shared-test-managed");
                    // This fixture shares its own library, so the track is already present and the copy must ask first.
                    async Task<bool> AnswerDuplicatePrompt(string button)
                    {
                        for (var retry = 0; retry < 100; retry++)
                        {
                            if (Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.Title == "Already in your library") is { } prompt)
                            { prompt.UpdateLayout(); Descendants(prompt).OfType<Button>().First(x => Equals(x.Content, button)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return true; }
                            await Task.Delay(50);
                        }
                        return false;
                    }
                    var answeredPrompt = AnswerDuplicatePrompt("Add as new copy");
                    await (Task)windowType.GetMethod("ImportRemoteAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object?[] { drag, playlistA })!;
                    if (!await answeredPrompt) throw new Exception("Copying a track already in the library did not ask first");
                    if (!sharingStore.HasSharedTrack(ticket.LibraryId, sampleId) || sharingStore.CountTracks(new TrackQuery { PlaylistId = playlistA }) != playlistOccurrenceCountBeforeShare + 1 || !System.IO.File.Exists(sampleFile)) throw new Exception("Remote drop did not copy into local playlist or changed source");
                    currentSettings.MediaRoot = previousRoot;
                    Console.WriteLine("PASS Shared library mounts, blocks deletion, and copies remote tracks to a local playlist");
                    var libraryButton = (Button)window.FindName("LibraryRootButton"); libraryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(300);
                }
                await (Task)windowType.GetMethod("CheckSharedLibrariesAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                if (((StackPanel)window.FindName("SharedLibrariesPanel")).Children.Count != 0) throw new Exception("Offline shared library remained in the sidebar");
                var rememberedPeers = (System.Collections.IEnumerable)sessionType.GetProperty("Remembered")!.GetValue(sharedSession)!;
                var rememberedPeer = rememberedPeers.Cast<ShareTicket>().Single();
                using (var reconnectedServer = new HomeShareServer(sharingStore, persistent: true))
                {
                    await (Task)windowType.GetMethod("CheckSharedLibrariesAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                    if (((StackPanel)window.FindName("SharedLibrariesPanel")).Children.Count != 1) throw new Exception("Shared library did not reappear after reconnecting");
                    sessionType.GetMethod("Forget")!.Invoke(sharedSession, new object[] { rememberedPeer.LibraryId });
                    await Task.Delay(100);
                    await (Task)windowType.GetMethod("CheckSharedLibrariesAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
                    if (((System.Collections.IEnumerable)sessionType.GetProperty("Remembered")!.GetValue(sharedSession)!).Cast<ShareTicket>().Any() || ((StackPanel)window.FindName("SharedLibrariesPanel")).Children.Count != 0) throw new Exception("Disconnected computer was not forgotten");
                }
                Console.WriteLine("PASS Remembered shares reappear after reconnecting and stay forgotten after disconnect");
                var type = typeof(MainWindow);
                var job = type.GetMethod("RunJob", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var report = type.GetMethod("SetJobProgress", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var running = (Task)job.Invoke(window, new object[] { "Testing import", (Func<Task>)(() => gate.Task) })!;
                if (!window.IsEnabled || !grid.IsEnabled || window.Cursor == System.Windows.Input.Cursors.Wait) throw new Exception("Background job made the window appear disabled");
                var beforeSelection = grid.SelectedItems.Count;
                grid.UnselectAll();
                if (grid.SelectedItems.Count != 0) throw new Exception("Song selection did not respond during a background job");
                Console.WriteLine("PASS Background jobs keep the window and song list interactive");
                report.Invoke(window, new object[] { "Import audio", "Importing audio", 2L, 10L, false });
                await Task.Delay(1300);
                var panel = (FrameworkElement)window.FindName("JobProgressPanel");
                var bar = (ProgressBar)window.FindName("JobProgressBar");
                var timing = (TextBlock)window.FindName("JobProgressTiming");
                if (panel.Visibility != Visibility.Visible || bar.IsIndeterminate || Math.Abs(bar.Value - 20) > .01 || !timing.Text.Contains("Remaining ~") || !timing.Text.Contains("2 / 10")) throw new Exception("Determinate progress or ETA did not appear");
                Console.WriteLine("PASS Determinate progress displays completion, elapsed time and estimated remaining time");
                report.Invoke(window, new object[] { "Scan", "Scanning folders", 0L, 0L, false });
                if (!bar.IsIndeterminate || !timing.Text.Contains("Calculating")) throw new Exception("Unknown totals did not switch to indeterminate progress");
                Console.WriteLine("PASS Unknown scan totals show indeterminate progress without a fabricated ETA");
                gate.SetResult(); await running;
                if (panel.Visibility != Visibility.Collapsed) throw new Exception("Progress panel remained visible after completion");
                Console.WriteLine("PASS Progress panel closes after the operation");
                static double Luma(Color color) => (.2126 * color.R + .7152 * color.G + .0722 * color.B) / 255;
                [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
                static (WeakReference Original, System.Windows.Media.Imaging.BitmapImage Thumbnail) Thumbnail()
                {
                    var bytes = SolidPng(0xC0, 0x20, 0x20);
                    var decode = typeof(MainWindow).Assembly.GetType("WBTunes.Desktop.AlbumArtLoader")!.GetMethod("DecodeImage", BindingFlags.Static | BindingFlags.NonPublic)!;
                    return (new WeakReference(bytes), (System.Windows.Media.Imaging.BitmapImage)decode.Invoke(null, new object[] { bytes, 24 })!);
                }
                var decoded = Thumbnail();
                GC.Collect();
                if (decoded.Original.IsAlive || decoded.Thumbnail.PixelWidth != 24) throw new Exception("The thumbnail retained the original artwork or failed to decode");
                Console.WriteLine("PASS A cached thumbnail releases its original artwork bytes");
                var redAccent = ArtworkAmbience.Analyze(SolidPng(0xC0, 0x20, 0x20)).Accent;
                if (redAccent.R <= redAccent.G || redAccent.R <= redAccent.B || Luma(redAccent) < .3) throw new Exception($"A red cover gave the accent {redAccent}");
                if (ArtworkAmbience.Analyze(SolidPng(0x80, 0x80, 0x80)).Accent != ArtworkAmbience.NeutralAccent) throw new Exception("A grey cover was given a colour");
                if (ArtworkAmbience.Analyze(new byte[] { 1, 2, 3 }) is not { Backdrop: null } unreadable || unreadable.Accent != ArtworkAmbience.NeutralAccent) throw new Exception("Unreadable artwork did not fall back to neutral");
                var paleBackdrop = ArtworkAmbience.Analyze(SolidPng(0xF8, 0xF4, 0xEC)).Backdrop!;
                var palePixel = new byte[4]; paleBackdrop.CopyPixels(new Int32Rect(0, 0, 1, 1), palePixel, 4, 0);
                if (Luma(Color.FromRgb(palePixel[2], palePixel[1], palePixel[0])) > .33) throw new Exception("A pale cover gave a backdrop too bright for white text");
                Console.WriteLine("PASS Cover colours stay readable on the Now Playing stage, and grey or unreadable covers stay neutral");
                var reduced = WaveformReader.Reduce(new float[] { 0, .25f, .5f, .25f, 0, .25f, .125f, 0 }, 4);
                if (reduced.Length != 4 || Math.Abs(reduced.Max() - 1) > .001 || WaveformReader.Reduce(Array.Empty<float>(), 4).Length != 0 || WaveformReader.Reduce(new float[] { 0, 0 }, 3).Any(level => level != 0)) throw new Exception("Waveform reduction gave the wrong bars");
                Console.WriteLine("PASS Waveforms fit any bar count and scale to the loudest bar");
                var stageFlags = BindingFlags.NonPublic | BindingFlags.Instance;
                {
                    var jumpTrack = liveStore.AddTrack(new WBTunes.Core.Track { Title = "Jump target", Artist = "Jump artist", Album = "Jump album", Location = System.IO.Path.Combine(App.DataDirectory, "jump-target.mp3") });
                    var jumpOpener = liveStore.AddTrack(new WBTunes.Core.Track { Title = "Jump opener", Artist = "Jump artist", Album = "Jump album", TrackNumber = 1, Location = System.IO.Path.Combine(App.DataDirectory, "jump-opener.mp3") });
                    var jumpStranger = liveStore.AddTrack(new WBTunes.Core.Track { Title = "Jump stranger", Artist = "Someone else", Album = "Jump album", TrackNumber = 1, Location = System.IO.Path.Combine(App.DataDirectory, "jump-stranger.mp3") });
                    await (Task)windowType.GetMethod("RefreshSearchIndexAsync", stageFlags)!.Invoke(window, null)!;
                    var indexField = windowType.GetField("searchIndex", stageFlags)!;
                    var beforeSetting = indexField.GetValue(window);
                    liveStore.SetSetting("unrelated", "again");
                    await (Task)windowType.GetMethod("RefreshSearchIndexAsync", stageFlags)!.Invoke(window, null)!;
                    if (beforeSetting == null || !ReferenceEquals(beforeSetting, indexField.GetValue(window)))
                        throw new Exception("An unrelated setting rebuilt the search index");
                    liveStore.RecordPlay(jumpTrack);
                    var openJump = windowType.GetMethod("OpenJump", stageFlags)!; var jumpField = windowType.GetField("jump", stageFlags)!;
                    openJump.Invoke(window, new object[] { "jump tar" });
                    var overlay = (JumpOverlay)jumpField.GetValue(window)!;
                    // Opening Jump rebuilds the index when the library has changed, and the rebuild searches again; wait for it so this search is the last.
                    await (Task)windowType.GetMethod("RefreshSearchIndexAsync", stageFlags)!.Invoke(window, null)!;
                    if (ReferenceEquals(beforeSetting, indexField.GetValue(window))) throw new Exception("Jump did not update play ranking");
                    await overlay.SearchAsync(); window.UpdateLayout();
                    if (!overlay.IsOpen || overlay.Text != "jump tar") throw new Exception("Jump did not open with the typed text");
                    if (overlay.SelectedItem is not { Kind: JumpKind.Song, Title: "Jump target" }) throw new Exception("Jump did not highlight the matching song: " + overlay.SelectedItem);
                    static void PressJumpKey(Window target, Key key) => target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    if (Keyboard.FocusedElement is not TextBox { Text: "jump tar" }) throw new Exception("Jump did not take the keyboard as it opened, so fast typing would lose letters");
                    Keyboard.ClearFocus();
                    if (!overlay.TakeStrayText("g") || overlay.Text != "jump targ") throw new Exception("A letter typed before Jump had focus was lost");
                    PressJumpKey(window, Key.Escape);
                    if (overlay.IsOpen) throw new Exception("Esc did not close Jump");
                    var expire = windowType.GetMethod("ReleaseIdleCaches", stageFlags)!;
                    if (overlay.Index == null) throw new Exception("Closing Jump discarded the warm index immediately");
                    expire.Invoke(window, null);
                    if (indexField.GetValue(window) != null || overlay.Index != null || overlay.Results.Count != 0)
                        throw new Exception("Idle search retained its index or results");
                    openJump.Invoke(window, new object[] { "jump tar" });
                    await (Task)windowType.GetMethod("RefreshSearchIndexAsync", stageFlags)!.Invoke(window, null)!;
                    expire.Invoke(window, null);
                    await overlay.SearchAsync();
                    if (overlay.SelectedItem?.Title != "Jump target") throw new Exception("Cold search lost its query or idle cleanup interrupted an active search");
                    overlay.Close();
                    Console.WriteLine("PASS Idle cleanup releases hidden search results and preserves an open search");
                    var hit = new WBTunes.Core.AlbumHit("Jump album", "Jump artist", false, 1, jumpTrack, 1);
                    var albumEntries = liveStore.QueryQueue(typeof(MainWindow).Assembly.GetType("WBTunes.Desktop.VisualAlbumsWindow")!.GetMethod("AlbumQuery", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object?[] { new WBTunes.Core.TrackQuery(), hit.Album, hit.Owner, false, null, true }) as WBTunes.Core.TrackQuery ?? throw new Exception("No album query"));
                    if (albumEntries.Count != 2 || albumEntries.All(x => x.TrackId != jumpTrack)) throw new Exception("A Jump album does not resolve to its songs");
                    // Preferences switches it off entirely, and on again.
                    var jumpSettings = (MainWindow.Settings)windowType.GetField("settings", stageFlags)!.GetValue(window)!;
                    var applySearch = windowType.GetMethod("ApplyFloatingSearch", stageFlags)!; var jumpMenu = (MenuItem)window.FindName("JumpMenu");
                    if (!jumpSettings.FloatingSearch || new MainWindow.Settings().FloatingSearch != true) throw new Exception("Floating search should be on by default");
                    jumpSettings.FloatingSearch = false; applySearch.Invoke(window, null);
                    if (jumpMenu.Visibility != Visibility.Collapsed || windowType.GetField("searchIndex", stageFlags)!.GetValue(window) != null) throw new Exception("Turning floating search off left its menu or index behind");
                    openJump.Invoke(window, new object[] { "x" });
                    PressJumpKey(window, Key.K);
                    if (overlay.IsOpen) throw new Exception("Floating search opened while turned off");
                    jumpSettings.FloatingSearch = true; applySearch.Invoke(window, null);
                    await (Task)windowType.GetMethod("RefreshSearchIndexAsync", stageFlags)!.Invoke(window, null)!;
                    if (jumpMenu.Visibility != Visibility.Visible || windowType.GetField("searchIndex", stageFlags)!.GetValue(window) == null) throw new Exception("Turning floating search back on did not restore it");
                    // What each result does when chosen.
                    var runJump = windowType.GetMethod("RunJumpAsync", stageFlags)!; var queueField = windowType.GetField("queue", stageFlags)!;
                    var jumpSong = new JumpItem(JumpKind.Song, "Jump target", "Jump artist", "", jumpTrack, new WBTunes.Core.SongHit(jumpTrack, "Jump target", "Jump artist", "Jump album", "Jump artist", false, 0, 0, 1));
                    await (Task)runJump.Invoke(window, new object[] { jumpSong, false })!;
                    if (((IReadOnlyList<WBTunes.Core.QueueEntry>)queueField.GetValue(window)!).All(x => x.TrackId != jumpTrack)) throw new Exception("Enter on a song did not queue it");
                    var jumpSearchBox = (TextBox)window.FindName("SearchBox");
                    await (Task)runJump.Invoke(window, new object[] { jumpSong, true })!;
                    if (jumpSearchBox.Text != "Jump album" || ((ComboBox)window.FindName("SearchField")).SelectedItem is not ComboBoxItem { Tag: "Album" }) throw new Exception("Choosing a song did not show its album");
                    var albumRowIds = ((DataGrid)window.FindName("TracksGrid")).Items.OfType<MainWindow.TrackRow>().Select(x => x.Track.Id).ToArray();
                    if (!albumRowIds.Contains(jumpOpener) || !albumRowIds.Contains(jumpTrack) || albumRowIds.Contains(jumpStranger)) throw new Exception("Choosing a song should list its album and only its album: " + string.Join(",", albumRowIds));
                    if (Array.IndexOf(albumRowIds, jumpTrack) > Array.IndexOf(albumRowIds, jumpOpener)) throw new Exception("The album is not in track order");
                    if (((DataGrid)window.FindName("TracksGrid")).SelectedItem is not MainWindow.TrackRow shownRow || shownRow.Track.Id != jumpTrack) throw new Exception("Showing a song in the library did not select it");
                    jumpSearchBox.Text = ""; ((ComboBox)window.FindName("SearchField")).SelectedIndex = 0;
                    // Choosing a result shows it; Ctrl plays it.
                    bool? chosenShows = null; Action<JumpItem, bool> noteChoice = (_, shows) => chosenShows = shows;
                    overlay.Activated += noteChoice;
                    openJump.Invoke(window, new object[] { "jump target" }); await overlay.SearchAsync();
                    overlay.Activate(play: false);
                    if (chosenShows != true) throw new Exception("Enter or a click should show the result in the library");
                    await Task.Delay(300);
                    openJump.Invoke(window, new object[] { "jump target" }); await overlay.SearchAsync();
                    var jumpNowTitle = (TextBlock)window.FindName("NowTitle"); jumpNowTitle.Text = "";
                    overlay.Activate(play: true);
                    if (chosenShows != false) throw new Exception("Ctrl+Enter or Ctrl+click should play the result");
                    overlay.Activated -= noteChoice;
                    // That track has no audio file, so let the attempt finish before anything else uses the player.
                    for (var wait = 0; wait < 100 && jumpNowTitle.Text != "Queue finished"; wait++) await Task.Delay(50);
                    // A section with more results than it shows says so, and expands in place.
                    var showAllOverlay = new JumpOverlay(_ => null);
                    ((Grid)window.FindName("JumpHost")).Children.Add(showAllOverlay);
                    showAllOverlay.Index = new WBTunes.Core.LibrarySearchIndex(Enumerable.Range(1, 30).Select(i => new WBTunes.Core.SearchRow(i, "Tune", "Prolific", "", $"Record {i}", false, 0, 1000)), true);
                    showAllOverlay.Open("prolific"); await showAllOverlay.SearchAsync();
                    if (showAllOverlay.Results.Single(x => x.Kind == JumpKind.Artist).Subtitle != "30 albums") throw new Exception("Artist search did not display the album count");
                    showAllOverlay.Close();
                    showAllOverlay.Open("record"); await showAllOverlay.SearchAsync();
                    var albumRows = showAllOverlay.Results.Count(x => x.Kind == JumpKind.Album);
                    var showAllRow = showAllOverlay.Results.FirstOrDefault(x => x.Kind == JumpKind.ShowAll && x.Title == "Show all 30 albums") ?? throw new Exception("No way to see every album");
                    if (albumRows != 8) throw new Exception($"Expected 8 albums at first, saw {albumRows}");
                    var showAllPosition = showAllOverlay.Results.ToList().IndexOf(showAllRow); typeof(JumpOverlay).GetMethod("Select", stageFlags)!.Invoke(showAllOverlay, new object[] { showAllPosition });
                    showAllOverlay.Activate(play: false); await Task.Delay(100);
                    if (!showAllOverlay.IsOpen || showAllOverlay.Results.Count(x => x.Kind == JumpKind.Album) != 30 || showAllOverlay.Results.Any(x => x.Title == "Show all 30 albums") || showAllOverlay.SelectedItem != showAllOverlay.Results[showAllPosition]) throw new Exception("Show all did not list every album");
                    showAllOverlay.Close(); ((Grid)window.FindName("JumpHost")).Children.Remove(showAllOverlay);
                    jumpSearchBox.Text = ""; ((ComboBox)window.FindName("SearchField")).SelectedIndex = 0;
                    // The switch is on the General tab, and Preferences keeps what it is given.
                    var jumpPrefs = (Window)Activator.CreateInstance(windowType.Assembly.GetType("WBTunes.Desktop.PreferencesWindow")!, new object[] { window, jumpSettings, WBTunes.Audio.AudioPlayer.GetOutputDevices(), App.DataDirectory, new Func<WBTunes.Audio.Dlna.DlnaStatus?>(() => null) })!;
                    jumpPrefs.ShowActivated = false; jumpPrefs.Show(); jumpPrefs.UpdateLayout();
                    var jumpSwitch = Descendants(jumpPrefs).OfType<CheckBox>().First(x => Equals(x.Content, "Use floating search"));
                    if (jumpSwitch.IsChecked != true) throw new Exception("Preferences does not show floating search as on");
                    var switchBottom = jumpSwitch.TranslatePoint(new Point(0, jumpSwitch.ActualHeight), jumpPrefs).Y;
                    if (switchBottom > jumpPrefs.ActualHeight - 60) throw new Exception("The floating search option does not fit on the General tab");
                    jumpPrefs.Close();
                    Console.WriteLine("PASS Floating search opens as you type, plays or shows results, and turns off in Preferences");
                }
                var currentField = windowType.GetField("current", stageFlags)!; var setArtwork = windowType.GetMethod("SetPlayerArtwork", stageFlags)!;
                var openStage = windowType.GetMethod("OpenNowPlaying", stageFlags)!; var stageField = windowType.GetField("nowPlayingStage", stageFlags)!;
                var stageButton = (Button)window.FindName("NowPlayingButton");
                static void PressStageKey(Window target, Key key) => target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                openStage.Invoke(window, null);
                if (stageField.GetValue(window) is NowPlayingStage { IsOpen: true } || stageButton.IsEnabled) throw new Exception("Now Playing can open with nothing playing");
                currentField.SetValue(window, new WBTunes.Core.Track { Title = "Stage check", Artist = "Stage artist", Album = "Stage album", Location = "" });
                {
                    // The sequence can appear before any cover has coloured the stage, and the first cover must still be able to.
                    var ids = Enumerable.Range(0, 3).Select(i => liveStore.AddTrack(new WBTunes.Core.Track { Title = $"Before cover {i}", Artist = "Sequence artist", DurationMs = 60000, Location = System.IO.Path.Combine(App.DataDirectory, $"before-cover-{i}.mp3") })).ToArray();
                    windowType.GetField("queue", stageFlags)!.SetValue(window, ids.Select(id => new WBTunes.Core.QueueEntry(id, null)).ToArray());
                    windowType.GetField("queueIndex", stageFlags)!.SetValue(window, 1);
                    setArtwork.Invoke(window, new object?[] { null, null });
                    openStage.Invoke(window, null);
                    await Task.Delay(150); window.UpdateLayout();
                    var coverlessStage = (NowPlayingStage)stageField.GetValue(window)!;
                    var marker = Descendants(coverlessStage).OfType<TextBlock>().FirstOrDefault(text => text.Name == "Playing" && text.Visibility == Visibility.Visible) ?? throw new Exception("The current song in the sequence has no marker");
                    if (coverlessStage.Waveform.PlayedBrush.IsFrozen) throw new Exception("Showing the sequence froze the stage's accent, so the first cover can't change it");
                    setArtwork.Invoke(window, new object?[] { SolidPng(0xC0, 0x20, 0x20), null });
                    for (var wait = 0; wait < 60 && !(coverlessStage.AccentColor.R > coverlessStage.AccentColor.B && (marker.Foreground as SolidColorBrush)?.Color == coverlessStage.AccentColor); wait++) await Task.Delay(50);
                    if (coverlessStage.AccentColor.R <= coverlessStage.AccentColor.B || (marker.Foreground as SolidColorBrush)?.Color != coverlessStage.AccentColor) throw new Exception($"The sequence's marker did not follow the first cover: {coverlessStage.AccentColor}");
                    windowType.GetField("queue", stageFlags)!.SetValue(window, Array.Empty<WBTunes.Core.QueueEntry>()); windowType.GetField("queueIndex", stageFlags)!.SetValue(window, -1);
                    windowType.GetMethod("RefreshNowPlayingQueue", stageFlags)!.Invoke(window, null);
                    PressStageKey(window, Key.Escape);
                    Console.WriteLine("PASS The first cover can colour a stage that is already showing the sequence");
                }
                setArtwork.Invoke(window, new object?[] { SolidPng(0x20, 0x60, 0xC0), null });
                if (!stageButton.IsEnabled) throw new Exception("Now Playing can't be opened while a song is playing");
                var (stageWidth, stageHeight) = (window.Width, window.Height);
                window.Width = 860; window.Height = 700;
                PressStageKey(window, Key.F11); await Task.Delay(150); window.UpdateLayout();
                var stage = (NowPlayingStage)stageField.GetValue(window)!;
                if (!stage.IsOpen) throw new Exception("F11 did not open Now Playing");
                {
                    // The stage lists the whole sequence, songs already played included, and marks where we are.
                    var ids = Enumerable.Range(0, 5).Select(i => liveStore.AddTrack(new WBTunes.Core.Track { Title = $"Sequence {i}", Artist = "Sequence artist", TrackNumber = i, TrackCount = i == 4 ? 0 : 12, DiscNumber = i == 1 ? 2 : 1, DiscCount = i == 1 ? 3 : 1, DurationMs = 60000, Location = System.IO.Path.Combine(App.DataDirectory, $"sequence-{i}.mp3") })).ToArray();
                    windowType.GetField("queue", stageFlags)!.SetValue(window, ids.Select(id => new WBTunes.Core.QueueEntry(id, null)).ToArray());
                    windowType.GetField("queueIndex", stageFlags)!.SetValue(window, 2);
                    var refreshStageQueue = windowType.GetMethod("RefreshNowPlayingQueue", stageFlags)!;
                    refreshStageQueue.Invoke(window, null);
                    var rows = stage.QueueEntries; var firstRows = rows;
                    if (rows.Count != 5 || stage.QueueHeading != "Song 3 of 5" || !rows[2].IsCurrent || rows.Count(x => x.IsCurrent) != 1) throw new Exception("Now Playing does not show the whole sequence and where we are in it: " + stage.QueueHeading);
                    for (var wait = 0; wait < 60 && rows[0].Title != "Sequence 0"; wait++) await Task.Delay(50);
                    if (rows[0].Title != "Sequence 0" || rows[4].Title != "Sequence 4" || rows[4].Duration != "1:00" || rows[0].Number != "1") throw new Exception("The sequence's rows did not fill in: " + rows[0]);
                    if (rows[0].AlbumPosition != "" || rows[3].AlbumPosition != "3 of 12" || rows[4].AlbumPosition != "Track 4" || rows[1].AlbumPosition != "Disc 2, Track 1 of 12" || !rows[3].ToString().Contains("track 3 of 12") || !rows[1].ToString().Contains("disc 2, track 1 of 12")) throw new Exception($"The sequence's rows did not say where each song sits on its album: '{rows[0].AlbumPosition}', '{rows[3].AlbumPosition}', '{rows[4].AlbumPosition}'");
                    window.UpdateLayout();
                    var positionTexts = Descendants(stage).OfType<TextBlock>().Where(text => text.Name == "AlbumPosition").ToArray();
                    if (!positionTexts.Any(text => text.Text == "3 of 12" && text.Visibility == Visibility.Visible) || positionTexts.Any(text => text.Text == "" && text.Visibility == Visibility.Visible)) throw new Exception("The album position is not shown under the song, or an empty one still takes up room");
                    windowType.GetField("queueIndex", stageFlags)!.SetValue(window, 4); refreshStageQueue.Invoke(window, null);
                    if (!ReferenceEquals(stage.QueueEntries, firstRows) || !rows[4].IsCurrent || rows[2].IsCurrent || stage.QueueHeading != "Song 5 of 5") throw new Exception("Moving on a song should only move the marker");
                    await CheckLargeQueue(window, stage, ids[0]);
                    windowType.GetField("queue", stageFlags)!.SetValue(window, Array.Empty<WBTunes.Core.QueueEntry>()); windowType.GetField("queueIndex", stageFlags)!.SetValue(window, -1); refreshStageQueue.Invoke(window, null);
                    Console.WriteLine("PASS Now Playing lists the whole sequence and marks the current song");
                }
                if (stage.Waveform.ActualWidth < 400 || Descendants(stage).OfType<TextBlock>().First(text => text.Text == "Stage check").ActualWidth < 200) throw new Exception("Now Playing does not fit the smallest window");
                stage.Waveform.ShowPlayback(30, 200);
                if (stage.Waveform.IsScrubbing || stage.Waveform.Value != 30) throw new Exception("Following playback was mistaken for the listener seeking");
                stage.Waveform.ShowPlayback(5, 10);
                if (stage.Waveform.IsScrubbing || stage.Waveform.Value != 5 || stage.Waveform.Maximum != 10) throw new Exception("A shorter song left the waveform in the wrong state");
                PressStageKey(window, Key.Escape);
                if (stage.IsOpen) throw new Exception("Esc did not close Now Playing");
                openStage.Invoke(window, null);
                currentField.SetValue(window, null); setArtwork.Invoke(window, new object?[] { null, null });
                if (stage.IsOpen || stageButton.IsEnabled) throw new Exception("Now Playing stayed open after playback ended");
                window.Width = stageWidth; window.Height = stageHeight;
                Console.WriteLine("PASS Now Playing opens with F11, fits the smallest window, and closes with Esc or when playback ends");
                var sectionNavigation = (ListBox)window.FindName("LibraryNavigation");
                var booksSection = (ListBoxItem)window.FindName("AudiobooksSection"); var memosSection = (ListBoxItem)window.FindName("VoiceMemosSection");
                ListBoxItem NavItem(string tag) => sectionNavigation.Items.OfType<ListBoxItem>().First(x => Equals(x.Tag, tag));
                NavItem("Songs").IsSelected = true; await Task.Delay(600);
                if (memosSection.Visibility == Visibility.Visible) throw new Exception("Voice Memos showed in the sidebar for a library without memos");
                liveStore.AddTrack(new WBTunes.Core.Track { Title = "Section chapter", Album = "Section book", Location = System.IO.Path.Combine(App.DataDirectory, "section-chapter.m4b") });
                liveStore.AddTrack(new WBTunes.Core.Track { Title = "Section song", Album = "Section album", Location = System.IO.Path.Combine(App.DataDirectory, "section-song.mp3") });
                for (int i = 0; i < 20; i++)
                    liveStore.AddTrack(new WBTunes.Core.Track { Title = $"Browse {i}", Album = $"Browse {i}", Location = System.IO.Path.Combine(App.DataDirectory, $"browse-{i}.mp3") });
                for (int i = 0; i < 48; i++)
                    liveStore.AddTrack(new WBTunes.Core.Track { Title = $"Song {i}", Album = "Browse discs", Artist = "Band", DiscNumber = i / 24 + 1, TrackNumber = i % 24 + 1,
                        DurationMs = 125000, Location = System.IO.Path.Combine(App.DataDirectory, $"disc-{i}.mp3") });
                await (Task)windowType.GetMethod("RefreshAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!; await Task.Delay(600);
                if (booksSection.Visibility != Visibility.Visible) throw new Exception("Audiobooks did not appear in the sidebar once the library had one");
                string[] Titles() => grid.Items.OfType<MainWindow.TrackRow>().Select(x => x.Title).ToArray();
                if (Titles().Contains("Section chapter") || !Titles().Contains("Section song")) throw new Exception("Songs did not show music only: " + string.Join(", ", Titles()));
                booksSection.IsSelected = true; await Task.Delay(800);
                if (!Titles().SequenceEqual(new[] { "Section chapter" }) || ((TextBlock)window.FindName("ViewTitle")).Text != "Audiobooks") throw new Exception("Audiobooks did not show only the audiobook: " + string.Join(", ", Titles()));
                NavItem("Songs").IsSelected = true; await Task.Delay(800);
                if (Titles().Contains("Section chapter") || !Titles().Contains("Section song")) throw new Exception("Returning to Songs did not show music again");
                Console.WriteLine("PASS Audiobooks get their own sidebar section, and Songs leaves them out");
                await SidebarChecks.RunAsync(window);
                NavItem("Albums").IsSelected = true;
                await Task.Delay(250);
                var galleryHeader = (ContentControl)window.FindName("VisualHeaderHost");
                var albumBack = Descendants(galleryHeader).OfType<Button>().Single(b => Equals(b.Content, "← Back"));
                var galleryScroll = Descendants(visualHost).OfType<ScrollViewer>().First(v => v.IsVisible && v.Content is StackPanel);
                await CheckAlbumSelection((VisualAlbumsWindow)visualHost.Content, galleryHeader, galleryScroll);
                galleryScroll.ScrollToVerticalOffset(320);
                await Task.Delay(150);
                var beforeAlbum = galleryScroll.VerticalOffset;
                if (beforeAlbum <= 0 || albumBack.IsVisible) throw new Exception("Expected a scrolled album grid without Back");
                var gridAlbum = Descendants(galleryScroll).OfType<Button>().First(b => b.Tag is LibraryStore.VisualAlbum { Album: "Browse discs" });
                gridAlbum.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(200);
                if (!albumBack.IsVisible || galleryScroll.VerticalOffset != 0) throw new Exception("Album should open at the top with Back in the header");
                var detailList = Descendants(galleryScroll).OfType<ListBox>().Single();
                detailList.Width = 950;
                window.UpdateLayout();
                var firstSong = (ListBoxItem)detailList.Items[0];
                var discTwo = (ListBoxItem)detailList.Items[24];
                var secondStart = discTwo.TranslatePoint(new Point(), firstSong);
                if (secondStart.X < 400 || Math.Abs(secondStart.Y) > 1 ||
                    !Descendants(discTwo).OfType<TextBlock>().Select(t => t.Text).Contains("Disc 2"))
                    throw new Exception("The second disc should start in the next column with a disc label");
                firstSong.IsSelected = discTwo.IsSelected = true;
                detailList.Width = 500;
                window.UpdateLayout();
                if (discTwo.TranslatePoint(new Point(), firstSong).Y < 800 || detailList.SelectedItems.Count != 2)
                    throw new Exception("Track list did not reflow to one column with selection intact");
                void WheelOverSong(int delta) => firstSong.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                    { RoutedEvent = Mouse.PreviewMouseWheelEvent });
                WheelOverSong(-120);
                await Task.Delay(120);
                if (galleryScroll.VerticalOffset <= 0 || !albumBack.IsVisible) throw new Exception("Wheel over a song did not scroll the album page");
                WheelOverSong(120);
                await Task.Delay(120);
                if (galleryScroll.VerticalOffset > 1) throw new Exception("Wheel up did not return to the album header");
                Console.WriteLine("PASS Album tracks reflow in disc order, retain selection and forward wheel scrolling");
                albumBack.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(250);
                if (albumBack.IsVisible || Math.Abs(galleryScroll.VerticalOffset - beforeAlbum) > 1)
                    throw new Exception($"Back lost the album grid position: {beforeAlbum} to {galleryScroll.VerticalOffset}");
                Console.WriteLine("PASS Album Back restores the scrolled grid");
                var spectrumButton = (RadioButton)window.FindName("SpectrumViewButton");
                spectrumButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(650);
                window.UpdateLayout();
                var spectrum = Descendants(visualHost).OfType<SpectrumView>().Single();
                if (spectrumButton.IsChecked != true || !spectrum.IsVisible || spectrum.Wall.Children.Count == 0)
                    throw new Exception("Spectrum did not open from Albums: " + spectrum.Status.Text);
                var albumTile = (Button)spectrum.Wall.Children[0];
                var spectrumGallery = (VisualAlbumsWindow)visualHost.Content;
                var visibleTiles = spectrum.VisibleCards.Take(2).ToArray();
                foreach (var tile in visibleTiles) spectrumGallery.SelectAlbum((LibraryStore.VisualAlbum)tile.Tag, ModifierKeys.Control);
                if (visibleTiles.Length != 2 || !visibleTiles.All(Selector.GetIsSelected) ||
                    (await spectrumGallery.FocusedTracksAsync())?.Count != visibleTiles.Sum(t => ((LibraryStore.VisualAlbum)t.Tag).TrackCount))
                    throw new Exception("Spectrum did not select the two albums");
                Descendants(galleryHeader).OfType<Button>().Single(b => Equals(b.Content, "Clear (2)")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                albumTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(250);
                if (spectrum.IsVisible) throw new Exception("Opening a Spectrum tile did not show album details");
                if (!albumBack.IsVisible) throw new Exception("Spectrum album has no Back button");
                albumBack.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(300);
                if (!spectrum.IsVisible || spectrum.Wall.Children.Count == 0) throw new Exception("Back did not return to Spectrum");
                albumsView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(200);
                if (spectrum.IsVisible || spectrumButton.IsChecked == true) throw new Exception("Grid did not close Spectrum");
                Console.WriteLine("PASS Albums switches to Spectrum, opens a cover and returns to Spectrum or Grid");
                var closing = new TaskCompletionSource();
                await ConvertChecks.RunAsync(window);
                await MenuCommandChecks.RunAsync(window);
                await BrowserMenuChecks.RunAsync(window);
                await UpdateWindowChecks.RunAsync(window);
                window.Closing += (_, _) => closing.TrySetResult();
                quit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await closing.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Console.WriteLine("PASS File > Quit starts normal window shutdown");
                exitCode = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { if (exitCode != 0) window.Close(); }
        };
        application.Run(window);
        return exitCode;
    }
    static byte[] SolidPng(byte red, byte green, byte blue, int width = 32, int height = 32)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = blue; pixels[i + 1] = green; pixels[i + 2] = red; pixels[i + 3] = 255; }
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
        using var stream = new System.IO.MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }

    static void CheckAlbumIdentities()
    {
        var store = new LibraryStore(System.IO.Path.Combine(App.DataDirectory, "multi-album.db"));
        void Add(string artist, int track, bool compilation = false, string genre = "Pop") =>
            store.AddTrack(new WBTunes.Core.Track { Album = "Hits", Artist = artist, TrackNumber = track,
                Compilation = compilation, Genre = genre, Title = $"{artist} {track}", Location = $"{artist}-{track}.mp3" });
        Add("First", 2); Add("Second", 1); Add("First", 1); Add("Third", 1, true); Add("First", 3, genre: "Jazz");
        var songs = store.QueryAlbumSelection(new TrackQuery { Genres = ["Pop"] }, true,
            [new("Hits", "Compilations", true, "", "", 1), new("Hits", "First", false, "", "", 2)]);
        if (!songs.Select(s => s.Title).SequenceEqual(["Third 1", "First 1", "First 2"]))
            throw new Exception("Album selection leaked another owner or ignored filters or track order");
        Console.WriteLine("PASS Album selection respects filters, compilations and same-titled albums");
    }

    static async Task CheckAlbumSelection(VisualAlbumsWindow gallery, ContentControl header, ScrollViewer scroll)
    {
        var select = Descendants(header).OfType<Button>().Single(b => Equals(b.Content, "Select"));
        var cards = Descendants(scroll).OfType<Button>().Where(b => b.Tag is LibraryStore.VisualAlbum).ToArray();
        var albums = cards.Select(c => (LibraryStore.VisualAlbum)c.Tag).ToArray();
        select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var i in new[] { 3, 1 }) cards[i].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!Equals(select.Content, "Done (2)") || !Selector.GetIsSelected(cards[1]) || !Selector.GetIsSelected(cards[3]))
            throw new Exception("Select mode did not mark both albums");
        scroll.UpdateLayout();
        if (cards[1].Template.FindName("SelectedMark", cards[1]) is not Border { IsVisible: true })
            throw new Exception("Selected album has no checkmark");
        var opening = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
            BindingFlags.NonPublic | BindingFlags.Instance, null, [cards[1], true], null)!;
        cards[1].RaiseEvent(opening);
        var menu = cards[1].ContextMenu!;
        if (!Equals(((MenuItem)menu.Items[0]).Header, "2 albums selected") ||
            !menu.Items.OfType<MenuItem>().Any(i => i.Header is TextBlock { Text: "Find Missing Artwork…" }))
            throw new Exception("Selected albums do not offer a shared artwork action");
        if (!menu.Items.OfType<MenuItem>().Any(i => i.Header is TextBlock { Text: "Clean Up Album Folders…" }))
            throw new Exception("Selected albums cannot be cleaned up together");
        var songs = await gallery.FocusedTracksAsync();
        if (songs == null || songs.Count != albums[1].TrackCount + albums[3].TrackCount ||
            songs[0].Album != albums[1].Album || songs[^1].Album != albums[3].Album)
            throw new Exception("Album commands did not resolve the selected songs in gallery order");
        gallery.SelectAlbum(albums[4], ModifierKeys.Shift);
        if (!cards.Where(Selector.GetIsSelected).SequenceEqual(cards.Skip(1).Take(4)))
            throw new Exception("Shift did not select the inclusive range");
        gallery.SelectAlbum(albums[2], ModifierKeys.Control);
        if (Selector.GetIsSelected(cards[2]) || cards.Count(Selector.GetIsSelected) != 3)
            throw new Exception("Ctrl did not toggle just one album");
        select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (cards.Any(Selector.GetIsSelected) || !Equals(select.Content, "Select"))
            throw new Exception("Done did not clear the selection");
        Console.WriteLine("PASS Multiple album selection, Ctrl toggles, Shift ranges and gallery order");
    }

    static async Task CheckCoverSearch()
    {
        var preview = SolidPng(50, 100, 150);
        var calls = new List<string>();
        Task<byte[]> Fetch(string url, CancellationToken token)
        {
            calls.Add(Uri.UnescapeDataString(url));
            if (url.StartsWith("https://musicbrainz.org/"))
                throw new System.Net.Http.HttpRequestException("503", null, System.Net.HttpStatusCode.ServiceUnavailable);
            if (url.StartsWith("https://itunes.apple.com/"))
                return Task.FromResult(System.Text.Encoding.UTF8.GetBytes("""
                    {"results":[
                        {"collectionName":"Episodes 1-4","artistName":"Kevin Kiner","trackCount":14,"artworkUrl100":"https://is1.mzstatic.com/a/100x100bb.jpg"},
                        {"collectionName":"Episodes 5-8","artistName":"Kevin Kiner","trackCount":14,"artworkUrl100":"https://is1.mzstatic.com/b/100x100bb.jpg"}
                    ]}
                    """));
            return Task.FromResult(preview);
        }
        var result = await CoverSearch.FindAsync("Star Wars: The Clone Wars - Series 7", "Kiner, Kevin", CancellationToken.None, Fetch);
        if (calls.Count != 3 || !calls[0].Contains("Kevin Kiner") || !calls[1].Contains("Star Wars The Clone Wars Season 7 Kevin Kiner") ||
            calls[2] != "https://is1.mzstatic.com/a/800x800bb.jpg" || result.Choices.Length != 2 ||
            !result.Choices[1].Caption.Contains("Episodes 5-8") || !result.Image.SequenceEqual(preview))
            throw new Exception("Artwork fallback lost soundtrack matches or fetched unrequested previews");
        calls.Clear();
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try
        {
            await CoverSearch.FindAsync("Canceled", "", canceled.Token, Fetch);
            throw new Exception("Canceled artwork search completed");
        }
        catch (OperationCanceledException) when (calls.Count == 0) { }
        Console.WriteLine("PASS Artwork search recovers from 503, normalizes soundtrack queries and preserves alternate previews");
    }

    static async Task CheckSpectrum()
    {
        var path = System.IO.Path.Combine(App.DataDirectory, "spectrum-test");
        var cache = new SpectrumCache(path);
        var token = CancellationToken.None;
        var files = Enumerable.Range(0, 128).Select(i => $"cover-{i}").ToArray();
        byte[][] samples = [SolidPng(255,0,0), SolidPng(0,255,0), SolidPng(0,0,255), SolidPng(120,120,120)];
        cache.Colors(token);
        using var pause = new CancellationTokenSource();
        try { await Task.Run(() => cache.ScanAsync(files, () => false, _ => pause.Cancel(), pause.Token, _ => samples[0])); }
        catch (OperationCanceledException) { }
        var partial = cache.Colors(token);
        if (partial.Count == 0 || partial.Count == files.Length) throw new Exception("Scan did not pause between batches");
        var pending = files.Where(f => !partial.ContainsKey(f)).ToArray();
        await Task.Run(() => cache.ScanAsync(pending, () => false, _ => { }, token, f => samples[int.Parse(f[6..]) % 4]));
        cache = new SpectrumCache(path);
        var saved = cache.Colors(token);
        if (saved.Count != files.Length || saved[files[16]] != 0 || Math.Abs(saved[files[17]] - 120) > .01 ||
            Math.Abs(saved[files[18]] - 240) > .01 || saved[files[19]] < 360 || cache.Thumbnail(files[0], 96)?.PixelWidth != 96)
            throw new Exception("Spectrum colors or thumbnails did not survive reopening");
        var albums = Enumerable.Range(0, 30000).Select(i => new LibraryStore.VisualAlbum($"Album {i}", "Artist", false, files[i % files.Length], "", 10)).ToArray();
        var view = new SpectrumView(cache, (_, _) => { }, _ => Task.CompletedTask, () => false);
        var host = new Window { Content = view, Width = 960, Height = 560, ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        host.Show();
        try
        {
            await view.ShowAsync(albums, token);
            host.UpdateLayout();
            await Task.Delay(350);
            if (view.Wall.Children.Count is 0 or > 100 || !Descendants(view).OfType<Image>().Any(i => i.Source != null))
                throw new Exception($"Spectrum viewport failed: {view.Status.Text}, {view.Wall.Children.Count} tiles");
            view.Palette.Value = 240;
            host.UpdateLayout();
            await Task.Delay(100);
            if (view.Scroll.VerticalOffset <= 0) throw new Exception("Color jump did not scroll");
            view.Zoom.Value = 208;
            host.UpdateLayout();
            await Task.Delay(100);
            if (view.Scroll.VerticalOffset <= 0 || view.Wall.Children.Count > 50) throw new Exception("Zoom lost the current color");
            if (cache.Colors(token).Values.Any(c => c >= SpectrumCache.Missing)) throw new Exception("Reopening re-read fake source files");
            if (view.RefreshMissing.IsVisible) throw new Exception("Refresh missing artwork was offered on a complete wall");

            await cache.ScanAsync(["empty", "offline", "filtered-out"], () => false, _ => { }, token,
                file => file == "offline" ? throw new System.IO.IOException() : null);
            var mixed = albums.Concat(new[]
            {
                albums[0] with { Album = "Empty", ArtworkPath = "empty" },
                albums[0] with { Album = "Offline", ArtworkPath = "offline" },
                albums[0] with { Album = "No file", ArtworkPath = "" }
            }).ToArray();
            await view.ShowAsync(mixed, token);
            if (!view.RefreshMissing.IsVisible || !view.Retry.IsVisible) throw new Exception("Missing Spectrum refresh choices");
            var reload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            view.Reload += () => reload.TrySetResult();
            view.RefreshMissing.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await reload.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var retained = cache.Colors(token);
            if (retained.Count != files.Length + 1 || !retained.ContainsKey("filtered-out") ||
                files.Any(f => !retained.TryGetValue(f, out var color) || color != saved[f]))
                throw new Exception("Refreshing missing artwork touched a working or filtered-out cover");
            await cache.ScanAsync(["empty", "offline"], () => false, _ => { }, token, _ => samples[1]);
            await view.ShowAsync(mixed, token);
            if (view.RefreshMissing.IsVisible || view.Retry.IsVisible || cache.Thumbnail("offline", 96) == null || cache.Thumbnail("empty", 96) == null)
                throw new Exception("Recovered covers or pathless albums were offered for another refresh");
            await cache.InvalidateAsync(["empty", "offline", "filtered-out"]);
            Console.WriteLine("PASS Spectrum refresh targets only missing and unreadable covers across the filtered wall");
        }
        finally { view.Stop(); host.Close(); }
        await cache.InvalidateAsync([files[1]]);
        var remaining = cache.Colors(token);
        if (remaining.Count != 127 || remaining.ContainsKey(files[1])) throw new Exception("Wrong Spectrum invalidation");
        Console.WriteLine("PASS Spectrum resumes, caches thumbnails, jumps and zooms across 30,000 albums, and invalidates one cover");
    }

    /// <summary>The DLNA server's covers and icons are made with WPF's encoders: a cover fits within the size asked for, keeps its shape and is a JPEG.</summary>
    private static void CheckDlnaImages()
    {
        var resize = typeof(MainWindow).GetMethod("ResizeDlnaArtwork", BindingFlags.Static | BindingFlags.NonPublic)!;
        var source = new System.Windows.Media.Imaging.WriteableBitmap(900, 450, 96, 96, PixelFormats.Bgra32, null);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
        using var original = new System.IO.MemoryStream(); png.Save(original);
        foreach (var size in new[] { 160, 600 })
        {
            var jpeg = (byte[]?)resize.Invoke(null, new object[] { original.ToArray(), size }) ?? throw new Exception("A DLNA cover could not be resized");
            var decoded = System.Windows.Media.Imaging.BitmapDecoder.Create(new System.IO.MemoryStream(jpeg), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            if (decoded is not System.Windows.Media.Imaging.JpegBitmapDecoder || decoded.Frames[0].PixelWidth != size || decoded.Frames[0].PixelHeight != size / 2)
                throw new Exception($"A DLNA cover at {size} px came out {decoded.Frames[0].PixelWidth}×{decoded.Frames[0].PixelHeight} {decoded.GetType().Name}");
        }
        if (resize.Invoke(null, new object[] { new byte[] { 1, 2, 3 }, 160 }) != null) throw new Exception("An unreadable DLNA cover should give no image");
        var icons = (IReadOnlyList<WBTunes.Audio.Dlna.DlnaIcon>)typeof(MainWindow).GetMethod("DlnaIcons", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;
        if (icons.Count != 4 || icons.Any(icon => icon.Data.Length == 0) || !icons.Any(icon => icon.Size == 120 && icon.MimeType == "image/png"))
            throw new Exception($"The DLNA icons weren't made: {icons.Count}");
        Console.WriteLine("PASS DLNA covers are resized to JPEG within each size, keeping their shape, and the app icon is offered at 48 and 120 px");
    }

    // Help reads the README and FAQ built into WBTunes: every topic must draw, and the anchors the Help menu and links use must find one.
    private static void CheckHelpWindow(Window owner)
    {
        var assembly = typeof(MainWindow).Assembly;
        var content = assembly.GetType("WBTunes.Desktop.HelpContent", throwOnError: true)!;
        var topics = ((System.Collections.IEnumerable)content.GetProperty("Topics")!.GetValue(null)!).Cast<object>().ToArray();
        string Prop(object topic, string name) => (string)topic.GetType().GetProperty(name)!.GetValue(topic)!;
        var groups = topics.Select(t => Prop(t, "Group")).Distinct().ToArray();
        if (topics.Length < 15 || !groups.SequenceEqual(new[] { "Start here", "Questions", "Using WBTunes", "Reference" }))
            throw new Exception($"Help topics are missing: {topics.Length} in {string.Join(", ", groups)}");
        if (Prop(topics[0], "Title") != "Get started" || topics.Any(t => Prop(t, "Title") is "Build and checks" or "License"))
            throw new Exception("Help topics start in the wrong place or include the build notes");
        var help = (Window)Activator.CreateInstance(assembly.GetType("WBTunes.Desktop.HelpWindow", throwOnError: true)!, owner)!;
        help.ShowActivated = false; help.Opacity = 0; help.ShowInTaskbar = false; help.Show(); help.UpdateLayout();
        try
        {
            var list = Descendants(help).OfType<ListBox>().Single();
            var viewer = Descendants(help).OfType<FlowDocumentScrollViewer>().Single();
            foreach (var topic in topics)
            {
                list.SelectedItem = topic;
                if (viewer.Document is not { } doc || doc.Blocks.Count < 2) throw new Exception($"Help topic '{Prop(topic, "Title")}' drew nothing");
            }
            var show = help.GetType().GetMethod("ShowTopic")!;
            foreach (var anchor in new[] { "faq", "keyboard-shortcuts", "get-started", "dlna-media-server", "how-do-i-update-wbtunes", "floating-search" })
                if (!(bool)show.Invoke(help, [anchor])!) throw new Exception($"Help has no topic for #{anchor}");
            var search = Descendants(help).OfType<TextBox>().Single();
            search.Text = "tailscale funnel";
            if (list.Items.Count == 0 || list.Items.Count >= topics.Length) throw new Exception($"Help search didn't narrow the topics: {list.Items.Count}");
            search.Text = "zzzz nothing matches this";
            if (list.Items.Count != 0) throw new Exception("Help search kept topics that don't match");
        }
        finally { help.Close(); }
        Console.WriteLine($"PASS Help shows {topics.Length} topics from the README and FAQ, finds topics by anchor, and narrows them by search");
    }

    private static void CheckLegacyInstallation()
    {
        var root = System.IO.Directory.CreateTempSubdirectory("WBTunes-links-").FullName;
        try
        {
            string At(string name) => System.IO.Path.Combine(root, name);
            var old = System.IO.Directory.CreateDirectory(At("old")).FullName;
            var installed = System.IO.Directory.CreateDirectory(At("installed")).FullName;
            var prior = System.IO.Path.Combine(old, "WBTunes.exe");
            var current = System.IO.Path.Combine(installed, "WBTunes.exe");
            var binary = typeof(MainWindow).Assembly.Location;
            System.IO.File.Copy(binary, prior);
            System.IO.File.Copy(binary, current);
            foreach (var name in new[] { "WBTunes.dll", "WBTunes.Core.dll", "VERSION.txt" })
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(old, name), "");
                System.IO.File.WriteAllText(System.IO.Path.Combine(installed, name), "");
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(old, "coreclr.dll"), "");
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
            void Shortcut(string name, string target, string arguments = "")
            {
                dynamic link = shell.CreateShortcut(At(name));
                link.TargetPath = target;
                link.Arguments = arguments;
                link.WorkingDirectory = old;
                link.Save();
            }
            var migrate = typeof(MainWindow).Assembly.GetType("WBTunes.Desktop.LegacyInstallation")!
                .GetMethod("Migrate", BindingFlags.Static | BindingFlags.NonPublic)!;
            void Repair() => migrate.Invoke(null, new object[] { old, current, At("backup"), At("common.lnk"), At("menu.lnk"), At("desktop.lnk"), At("pin.lnk") });
            Shortcut("common.lnk", current);
            Shortcut("menu.lnk", prior);
            Shortcut("pin.lnk", prior);
            Shortcut("desktop.lnk", prior, "--data custom");
            Repair();
            dynamic pin = shell.CreateShortcut(At("pin.lnk"));
            if (System.IO.File.Exists(At("menu.lnk")) || pin.TargetPath != current || pin.WorkingDirectory != installed ||
                shell.CreateShortcut(At("desktop.lnk")).TargetPath != prior || !System.IO.File.Exists(prior))
                throw new Exception("The old shortcuts were not repaired safely");
            var personal = System.IO.Path.Combine(old, "library.db");
            System.IO.File.WriteAllText(personal, "keep");
            Shortcut("desktop.lnk", prior);
            Repair();
            if (System.IO.File.ReadAllText(personal) != "keep") throw new Exception("Personal files moved during migration");
            System.IO.File.Delete(personal);
            Shortcut("pin.lnk", prior);
            Repair();
            if (System.IO.Directory.Exists(old) || !System.IO.Directory.EnumerateFiles(At("backup"), "WBTunes.exe", System.IO.SearchOption.AllDirectories).Any())
                throw new Exception("The portable copy was not moved to a recoverable backup");
            Console.WriteLine("PASS Setup repairs legacy shortcuts and only archives a recognized portable copy");
        }
        finally { System.IO.Directory.Delete(root, true); }
    }

    private static void CheckUpdateParsing()
    {
        if (!UpdateService.IsNewer("2026.11.07.10", "2026.11.07.09") || UpdateService.IsNewer("2026.11.07.01", "2026.11.07.02") || UpdateService.IsNewer("2026.11.07.02", "2026.11.07.02"))
            throw new Exception("Update version comparison is wrong");
        // Releases up to 2026.12.28.01 padded the daily number, and a version may have none.
        foreach (var (older, newer) in new[] { ("2026.12.28.01", "2026.12.29.1"), ("2026.12.28.01", "2026.12.28.2"), ("2026.12.29.9", "2026.12.29.10"), ("2026.12.29.09", "2026.12.29.10"), ("2026.12.29", "2026.12.29.1") })
            if (!UpdateService.IsNewer(newer, older) || UpdateService.IsNewer(older, newer)) throw new Exception($"{newer} isn't newer than {older}");
        if (UpdateService.IsNewer("2026.12.29.1", "2026.12.29.01") || UpdateService.IsNewer("2026.12.29.01", "2026.12.29.1")) throw new Exception("A padded daily number makes a different version");
        const string release = """
            {"tag_name":"v2026.11.08.01","name":"WBTunes 2026.11.08.01","draft":false,"prerelease":false,"html_url":"https://example.invalid/r",
             "assets":[{"name":"WBTunes-2026.11.08.01-win-x64.zip","url":"https://example.invalid/zip","size":2},
                       {"name":"WBTunes-2026.11.08.01-Setup.exe","url":"https://example.invalid/setup","size":5,"digest":"sha256:ABCDEF"}]}
            """;
        var update = UpdateService.ParseLatestRelease(release, "2026.11.07.02");
        if (update is not { Version: "2026.11.08.01", AssetApiUrl: "https://example.invalid/setup", Sha256: "abcdef", Size: 5 })
            throw new Exception($"Newer release was not offered as an update: {update}");
        if (UpdateService.ParseLatestRelease(release.Replace("2026.11.08.01", "2026.12.29.1"), "2026.12.28.01") is not { Version: "2026.12.29.1", AssetName: "WBTunes-2026.12.29.1-Setup.exe", AssetApiUrl: "https://example.invalid/setup" })
            throw new Exception("A release with an unpadded daily number was not offered to a padded version");
        if (UpdateService.ParseLatestRelease(release, "2026.11.08.01") != null) throw new Exception("The installed release was offered as an update");
        if (UpdateService.ParseLatestRelease(release.Replace("\"prerelease\":false", "\"prerelease\":true"), "2026.11.07.02") != null) throw new Exception("A prerelease was offered as an update");
        if (UpdateService.ParseLatestRelease(release.Replace("-Setup.exe", "-Other.exe"), "2026.11.07.02") != null) throw new Exception("A release without an installer was offered as an update");
    }
    private static async Task CheckLargeQueue(MainWindow window, NowPlayingStage stage, long trackId)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var source = Enumerable.Repeat(new QueueEntry(trackId, null), 321464).ToArray();
        typeof(MainWindow).GetField("queueIndex", flags)!.SetValue(window, 300000);
        typeof(MainWindow).GetField("queue", flags)!.SetValue(window, source);
        var refresh = typeof(MainWindow).GetMethod("RefreshNowPlayingQueue", flags)!;
        var start = GC.GetAllocatedBytesForCurrentThread();
        refresh.Invoke(window, null);
        if (GC.GetAllocatedBytesForCurrentThread() - start > 1024 * 1024)
            throw new Exception("Refreshing the queue allocated more than 1 MiB before layout");
        var rows = stage.QueueEntries;
        if (rows.Count != source.Length || !rows[300000].IsCurrent || rows[299999].IsCurrent ||
            !ReferenceEquals(rows[300000], rows[300000]) || ((System.Collections.IList)rows).IndexOf(rows[299999]) != 299999)
            throw new Exception("Repeated tracks lost their position in the queue");
        await Task.Delay(500);
        var list = Descendants(stage).OfType<ListBox>().Single();
        var scroller = Descendants(list).OfType<ScrollViewer>().First();
        var jump = Descendants(stage).OfType<Button>().Single(b => Equals(b.Content, "Show current"));
        scroller.ScrollToTop();
        for (int i = 0; i < 40 && !jump.IsVisible; i++) await Task.Delay(50);
        if (!jump.IsVisible) throw new Exception("Cannot return to the current song after scrolling away");
        jump.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 40 && jump.IsVisible; i++) await Task.Delay(50);
        if (jump.IsVisible || scroller.VerticalOffset > 300000 || scroller.VerticalOffset + scroller.ViewportHeight <= 300000)
            throw new Exception("Show current did not bring the playing row back into view");
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
    [System.Runtime.InteropServices.DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium);
    private static bool IsRealLibrary(string folder, string realLibrary) =>
        (System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder)) + @"\").StartsWith(System.IO.Path.GetFullPath(realLibrary) + @"\", StringComparison.OrdinalIgnoreCase);
    private static int RunIsolated()
    {
        var arguments = Environment.GetCommandLineArgs().Skip(1).ToArray();
        var result = RunIsolated(arguments);
        // A main window that couldn't read its settings needs a process of its own.
        return result != 0 || arguments.Length > 0 ? result : RunIsolated([LockedSettingsChecks.Argument]);
    }
    private static int RunIsolated(string[] arguments)
    {
        var dataDirectory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "WBTunes.DesktopChecks-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dataDirectory);
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            start.ArgumentList.Add("--data"); start.ArgumentList.Add(dataDirectory);
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var child = System.Diagnostics.Process.Start(start)!;
            child.WaitForExit();
            return child.ExitCode;
        }
        finally
        {
            try { System.IO.Directory.Delete(dataDirectory, true); }
            catch (Exception error) { Console.Error.WriteLine($"Could not remove disposable library {dataDirectory}: {error.Message}"); }
        }
    }
}
