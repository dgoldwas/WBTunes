using System.Windows;
using System.Windows.Controls;
using WBTunes.Core;
namespace WBTunes.Desktop;
internal static class Dialogs
{
    public static IReadOnlyList<string>? MultiSelect(Window owner, string title, string label, IEnumerable<(string Value, string Label)> options, IEnumerable<string> selected)
    {
        var w = new Window { Owner = owner, Title = title, Width = 430, Height = 540, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var root = new DockPanel { Margin = new Thickness(20) };
        var apply = new Button { Content = "Apply", IsDefault = true, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(apply, Dock.Bottom); root.Children.Add(apply);
        var panel = new StackPanel(); panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var chosen = new HashSet<string>(selected, StringComparer.Ordinal);
        var checks = options.Select(option => (option.Value, Check: new CheckBox { Content = option.Label, IsChecked = chosen.Contains(option.Value), Margin = new Thickness(4, 7, 4, 7) })).ToArray();
        foreach (var item in checks) panel.Children.Add(item.Check);
        root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        apply.Click += (_, _) => { if (!checks.Any(item => item.Check.IsChecked == true)) { MessageBox.Show(w, "Choose at least one filter field."); return; } w.DialogResult = true; };
        w.Content = root;
        return w.ShowDialog() == true ? checks.Where(item => item.Check.IsChecked == true).Select(item => item.Value).ToArray() : null;
    }
    public static string? Text(Window owner, string title, string label, string initial = "")
    {
        var values = Form(owner, title, new[] { (label, initial) });
        return values?[0];
    }
    public static string[]? Form(Window owner, string title, IEnumerable<(string Label, string Value)> fields, string? note = null, IReadOnlySet<string>? checkboxFields = null)
    {
        var w = new Window { Owner = owner, Title = title, Width = 510, SizeToContent = SizeToContent.Height, MaxHeight = 850, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        var root = new StackPanel { Margin = new Thickness(22) };
        var values = new List<Func<string>>();
        if (note != null)
            root.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        foreach (var f in fields)
        {
            if (checkboxFields?.Contains(f.Label) == true)
            {
                var check = new CheckBox { Content = f.Label, IsThreeState = true, IsChecked = f.Value == "(Multiple values)" ? null : bool.TryParse(f.Value, out var checkedValue) ? checkedValue : null, Margin = new Thickness(0, 2, 0, 6) };
                values.Add(() => check.IsChecked.HasValue ? check.IsChecked.Value.ToString() : f.Value);
                root.Children.Add(check);
            }
            else
            {
                root.Children.Add(new TextBlock { Text = f.Label, Margin = new Thickness(0, 8, 0, 5) });
                var e = new TextBox { Text = f.Value, AcceptsReturn = f.Label == "Comments", MinHeight = f.Label == "Comments" ? 65 : 0 };
                values.Add(() => e.Text);
                root.Children.Add(e);
            }
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var ok = new Button { Content = "Save", IsDefault = true };
        ok.Click += (_, _) => w.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        w.Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return w.ShowDialog() == true ? values.Select(value => value()).ToArray() : null;
    }
    internal sealed record TrackDetailsResult(string[] Values, bool ArtworkChanged, byte[]? Artwork, bool LyricsChanged, string Lyrics);
    public static TrackDetailsResult? TrackDetails(Window owner, IReadOnlyList<Track> tracks, (string Label, string Value)[] fields, Func<string, IReadOnlyList<string>> suggestions)
    {
        var window = new Window { Owner = owner, Title = tracks.Count == 1 ? "Song Info" : $"Edit {tracks.Count:N0} Songs", Width = 540, Height = 760, MinWidth = 500, MinHeight = 590, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var root = new DockPanel();
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 5) }; header.SetResourceReference(Panel.BackgroundProperty, "ToneF5F5F5");
        var cover = new System.Windows.Controls.Image { Width = 78, Height = 78, Margin = new Thickness(14, 12, 14, 12), Stretch = System.Windows.Media.Stretch.Uniform };
        byte[]? artwork = null; var artworkChanged = false;
        if (tracks.Count == 1)
        {
            try
            {
                var bytes = WBTunes.Audio.AudioTagWriter.ReadArtwork(tracks[0].Location); artwork = bytes;
                if (bytes != null) { var bitmap = new System.Windows.Media.Imaging.BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bitmap.StreamSource = new System.IO.MemoryStream(bytes); bitmap.EndInit(); bitmap.Freeze(); cover.Source = bitmap; }
            }
            catch { /* Artwork is optional and must not prevent editing metadata. */ }
        }
        DockPanel.SetDock(cover, Dock.Left); header.Children.Add(cover);
        var description = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        description.Children.Add(new TextBlock { Text = tracks.Count == 1 ? tracks[0].Title : $"{tracks.Count:N0} selected songs", FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (tracks.Count == 1) { description.Children.Add(new TextBlock { Text = tracks[0].Artist, Foreground = System.Windows.Media.Brushes.DimGray }); description.Children.Add(new TextBlock { Text = tracks[0].Album, Foreground = System.Windows.Media.Brushes.DimGray }); }
        header.Children.Add(description); DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12) };
        var save = new Button { Content = "OK", IsDefault = true, Padding = new Thickness(20, 6, 20, 6) }; save.Click += (_, _) => window.DialogResult = true;
        buttons.Children.Add(save); buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(16, 6, 16, 6) });
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        var tabs = new TabControl { Margin = new Thickness(12, 4, 12, 0) };
        var values = new Func<string>[fields.Length];
        var boxes = new Dictionary<string, FrameworkElement>(StringComparer.Ordinal);
        var details = new Grid { Margin = new Thickness(12) };
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) }); details.ColumnDefinitions.Add(new ColumnDefinition());
        void AddLabel(Grid grid, int row, string label)
        {
            var text = new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 4, 8, 4) };
            Grid.SetRow(text, row); grid.Children.Add(text);
        }
        TextBox MakeBox(int index)
        {
            var field = fields[index]; var box = new TextBox { Text = field.Value, Margin = new Thickness(0, 3, 0, 3), MinHeight = field.Label == "Comments" ? 45 : 0, AcceptsReturn = field.Label == "Comments", TextWrapping = field.Label == "Comments" ? TextWrapping.Wrap : TextWrapping.NoWrap };
            values[index] = () => box.Text; boxes[field.Label] = box; return box;
        }
        ComboBox MakeSuggestedBox(int index, string facet)
        {
            var box = new ComboBox { IsEditable = true, IsTextSearchEnabled = true, StaysOpenOnEdit = true, Text = fields[index].Value, Margin = new Thickness(0, 3, 0, 3), MinHeight = 24 };
            foreach (var value in suggestions(facet)) box.Items.Add(value);
            values[index] = () => box.Text;
            boxes[fields[index].Label] = box;
            return box;
        }
        int Index(string label) => Array.FindIndex(fields, f => f.Label == label);
        var order = new[] { "Title", "Artist", "Album", "Album artist", "Composer", "Grouping", "Genre", "Year", "Track number", "Disc number", "Part of a compilation", "Rating (0–100)", "Comments" };
        foreach (var label in order)
        {
            var index = Index(label); if (index < 0) continue;
            var row = details.RowDefinitions.Count; details.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (label == "Part of a compilation")
            {
                var field = fields[index]; var check = new CheckBox { Content = "Album is a compilation of songs by various artists", IsThreeState = tracks.Count > 1, IsChecked = field.Value == "(Multiple values)" ? null : bool.TryParse(field.Value, out var flag) ? flag : null, Margin = new Thickness(0, 7, 0, 7) };
                values[index] = () => check.IsChecked.HasValue ? check.IsChecked.Value.ToString() : field.Value; Grid.SetRow(check, row); Grid.SetColumn(check, 1); details.Children.Add(check); continue;
            }
            AddLabel(details, row, label == "Title" ? "Song" : label);
            UIElement control = label switch
            {
                "Artist" => MakeSuggestedBox(index, "Artist"),
                "Album" => MakeSuggestedBox(index, "Album"),
                "Album artist" => MakeSuggestedBox(index, "AlbumArtist"),
                "Composer" => MakeSuggestedBox(index, "Composer"),
                "Grouping" => MakeSuggestedBox(index, "Grouping"),
                "Genre" => MakeSuggestedBox(index, "Genre"),
                _ => MakeBox(index)
            };
            if (label is "Track number" or "Disc number")
            {
                var totalIndex = Index(label == "Track number" ? "Track total" : "Disc total");
                var pair = new StackPanel { Orientation = Orientation.Horizontal }; ((TextBox)control).Width = 55; pair.Children.Add(control);
                pair.Children.Add(new TextBlock { Text = "of", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) });
                var total = MakeBox(totalIndex); total.Width = 55; pair.Children.Add(total); control = pair;
            }
            Grid.SetRow(control, row); Grid.SetColumn(control, 1); details.Children.Add(control);
        }
        var sorting = new Grid { Margin = new Thickness(12) };
        sorting.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) }); sorting.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var (name, sort) in new[] { ("Title", "Sort title"), ("Album", "Sort album"), ("Album artist", "Sort album artist"), ("Artist", "Sort artist"), ("Composer", "Sort composer") })
        {
            var row = sorting.RowDefinitions.Count; sorting.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); sorting.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddLabel(sorting, row, name == "Title" ? "Name" : name); AddLabel(sorting, row + 1, "Sort as");
            var duplicate = new TextBox { Margin = new Thickness(0, 3, 0, 3) }; duplicate.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding("Text") { Source = boxes[name], Mode = System.Windows.Data.BindingMode.TwoWay, UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged });
            Grid.SetRow(duplicate, row); Grid.SetColumn(duplicate, 1); sorting.Children.Add(duplicate);
            var sortBox = MakeBox(Index(sort)); Grid.SetRow(sortBox, row + 1); Grid.SetColumn(sortBox, 1); sorting.Children.Add(sortBox);
        }
        tabs.Items.Add(new TabItem { Header = "Details", Content = new ScrollViewer { Content = details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        var artworkPage = new DockPanel { Margin = new Thickness(12) };
        var artworkButton = new Button { Content = "Add or remove artwork…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(artworkButton, Dock.Bottom); artworkPage.Children.Add(artworkButton);
        var artworkPreview = new System.Windows.Controls.Image { Stretch = System.Windows.Media.Stretch.Uniform, Source = cover.Source };
        artworkPage.Children.Add(artworkPreview);
        artworkButton.Click += (_, _) =>
        {
            var result = ArtworkEditor.Show(window, artwork, "Album Artwork");
            if (!result.Accepted) return;
            artwork = result.Image; artworkChanged = true; artworkPreview.Source = null;
            if (artwork != null) { var bitmap = new System.Windows.Media.Imaging.BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bitmap.StreamSource = new System.IO.MemoryStream(artwork); bitmap.EndInit(); bitmap.Freeze(); artworkPreview.Source = bitmap; }
        };
        tabs.Items.Add(new TabItem { Header = "Artwork", Content = artworkPage });
        string initialLyrics = ""; var lyricsReadable = tracks.Count == 1;
        if (lyricsReadable) try { initialLyrics = WBTunes.Audio.AudioTagWriter.ReadLyrics(tracks[0].Location); } catch { lyricsReadable = false; }
        var lyricsBox = new TextBox { Text = initialLyrics, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(12), IsEnabled = lyricsReadable };
        var lyricsChanged = false; lyricsBox.TextChanged += (_, _) => lyricsChanged = true;
        var lyricsPage = new DockPanel();
        var lyricsHint = new TextBlock { Text = lyricsReadable ? "Edit the lyrics stored in this audio file." : tracks.Count > 1 ? "Lyrics can be edited one song at a time." : "Lyrics could not be read from this audio file.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 12, 12, 0) };
        DockPanel.SetDock(lyricsHint, Dock.Top); lyricsPage.Children.Add(lyricsHint); lyricsPage.Children.Add(lyricsBox);
        tabs.Items.Add(new TabItem { Header = "Lyrics", Content = lyricsPage });
        tabs.Items.Add(new TabItem { Header = "Sorting", Content = new ScrollViewer { Content = sorting, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        var filePanel = new StackPanel { Margin = new Thickness(22) };
        if (tracks.Count == 1)
        {
            var track = tracks[0];
            foreach (var text in new[] { $"Kind: {track.Kind}", $"Duration: {track.Duration}", $"Size: {track.FileSizeBytes:N0} bytes", $"Date added: {track.DateAdded?.ToLocalTime().ToString() ?? "Unknown"}", $"Last played: {track.LastPlayed?.ToLocalTime().ToString() ?? "Never"}", $"Play count: {track.PlayCount:N0}", $"Location: {track.Location}" })
                filePanel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 5) });
        }
        else filePanel.Children.Add(new TextBlock { Text = $"{tracks.Count:N0} tracks selected.", TextWrapping = TextWrapping.Wrap });
        tabs.Items.Add(new TabItem { Header = "File", Content = new ScrollViewer { Content = filePanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        root.Children.Add(tabs); window.Content = root;
        return window.ShowDialog() == true ? new TrackDetailsResult(values.Select(value => value()).ToArray(), artworkChanged, artwork, lyricsChanged, lyricsBox.Text) : null;
    }
    public static string? Choose(Window owner, string title, string label, IEnumerable<string> items, string? selected = null)
    {
        var choices = items.ToArray();
        var w = new Window { Owner = owner, Title = title, Width = 470, Height = 225, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        var p = new StackPanel { Margin = new Thickness(22) };
        p.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 15) });
        var initialIndex = selected is null ? 0 : Array.IndexOf(choices, selected);
        var combo = new ComboBox { ItemsSource = choices, SelectedIndex = Math.Max(0, initialIndex) };
        p.Children.Add(combo);
        var b = new Button { Content = "Continue", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        b.Click += (_, _) => { if (combo.SelectedItem != null) w.DialogResult = true; };
        p.Children.Add(b);
        w.Content = p;
        return w.ShowDialog() == true ? combo.SelectedItem as string : null;
    }
    public static void Columns(Window owner, DataGrid grid)
    {
        var window = new Window { Owner = owner, Title = "Visible columns", Width = 350, Height = 650, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var root = new DockPanel { Margin = new Thickness(20) };
        var save = new Button { Content = "Apply", IsDefault = true, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(save, Dock.Bottom);
        root.Children.Add(save);
        var panel = new StackPanel();
        var checks = grid.Columns.OrderBy(c => c.DisplayIndex).Select(c => (Column: c, Check: new CheckBox { Content = c.Header, IsChecked = c.Visibility == Visibility.Visible, Margin = new Thickness(6) })).ToArray();
        foreach (var item in checks)
            panel.Children.Add(item.Check);
        root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        save.Click += (_, _) => { if (!checks.Any(c => c.Check.IsChecked == true)) { MessageBox.Show(window, "Keep at least one column visible."); return; } foreach (var item in checks) item.Column.Visibility = item.Check.IsChecked == true ? Visibility.Visible : Visibility.Collapsed; window.DialogResult = true; };
        window.Content = root;
        window.ShowDialog();
    }
}
