using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using WBTunes.Audio;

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

    public PreferencesWindow(Window owner, MainWindow.Settings settings, IReadOnlyList<AudioOutputDevice> outputs, string dataDirectory)
    {
        Owner = owner; this.settings = settings; this.dataDirectory = dataDirectory;
        Title = "Preferences"; Width = 650; Height = 490; MinWidth = 610; MinHeight = 450; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "SurfaceBackground"); ResizeMode = ResizeMode.CanResize;
        libraryName.Text = string.IsNullOrWhiteSpace(settings.LibraryName) ? "Dan's Library" : settings.LibraryName;
        useAlbumArtists.IsChecked = settings.UseAlbumArtists;
        floatingSearch.IsChecked = settings.FloatingSearch;
        outputDevice.ItemsSource = new[] { new DeviceOption(-1, "System default") }.Concat(outputs.Select(d => new DeviceOption(d.Number, d.Name))).ToList();
        outputDevice.DisplayMemberPath = "Name"; outputDevice.SelectedValuePath = "Number"; outputDevice.SelectedValue = settings.OutputDeviceNumber;
        if (outputDevice.SelectedIndex < 0 && outputDevice.Items.Count > 0) outputDevice.SelectedIndex = 0;
        volume.Value = Math.Clamp(settings.Volume, 0, 1);
        manageImports.IsChecked = settings.ManageImports; mediaRoot.Text = settings.MediaRoot;

        var root = new DockPanel { Margin = new Thickness(18) };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = "OK", IsDefault = true, Padding = new Thickness(20, 7, 20, 7) };
        save.Click += (_, _) =>
        {
            if (manageImports.IsChecked == true && string.IsNullOrWhiteSpace(mediaRoot.Text)) { MessageBox.Show(this, "Choose a managed music folder before enabling organized imports.", "Preferences"); return; }
            settings.LibraryName = string.IsNullOrWhiteSpace(libraryName.Text) ? "Dan's Library" : libraryName.Text.Trim();
            settings.UseAlbumArtists = useAlbumArtists.IsChecked == true;
            settings.FloatingSearch = floatingSearch.IsChecked == true;
            settings.OutputDeviceNumber = (int?)outputDevice.SelectedValue ?? -1; settings.Volume = (float)volume.Value; settings.ManageImports = manageImports.IsChecked == true; settings.MediaRoot = mediaRoot.Text.Trim(); DialogResult = true;
        };
        footer.Children.Add(cancel); footer.Children.Add(save); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

        var tabs = new TabControl();
        tabs.Items.Add(Tab("General", GeneralTab())); tabs.Items.Add(Tab("Playback", PlaybackTab())); tabs.Items.Add(Tab("Files", FilesTab())); tabs.Items.Add(Tab("Advanced", new ScrollViewer { Content = AdvancedTab(), VerticalScrollBarVisibility = ScrollBarVisibility.Auto }));
        root.Children.Add(tabs); Content = root;
    }

    static TabItem Tab(string title, UIElement content) => new() { Header = title, Content = content, Padding = new Thickness(8) };
    static StackPanel Page() => new() { Margin = new Thickness(20), VerticalAlignment = VerticalAlignment.Top };
    static TextBlock Label(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 5) };
    UIElement GeneralTab()
    {
        var page = Page(); page.Children.Add(Label("Library")); page.Children.Add(new TextBlock { Text = "Name shown at the top of the sidebar for your music library.", Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap });
        page.Children.Add(libraryName); page.Children.Add(Label("Browsing")); page.Children.Add(useAlbumArtists); page.Children.Add(new TextBlock { Text = "Choose visible columns and filter fields from the main library view.", Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) }); page.Children.Add(Label("Search")); page.Children.Add(floatingSearch); page.Children.Add(new TextBlock { Text = "Start typing anywhere, or press Ctrl+K, to find an artist, album, song or playlist. Turning this off also frees the memory its search index uses.", Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) }); return page;
    }
    UIElement PlaybackTab()
    {
        var page = Page(); page.Children.Add(Label("Audio output")); page.Children.Add(new TextBlock { Text = "Play music through this Windows audio device.", Foreground = Brushes.Gray }); page.Children.Add(outputDevice);
        page.Children.Add(Label("Volume")); page.Children.Add(volume); return page;
    }
    UIElement FilesTab()
    {
        var page = Page(); page.Children.Add(Label("Managed music folder")); page.Children.Add(new TextBlock { Text = "WBTunes can copy imported or converted tracks into organized folders while keeping source files safe.", Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap });
        var media = FolderRow(mediaRoot, "Choose managed folder…"); page.Children.Add(media); manageImports.Margin = new Thickness(0, 10, 0, 0); page.Children.Add(manageImports);
        page.Children.Add(new TextBlock { Text = "Converted audio is placed in the managed music folder.", Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) }); return page;
    }
    UIElement AdvancedTab()
    {
        var page = Page(); page.Children.Add(Label("Library data")); page.Children.Add(new TextBlock { Text = $"Catalog, preferences, and backups are stored in:\n{dataDirectory}", Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap });
        page.Children.Add(Label("RadioStudio-compatible library XML")); page.Children.Add(new TextBlock { Text = $"WBTunes updates this file while it runs:\n{System.IO.Path.Combine(dataDirectory, "WBTunes Library.xml")}\nIn RadioStudio, select this file in Settings → iTunes XML library, then refresh the library.", Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap });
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
