using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using WBTunes.Core;

namespace WBTunes.Desktop;

/// <summary>Lists audio files the library holds more than once and lets the user choose which to merge.</summary>
internal sealed class DuplicateEntriesWindow : Window
{
    internal sealed class Row(DuplicateEntry entry, Action changed) : INotifyPropertyChanged
    {
        // Entries whose details differ may be separate on purpose, so those wait to be chosen.
        bool isChecked = entry.Differences.Count == 0;
        public DuplicateEntry Entry { get; } = entry;
        public bool IsChecked { get => isChecked; set { if (isChecked == value) return; isChecked = value; PropertyChanged?.Invoke(this, new(nameof(IsChecked))); changed(); } }
        public string Title => Entry.Keep.Title;
        public string Artist => Entry.Keep.Artist;
        public string Album => Entry.Keep.Album;
        public string Entries => (Entry.Others.Count + 1).ToString("N0");
        public string Plays => string.Join(" + ", Entry.All.Select(track => track.PlayCount.ToString("N0")));
        public string Differs => Entry.Differences.Count == 0 ? "" : string.Join(", ", Entry.Differences);
        public string File => Entry.Keep.Location;
        public event PropertyChangedEventHandler? PropertyChanged;
        /// <summary>What a screen reader announces for the row.</summary>
        public override string ToString() => $"{Title}, {Artist}, {Entries} entries" + (Differs.Length > 0 ? $", different {Differs}" : "");
    }

    readonly Row[] rows;
    readonly TextBlock summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    readonly Button merge = new() { Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0), IsDefault = true };

    public IReadOnlyList<DuplicateEntry> Chosen => rows.Where(row => row.IsChecked).Select(row => row.Entry).ToArray();

    public DuplicateEntriesWindow(Window owner, IReadOnlyList<DuplicateEntry> duplicates)
    {
        SetResourceReference(StyleProperty, typeof(Window));
        Owner = owner; Title = "Find Duplicate Entries"; Width = 1120; Height = 640; MinWidth = 720; MinHeight = 400; WindowStartupLocation = WindowStartupLocation.CenterOwner; WindowPlacement.Remember(this, "DuplicateEntries");
        rows = duplicates.Select(duplicate => new Row(duplicate, UpdateSummary)).ToArray();
        var panel = new DockPanel { Margin = new Thickness(16) }; Content = panel;

        var intro = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
            Text = "These songs are in your library more than once, but each has only one audio file. Merging leaves one entry, adds up its plays and skips, and keeps the song in every playlist. Audio files aren't changed or deleted. This can't be undone.",
        };
        DockPanel.SetDock(intro, Dock.Top); panel.Children.Add(intro);

        var buttons = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
        var all = new Button { Content = "Select all", Padding = new Thickness(10, 4, 10, 4) };
        var none = new Button { Content = "Select none", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(12, 4, 12, 4), IsCancel = true };
        all.Click += (_, _) => { foreach (var row in rows) row.IsChecked = true; };
        none.Click += (_, _) => { foreach (var row in rows) row.IsChecked = false; };
        merge.Click += (_, _) => DialogResult = true;
        DockPanel.SetDock(merge, Dock.Right); DockPanel.SetDock(cancel, Dock.Right);
        buttons.Children.Add(all); buttons.Children.Add(none); buttons.Children.Add(merge); buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons);
        DockPanel.SetDock(summary, Dock.Bottom); panel.Children.Add(summary);

        var list = new ListView { SelectionMode = SelectionMode.Single, ItemsSource = rows };
        VirtualizingPanel.SetIsVirtualizing(list, true); VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        var columns = new GridView();
        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(Row.IsChecked)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        check.SetValue(AutomationProperties.NameProperty, "Merge these entries");
        columns.Columns.Add(new GridViewColumn { Header = "", CellTemplate = new DataTemplate { VisualTree = check }, Width = 34 });
        foreach (var (header, path, width) in new[] { ("Title", nameof(Row.Title), 260.0), ("Artist", nameof(Row.Artist), 170.0), ("Album", nameof(Row.Album), 290.0), ("Entries", nameof(Row.Entries), 65.0), ("Plays", nameof(Row.Plays), 75.0), ("Different details", nameof(Row.Differs), 150.0) })
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding(path)); text.SetBinding(ToolTipProperty, new Binding(path == nameof(Row.Title) ? nameof(Row.File) : path));
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            columns.Columns.Add(new GridViewColumn { Header = header, Width = width, CellTemplate = new DataTemplate { VisualTree = text } });
        }
        list.View = columns; panel.Children.Add(list);
        list.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Space && list.SelectedItem is Row row) { row.IsChecked = !row.IsChecked; e.Handled = true; } };
        UpdateSummary();
    }

    void UpdateSummary()
    {
        var chosen = Chosen; var extra = chosen.Sum(entry => entry.Others.Count);
        var differ = rows.Count(row => row.Entry.Differences.Count > 0);
        summary.Text = $"{(rows.Length == 1 ? "1 song is" : $"{rows.Length:N0} songs are")} listed more than once. Merging the selected songs removes {(extra == 1 ? "1 extra entry" : $"{extra:N0} extra entries")}."
            + (differ == 0 ? "" : $" {(differ == 1 ? "1 has" : $"{differ:N0} have")} entries with different details; only the kept entry's details stay.");
        merge.Content = chosen.Count == 1 ? "Merge 1 song" : $"Merge {chosen.Count:N0} songs";
        merge.IsEnabled = chosen.Count > 0;
    }
}
