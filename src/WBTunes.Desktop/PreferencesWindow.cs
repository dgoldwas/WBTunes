using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using WBTunes.Audio;
using WBTunes.Audio.Dlna;

namespace WBTunes.Desktop;

internal sealed class PreferencesWindow : Window
{
    readonly MainWindow.Settings settings;
    readonly string dataDirectory;
    readonly TextBox libraryName = new();
    readonly CheckBox useAlbumArtists = new() { Content = "Use album artist for browsing and sorting" };
    readonly CheckBox floatingSearch = new() { Content = "Use floating search" };
    readonly ComboBox outputDevice = new();
    readonly Slider volume = new() { Minimum = 0, Maximum = 1, TickFrequency = .05, IsSnapToTickEnabled = false, Width = 260 };
    readonly CheckBox manageImports = new() { Content = "Copy imported audio into the managed music folder" };
    readonly TextBox mediaRoot = new();
    readonly Slider scrollRows = new() { Minimum = 1, Maximum = 12, TickFrequency = 1, IsSnapToTickEnabled = true, Width = 220, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock scrollRowsLabel = new() { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox dlnaEnabled = new() { Content = "Share this library with media players on this network (DLNA)" };
    readonly TextBox dlnaName = new() { Margin = new Thickness(0, 4, 0, 0) };
    readonly TextBlock dlnaState = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBlock dlnaDevices = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    readonly Func<DlnaStatus?> dlnaStatus;

    public PreferencesWindow(Window owner, MainWindow.Settings settings, IReadOnlyList<AudioOutputDevice> outputs, string dataDirectory, Func<DlnaStatus?> dlnaStatus)
    {
        Owner = owner; this.settings = settings; this.dataDirectory = dataDirectory; this.dlnaStatus = dlnaStatus;
        Title = "Preferences"; Width = 840; Height = 600; MinWidth = 760; MinHeight = 520; WindowStartupLocation = WindowStartupLocation.CenterOwner; WindowPlacement.Remember(this, "Preferences");
        ResizeMode = ResizeMode.CanResize;
        libraryName.Text = string.IsNullOrWhiteSpace(settings.LibraryName) ? MainWindow.Settings.DefaultLibraryName : settings.LibraryName;
        useAlbumArtists.IsChecked = settings.UseAlbumArtists;
        floatingSearch.IsChecked = settings.FloatingSearch;
        void ShowScrollRows() => scrollRowsLabel.Text = $"{(int)scrollRows.Value} {((int)scrollRows.Value == 1 ? "row" : "rows")} per notch";
        scrollRows.Value = Math.Clamp(settings.ScrollRows, 1, 12); ShowScrollRows(); scrollRows.ValueChanged += (_, _) => ShowScrollRows();
        outputDevice.ItemsSource = new[] { new DeviceOption(-1, "System default") }.Concat(outputs.Select(d => new DeviceOption(d.Number, d.Name))).ToList();
        outputDevice.DisplayMemberPath = "Name"; outputDevice.SelectedValuePath = "Number"; outputDevice.SelectedValue = settings.OutputDeviceNumber;
        if (outputDevice.SelectedIndex < 0 && outputDevice.Items.Count > 0) outputDevice.SelectedIndex = 0;
        volume.Value = Math.Clamp(settings.Volume, 0, 1);
        manageImports.IsChecked = settings.ManageImports; mediaRoot.Text = settings.MediaRoot;
        dlnaEnabled.IsChecked = settings.DlnaEnabled;
        var oldDefaultName = MainWindow.DlnaDefaultName(settings);
        dlnaName.Text = string.IsNullOrWhiteSpace(settings.DlnaName) ? oldDefaultName : settings.DlnaName;

        darkTheme = settings.DarkMode; tintName = ThemePalette.FindTint(settings.Tint).Name; tintSelection.IsChecked = settings.TintSelection;

        var root = new DockPanel { Margin = new Thickness(22, 18, 22, 20) };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, -4, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 84 };
        var save = new Button { Content = "OK", IsDefault = true, MinWidth = 84 };
        save.Click += (_, _) =>
        {
            if (manageImports.IsChecked == true && string.IsNullOrWhiteSpace(mediaRoot.Text)) { MessageBox.Show(this, "Choose a managed music folder before enabling organized imports.", "Preferences"); return; }
            settings.DarkMode = darkTheme; settings.Tint = tintName; settings.TintSelection = tintSelection.IsChecked == true;
            settings.LibraryName = string.IsNullOrWhiteSpace(libraryName.Text) ? MainWindow.Settings.DefaultLibraryName : libraryName.Text.Trim();
            settings.UseAlbumArtists = useAlbumArtists.IsChecked == true;
            settings.FloatingSearch = floatingSearch.IsChecked == true;
            settings.ScrollRows = (int)scrollRows.Value;
            settings.OutputDeviceNumber = (int?)outputDevice.SelectedValue ?? -1; settings.Volume = (float)volume.Value; settings.ManageImports = manageImports.IsChecked == true; settings.MediaRoot = mediaRoot.Text.Trim();
            settings.DlnaEnabled = dlnaEnabled.IsChecked == true;
            // The usual name follows the library's; only a name of your own is kept as it is.
            var typedName = dlnaName.Text.Trim();
            settings.DlnaName = typedName.Length == 0 || typedName == oldDefaultName || typedName == MainWindow.DlnaDefaultName(settings) ? "" : typedName;
            DialogResult = true;
        };
        footer.Children.Add(cancel); footer.Children.Add(save); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

        var heading = new TextBlock { Text = "Preferences", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
        var tabs = new TabControl { Style = (Style)FindResource("SideTabControl") };
        tabs.Items.Add(Tab("General", "\uE713", GeneralTab()));
        tabs.Items.Add(Tab("Appearance", "\uE790", AppearanceTab()));
        tabs.Items.Add(Tab("Playback", "\uE767", PlaybackTab())); tabs.Items.Add(Tab("Files", "\uE8B7", FilesTab())); tabs.Items.Add(Tab("Sharing", "\uE72D", SharingTab())); tabs.Items.Add(Tab("Advanced", "\uE90F", AdvancedTab()));
        root.Children.Add(tabs); Content = root;
        // Hints follow the theme, including while the Appearance page previews another one.
        foreach (var hint in Hints(root)) { hint.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted"); hint.TextWrapping = TextWrapping.Wrap; }
    }

    static readonly object MutedText = new();
    static IEnumerable<TextBlock> Hints(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is TextBlock { Tag: var tag } text && ReferenceEquals(tag, MutedText)) yield return text;
            foreach (var nested in Hints(child)) yield return nested;
        }
    }

    // Appearance: the theme, the tint colour and whether selected songs take it. Each choice previews across the app at once;
    // the main window puts the saved look back if the dialog is cancelled.
    bool darkTheme; string tintName;
    readonly CheckBox tintSelection = new() { Content = "Tint selected songs" };
    readonly TextBlock tintLabel = new() { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly List<(ThemePalette.Tint Tint, Border Ring)> swatches = new();
    void Preview()
    {
        ThemePalette.Apply(darkTheme, tintName, tintSelection.IsChecked == true);
        ThemePalette.ApplyTitleBar(this);
        if (Owner != null) ThemePalette.ApplyTitleBar(Owner);
        ShowSwatches();
    }
    void ShowSwatches()
    {
        tintLabel.Text = tintName;
        foreach (var (tint, ring) in swatches)
        {
            if (tint.Name == tintName) ring.SetResourceReference(Border.BorderBrushProperty, "TextPrimary"); else ring.BorderBrush = Brushes.Transparent;
            // Each swatch shows the tint as this theme draws it.
            ((Border)ring.Child).Background = new SolidColorBrush(ThemePalette.Parse(darkTheme ? tint.Dark : tint.LightFill));
        }
    }
    UIElement AppearanceTab()
    {
        var page = Page();
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 0) }; grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) }); grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 3; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Row(int row, string label, UIElement content)
        {
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 16) }; text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            Grid.SetRow(text, row); grid.Children.Add(text);
            if (content is FrameworkElement element) element.Margin = new Thickness(0, 0, 0, 16);
            Grid.SetRow(content, row); Grid.SetColumn(content, 1); grid.Children.Add(content);
        }
        var themeBar = new Border { Style = (Style)FindResource("SegmentedBar"), Width = 180, HorizontalAlignment = HorizontalAlignment.Left };
        var themeOptions = new UniformGrid { Rows = 1 };
        foreach (var (label, dark) in new[] { ("Light", false), ("Dark", true) })
        {
            var option = new RadioButton { Content = label, GroupName = "PreferencesTheme", IsChecked = darkTheme == dark, Style = (Style)FindResource("SegmentButton") };
            option.Checked += (_, _) => { darkTheme = dark; Preview(); };
            themeOptions.Children.Add(option);
        }
        themeBar.Child = themeOptions; Row(0, "Theme", themeBar);
        var swatchRow = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var tint in ThemePalette.Tints)
        {
            var colour = new Border { CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(ThemePalette.Parse(darkTheme ? tint.Dark : tint.LightFill)) };
            var ring = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(2), Padding = new Thickness(3), Child = colour, BorderBrush = Brushes.Transparent };
            var pick = new Button { Content = ring, Width = 30, Height = 30, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 0), Background = Brushes.Transparent, ToolTip = tint.Name };
            pick.Template = SwatchTemplate;
            System.Windows.Automation.AutomationProperties.SetName(pick, tint.Name);
            pick.Click += (_, _) => { tintName = tint.Name; Preview(); };
            swatches.Add((tint, ring)); swatchRow.Children.Add(pick);
        }
        swatchRow.Children.Add(tintLabel);
        Row(1, "Tint color", swatchRow);
        tintSelection.Checked += (_, _) => Preview(); tintSelection.Unchecked += (_, _) => Preview();
        var selectionRow = new StackPanel { Orientation = Orientation.Horizontal };
        selectionRow.Children.Add(tintSelection);
        selectionRow.Children.Add(new TextBlock { Text = "Off uses a neutral gray highlight", Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Tag = MutedText });
        Row(2, "", selectionRow);
        page.Children.Add(grid);
        page.Children.Add(AppearancePreview());
        ShowSwatches();
        return page;
    }
    static readonly ControlTemplate SwatchTemplate = CreateSwatchTemplate();
    static ControlTemplate CreateSwatchTemplate()
    {
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        var template = new ControlTemplate(typeof(Button)) { VisualTree = presenter };
        template.Seal();
        return template;
    }
    /// <summary>Everything the tint touches, drawn small: the play button, the player's progress line, a selected sidebar row and selected songs.</summary>
    static UIElement AppearancePreview()
    {
        var frame = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(14), Margin = new Thickness(0, 4, 0, 0) };
        frame.SetResourceReference(Border.BackgroundProperty, "WindowBackground"); frame.SetResourceReference(Border.BorderBrushProperty, "Divider");
        var stack = new StackPanel(); frame.Child = stack;
        var caption = new TextBlock { Text = "Preview", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) }; caption.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted"); stack.Children.Add(caption);
        var player = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var play = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(19), Margin = new Thickness(0, 0, 12, 0), Child = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        play.SetResourceReference(Border.BackgroundProperty, "AccentFill"); ((TextBlock)play.Child).SetResourceReference(TextBlock.ForegroundProperty, "AccentText");
        DockPanel.SetDock(play, Dock.Left); player.Children.Add(play);
        var button = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 0, 16, 0), Height = 32, Margin = new Thickness(12, 0, 0, 0), Child = new TextBlock { Text = "Play", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center } };
        button.SetResourceReference(Border.BackgroundProperty, "AccentFill"); ((TextBlock)button.Child).SetResourceReference(TextBlock.ForegroundProperty, "AccentText");
        DockPanel.SetDock(button, Dock.Right); player.Children.Add(button);
        var capsule = new Border { Height = 40, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
        capsule.SetResourceReference(Border.BackgroundProperty, "GlassFill"); capsule.SetResourceReference(Border.BorderBrushProperty, "GlassBorder");
        var capsuleGrid = new Grid();
        var nowLine = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        nowLine.Inlines.Add(new System.Windows.Documents.Run("The Raiders March") { FontWeight = FontWeights.SemiBold });
        var by = new System.Windows.Documents.Run(" · Williams, John"); by.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextSecondary"); nowLine.Inlines.Add(by);
        var progress = new Border { Height = 2, Width = 110, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(11, 0, 0, 0) }; progress.SetResourceReference(Border.BackgroundProperty, "AccentInk");
        capsuleGrid.Children.Add(nowLine); capsuleGrid.Children.Add(progress); capsule.Child = capsuleGrid; player.Children.Add(capsule);
        stack.Children.Add(player);
        var lower = new Grid(); lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) }); lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) }); lower.ColumnDefinitions.Add(new ColumnDefinition());
        var nav = new StackPanel();
        foreach (var (label, chosen) in new[] { ("Songs", false), ("Albums", true), ("Discover", false) })
        {
            var row = new Grid { Height = 30, Margin = new Thickness(0, 1, 0, 1) };
            var fill = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 0, 0, 0), Child = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontWeight = chosen ? FontWeights.SemiBold : FontWeights.Normal } };
            if (chosen) fill.SetResourceReference(Border.BackgroundProperty, "SelectedBackground");
            row.Children.Add(fill);
            if (chosen) { var mark = new Border { Width = 3, Height = 14, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left }; mark.SetResourceReference(Border.BackgroundProperty, "SelectionMark"); row.Children.Add(mark); }
            nav.Children.Add(row);
        }
        lower.Children.Add(nav);
        var songs = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 4, 8, 4) }; songs.SetResourceReference(Border.BackgroundProperty, "SurfaceBackground");
        var songRows = new StackPanel(); songs.Child = songRows;
        foreach (var (title, time, selected, corners) in new[] { ("Main Title", "5:25", false, new CornerRadius(6)), ("Theme from Jurassic Park", "3:27", true, new CornerRadius(6, 6, 0, 0)), ("Journey to the Island", "8:53", true, new CornerRadius(0, 0, 6, 6)) })
        {
            var row = new DockPanel { Height = 30 };
            var timeText = new TextBlock { Text = time, VerticalAlignment = VerticalAlignment.Center }; timeText.SetResourceReference(TextBlock.ForegroundProperty, "TextBody");
            DockPanel.SetDock(timeText, Dock.Right); row.Children.Add(timeText); row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
            var fill = new Border { CornerRadius = corners, Padding = new Thickness(8, 0, 8, 0), Child = row };
            if (selected) fill.SetResourceReference(Border.BackgroundProperty, "RowSelectedBackground");
            songRows.Children.Add(fill);
        }
        Grid.SetColumn(songs, 2); lower.Children.Add(songs);
        stack.Children.Add(lower);
        return frame;
    }

    /// <summary>A side tab with its icon. Every page scrolls on its own, so the tabs and the footer stay put at any window size.</summary>
    static TabItem Tab(string title, string glyph, UIElement content) => new() { Header = title, Tag = glyph, Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
    static StackPanel Page() => new() { Margin = new Thickness(2, 0, 2, 6), VerticalAlignment = VerticalAlignment.Top };
    /// <summary>A page that opens with a heading, on the same line as the first tab's label.</summary>
    static StackPanel Page(string heading) { var page = Page(); var label = Label(heading); label.Margin = new Thickness(0, 9, 0, 5); page.Children.Add(label); return page; }
    static TextBlock Label(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 5) };
    UIElement GeneralTab()
    {
        var page = Page("Library"); page.Children.Add(new TextBlock { Text = "Name shown at the top of the sidebar for your music library.", Tag = MutedText, TextWrapping = TextWrapping.Wrap });
        page.Children.Add(libraryName); page.Children.Add(Label("Browsing")); page.Children.Add(useAlbumArtists); page.Children.Add(new TextBlock { Text = "Choose visible columns and filter fields from the main library view.", Tag = MutedText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        page.Children.Add(Label("Scroll speed")); page.Children.Add(new TextBlock { Text = "How far the song list moves for each click of the mouse wheel.", Tag = MutedText, TextWrapping = TextWrapping.Wrap });
        var scrollRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) }; scrollRow.Children.Add(scrollRows); scrollRow.Children.Add(scrollRowsLabel); page.Children.Add(scrollRow);
        page.Children.Add(Label("Search")); page.Children.Add(floatingSearch); page.Children.Add(new TextBlock { Text = "Start typing anywhere, or press Ctrl+K, to find an artist, album, song or playlist. Turning this off also frees the memory its search index uses.", Tag = MutedText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) }); return page;
    }
    UIElement PlaybackTab()
    {
        var page = Page("Audio output"); page.Children.Add(new TextBlock { Text = "Play music through this Windows audio device.", Tag = MutedText }); page.Children.Add(outputDevice);
        page.Children.Add(Label("Volume")); page.Children.Add(volume); return page;
    }
    UIElement FilesTab()
    {
        var page = Page("Managed music folder"); page.Children.Add(new TextBlock { Text = "WBTunes can copy imported or converted tracks into organized folders while keeping source files safe.", Tag = MutedText, TextWrapping = TextWrapping.Wrap });
        var media = FolderRow(mediaRoot, "Choose managed folder…"); page.Children.Add(media); manageImports.Margin = new Thickness(0, 10, 0, 0); page.Children.Add(manageImports);
        page.Children.Add(new TextBlock { Text = "Converted audio is placed in the managed music folder.", Tag = MutedText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) }); return page;
    }
    UIElement SharingTab()
    {
        var page = Page("Share links");
        page.Children.Add(new TextBlock { Text = "Share (in the Sharing menu, or on the right-click menu of songs and albums) zips the audio and copies a link anyone can download it from. The link works while this computer is on and WBTunes is open.", Tag = MutedText, TextWrapping = TextWrapping.Wrap });
        page.Children.Add(Label("Tailscale Funnel"));
        page.Children.Add(new TextBlock { Tag = MutedText, TextWrapping = TextWrapping.Wrap, Text =
            $"Links reach this computer through Tailscale Funnel, at its https://….ts.net address under {WBTunes.Audio.ShareServer.MountPath}. Tailscale must be installed and signed in. " +
            "The first time you share, WBTunes turns Funnel on; if your tailnet doesn't allow Funnel yet, Tailscale opens a page in your browser to allow it." });
        page.Children.Add(Label("Shared files"));
        page.Children.Add(new TextBlock { Tag = MutedText, TextWrapping = TextWrapping.Wrap, Text = $"Shared zips are kept in:\n{MainWindow.SharedFilesFolder}\nTo copy a link again, set a password or stop sharing, choose Sharing → Active Shares." });
        var open = new Button { Content = "Open shared files folder", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(10, 6, 10, 6) };
        open.Click += (_, _) => { System.IO.Directory.CreateDirectory(MainWindow.SharedFilesFolder); Process.Start(new ProcessStartInfo("explorer.exe", MainWindow.SharedFilesFolder) { UseShellExecute = true }); };
        page.Children.Add(open);

        page.Children.Add(Label("DLNA media server"));
        page.Children.Add(new TextBlock { Tag = MutedText, TextWrapping = TextWrapping.Wrap, Text =
            "Lets players and receivers on your home network, such as Kodi or VLC, browse and play your music while WBTunes is open. " +
            "DLNA has no passwords, so anyone on this network can play it; WBTunes answers only devices on this computer's own networks." });
        dlnaEnabled.Margin = new Thickness(0, 8, 0, 0); page.Children.Add(dlnaEnabled);
        page.Children.Add(new TextBlock { Text = "Name players show", Margin = new Thickness(0, 10, 0, 0) });
        page.Children.Add(dlnaName);
        page.Children.Add(dlnaState);
        page.Children.Add(dlnaDevices);
        ShowDlnaStatus();
        // The address and devices follow the running server while this page is open.
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => ShowDlnaStatus();
        Loaded += (_, _) => timer.Start(); Closed += (_, _) => timer.Stop();
        return page;
    }

    void ShowDlnaStatus()
    {
        var status = dlnaStatus();
        dlnaState.ClearValue(TextBlock.ForegroundProperty);
        if (status == null)
        {
            dlnaState.Text = settings.DlnaEnabled ? "Not running." : "Off. Turn it on and choose OK to start it.";
            dlnaDevices.Text = "";
            return;
        }
        var lines = new List<string>();
        if (status.Running)
            lines.Add(status.Addresses.Count == 0 ? $"Running on port {status.Port}, but this computer isn't connected to a home network." : $"Serving at {string.Join(", ", status.Addresses)}");
        if (status.Problem != null) lines.Add(status.Problem);
        dlnaState.Text = string.Join("\n", lines);
        if (status.Problem != null) dlnaState.SetResourceReference(TextBlock.ForegroundProperty, "DangerText");
        dlnaDevices.Text = status.Clients.Count == 0 ? "No devices have connected yet." :
            "Devices that have connected:\n" + string.Join("\n", status.Clients.Select(client =>
                $"{client.Address} — {(client.UserAgent.Length == 0 ? "unknown player" : client.UserAgent.Length > 90 ? client.UserAgent[..90] + "…" : client.UserAgent)} · {client.LastSeen.ToLocalTime():t}"));
    }
    UIElement AdvancedTab()
    {
        var page = Page("Library data"); page.Children.Add(new TextBlock { Text = $"Catalog, preferences, and backups are stored in:\n{dataDirectory}", Tag = MutedText, TextWrapping = TextWrapping.Wrap });
        page.Children.Add(Label("RadioStudio-compatible library XML")); page.Children.Add(new TextBlock { Text = $"WBTunes updates this file while it runs:\n{System.IO.Path.Combine(dataDirectory, "WBTunes Library.xml")}\nIn RadioStudio, select this file in Settings → iTunes XML library, then refresh the library.", Tag = MutedText, TextWrapping = TextWrapping.Wrap });
        var backup = new Button { Content = "Back up library database now", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(10, 6, 10, 6) };
        backup.Click += (_, _) => { try { var store = new WBTunes.Core.LibraryStore(System.IO.Path.Combine(dataDirectory, "library.db")); var path = System.IO.Path.Combine(dataDirectory, $"library-backup-{DateTime.Now:yyyyMMdd-HHmmss}.db"); store.Backup(path); MessageBox.Show(this, $"Backup created:\n{path}", "Preferences"); } catch (Exception ex) { MessageBox.Show(this, ex.Message, "Backup failed"); } };
        var open = new Button { Content = "Open data folder", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(10, 6, 10, 6) };
        open.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", dataDirectory) { UseShellExecute = true }); page.Children.Add(backup); page.Children.Add(open);
        var cleanup = new Button { Content = "Clean up old library data…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(10, 6, 10, 6) };
        cleanup.Click += async (_, _) =>
        {
            var old = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WBTunes");
            try
            {
                if (Process.GetProcessesByName("WBTunes").Any(p => p.Id != Environment.ProcessId)) { MessageBox.Show(this, "Close other WBTunes windows before cleaning up old data.", "Old library cleanup"); return; }
                cleanup.IsEnabled = false;
                var currentStore = new WBTunes.Core.LibraryStore(System.IO.Path.Combine(dataDirectory, "library.db"));
                var reason = await Task.Run(() => WBTunes.Core.LibraryDataMigration.CleanupBlockReason(old, dataDirectory, currentStore));
                if (reason != null) { MessageBox.Show(this, reason, "Old library cleanup"); return; }
                if (MessageBox.Show(this, $"Move the verified old library data folder to the Windows Recycle Bin?\n\n{old}\n\nYour current library in {dataDirectory} will remain in place.", "Old library cleanup", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                if (Process.GetProcessesByName("WBTunes").Any(p => p.Id != Environment.ProcessId)) { MessageBox.Show(this, "Another WBTunes window is open. Close it before cleanup.", "Old library cleanup"); return; }
                reason = await Task.Run(() => WBTunes.Core.LibraryDataMigration.CleanupBlockReason(old, dataDirectory, currentStore));
                if (reason != null) { MessageBox.Show(this, reason, "Old library cleanup"); return; }
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(old, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                MessageBox.Show(this, "Old library data was moved to the Recycle Bin.", "Old library cleanup");
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Old library cleanup"); }
            finally { cleanup.IsEnabled = true; }
        };
        var uninstall = new Button { Content = "Remove old per-user installation…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(10, 6, 10, 6) };
        uninstall.Click += (_, _) =>
        {
            var old = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "WBTunes", "unins000.exe");
            if (!System.IO.File.Exists(old)) { MessageBox.Show(this, "No old per-user WBTunes uninstaller was found.", "Old installation"); return; }
            if (MessageBox.Show(this, "Start the old per-user WBTunes uninstaller? Follow its prompts to remove the old installation.", "Old installation", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            try { Process.Start(new ProcessStartInfo(old) { UseShellExecute = true }); } catch (Exception ex) { MessageBox.Show(this, ex.Message, "Old installation"); }
        };
        page.Children.Add(cleanup); page.Children.Add(uninstall); return page;
    }
    UIElement FolderRow(TextBox field, string title)
    {
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) }; var browse = new Button { Content = title, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(8, 0, 0, 0) }; DockPanel.SetDock(browse, Dock.Right);
        browse.Click += (_, _) => { var picker = new OpenFolderDialog { Title = title, InitialDirectory = System.IO.Directory.Exists(field.Text) ? field.Text : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic) }; if (picker.ShowDialog(this) == true) field.Text = picker.FolderName; };
        row.Children.Add(browse); row.Children.Add(field); return row;
    }
    sealed record DeviceOption(int Number, string Name);
}
