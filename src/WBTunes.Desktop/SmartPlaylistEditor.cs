using System.Windows;
using System.Windows.Controls;
using WBTunes.Core;

namespace WBTunes.Desktop;

internal sealed class SmartPlaylistEditor : Window
{
    private static readonly string[] Fields = { "Title", "Artist", "AlbumArtist", "Album", "Genre", "Composer", "Grouping", "Comments", "Kind", "Year", "Rating", "PlayCount", "SkipCount", "DurationMs", "FileSizeBytes", "TrackNumber", "DiscNumber", "BitRate", "SampleRate", "BPM", "Compilation", "DateAdded", "LastPlayed", "Playlist", "MediaKind" };
    private static readonly string[] Operators = { "contains", "doesNotContain", "is", "isNot", "startsWith", "endsWith", "greaterThan", "lessThan", "atLeast", "atMost", "isAfter", "isBefore", "withinLast", "notWithinLast" };
    private readonly TextBox name = new();
    private readonly TrackQuery query;
    private readonly IReadOnlyList<Playlist> playlistOptions;
    private readonly StackPanel root = new();
    public string PlaylistName => name.Text.Trim();
    public TrackQuery Query => query;

    public SmartPlaylistEditor(Window owner, string title, string playlistName, TrackQuery existing, IReadOnlyList<Playlist> playlists)
    {
        Owner = owner; Title = title; Width = 850; Height = 600; MinWidth = 680; MinHeight = 400; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        query = existing; playlistOptions = playlists.Where(p => !p.IsFolder && !p.IsSmart).ToArray(); query.RuleGroup ??= new SmartRuleGroup();
        var panel = new DockPanel { Margin = new Thickness(16) }; Content = panel;
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top); panel.Children.Add(top);
        top.Children.Add(new TextBlock { Text = "Playlist name", Margin = new Thickness(0, 0, 0, 4) }); name.Text = playlistName; top.Children.Add(name);
        top.Children.Add(new TextBlock { Text = "Match rules below. Groups can match all or any rules. Dates use YYYY-MM-DD; relative dates use seconds.", Margin = new Thickness(0, 12, 0, 8), TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons);
        var cancel = new Button { Content = "Cancel", Width = 90, Margin = new Thickness(0, 0, 8, 0), IsCancel = true }; buttons.Children.Add(cancel);
        var save = new Button { Content = "Save", Width = 90, IsDefault = true }; buttons.Children.Add(save);
        save.Click += (_, _) => { if (PlaylistName.Length == 0) { MessageBox.Show(this, "Enter a playlist name."); return; } if (!ValidateGroup(query.RuleGroup!)) return; DialogResult = true; };
        panel.Children.Add(new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto });
        Render();
    }
    private bool ValidateGroup(SmartRuleGroup group)
    {
        var numeric = new[] { "Year", "Rating", "PlayCount", "SkipCount", "DurationMs", "FileSizeBytes", "TrackNumber", "DiscNumber", "BitRate", "SampleRate", "BPM", "Compilation" };
        foreach (var rule in group.Rules)
        {
            var isNumeric = numeric.Contains(rule.Field);
            var isDate = rule.Field is "DateAdded" or "LastPlayed";
            var isPlaylist = rule.Field is "Playlist" or "MediaKind";
            var validDate = rule.Operator is "isAfter" or "isBefore" ? DateTimeOffset.TryParse(rule.Value, out _) :
                rule.Operator is "withinLast" or "notWithinLast" && long.TryParse(rule.Value, out var seconds) && seconds >= 0;
            if ((isPlaylist && (string.IsNullOrWhiteSpace(rule.SourceLibraryId) || string.IsNullOrWhiteSpace(rule.Value) || rule.Operator is not ("is" or "isNot"))) || (isDate && !validDate) || (isNumeric && (!long.TryParse(rule.Value, out _) || !new[] { "is", "isNot", "greaterThan", "lessThan", "atLeast", "atMost" }.Contains(rule.Operator))) ||
                (!isNumeric && !isDate && !isPlaylist && !new[] { "is", "isNot", "contains", "doesNotContain", "startsWith", "endsWith" }.Contains(rule.Operator)))
            { MessageBox.Show(this, $"Choose a valid operator and value for {rule.Field}."); return false; }
        }
        return group.Groups.All(ValidateGroup);
    }
    private void Render() { root.Children.Clear(); root.Children.Add(BuildGroup(query.RuleGroup!, null)); }
    private UIElement BuildGroup(SmartRuleGroup group, SmartRuleGroup? parent)
    {
        var body = new StackPanel();
        var box = new Border { BorderBrush = System.Windows.Media.Brushes.LightGray, BorderThickness = new Thickness(1), Padding = new Thickness(8), Margin = new Thickness(0, 4, 0, 4), Child = body };
        var header = new StackPanel { Orientation = Orientation.Horizontal }; body.Children.Add(header);
        header.Children.Add(new TextBlock { Text = "Match ", VerticalAlignment = VerticalAlignment.Center });
        var match = new ComboBox { ItemsSource = new[] { "all", "any" }, SelectedItem = group.Match, Width = 70 }; header.Children.Add(match);
        match.SelectionChanged += (_, _) => group.Match = (string)match.SelectedItem;
        header.Children.Add(new TextBlock { Text = " of the following", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0) });
        AddButton(header, "+ Rule", () => { group.Rules.Add(new SmartRule()); Render(); });
        AddButton(header, "+ Group", () => { group.Groups.Add(new SmartRuleGroup()); Render(); });
        if (parent != null) AddButton(header, "Remove group", () => { parent.Groups.Remove(group); Render(); });
        foreach (var rule in group.Rules.ToArray())
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) }; body.Children.Add(row);
            var field = new ComboBox { ItemsSource = Fields, SelectedItem = rule.Field, Width = 135 }; row.Children.Add(field);
            field.SelectionChanged += (_, _) => { rule.Field = (string)field.SelectedItem; Render(); };
            var op = new ComboBox { ItemsSource = Operators, SelectedItem = rule.Operator, Width = 135, Margin = new Thickness(5, 0, 0, 0) }; row.Children.Add(op);
            op.SelectionChanged += (_, _) => rule.Operator = (string)op.SelectedItem;
            if (rule.Field == "Playlist")
            {
                var picker = new ComboBox { ItemsSource = playlistOptions, DisplayMemberPath = "Name", Width = 190, Margin = new Thickness(5, 0, 0, 0), SelectedItem = playlistOptions.FirstOrDefault(p => p.LibraryId == rule.SourceLibraryId && p.PersistentId == rule.Value) };
                picker.SelectionChanged += (_, _) => { if (picker.SelectedItem is Playlist p) { rule.SourceLibraryId = p.LibraryId; rule.Value = p.PersistentId; } }; row.Children.Add(picker);
            }
            else
            {
                var value = new TextBox { Text = rule.Value, Width = 190, Margin = new Thickness(5, 0, 0, 0) }; row.Children.Add(value); value.TextChanged += (_, _) => rule.Value = value.Text;
            }
            AddButton(row, "−", () => { group.Rules.Remove(rule); Render(); });
        }
        foreach (var child in group.Groups.ToArray()) body.Children.Add(BuildGroup(child, group));
        return box;
    }
    private static void AddButton(Panel panel, string label, Action action)
    {
        var button = new Button { Content = label, Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 2, 6, 2) }; button.Click += (_, _) => action(); panel.Children.Add(button);
    }
}
