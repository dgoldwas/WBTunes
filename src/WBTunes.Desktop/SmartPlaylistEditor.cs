using System.Windows;
using System.Windows.Controls;
using WBTunes.Core;

namespace WBTunes.Desktop;

internal sealed class SmartPlaylistEditor : Window
{
    private static readonly string[] Fields = { "Title", "Artist", "AlbumArtist", "Album", "Genre", "Composer", "Grouping", "Comments", "Kind", "Year", "Rating", "PlayCount", "SkipCount", "DurationMs", "FileSizeBytes", "TrackNumber", "DiscNumber", "BitRate", "SampleRate", "BPM", "Compilation", "DateAdded", "LastPlayed", "Playlist", "MediaKind", "Section", "Location" };
    private static readonly string[] Operators = { "contains", "doesNotContain", "is", "isNot", "startsWith", "endsWith", "greaterThan", "lessThan", "atLeast", "atMost", "isAfter", "isBefore", "withinLast", "notWithinLast" };
    private readonly TextBox name = new();
    private readonly TrackQuery query;
    private readonly IReadOnlyList<Playlist> playlistOptions;
    private readonly StackPanel root = new();
    private readonly Func<string, IReadOnlyList<string>> suggestions;
    private readonly bool readOnly;
    private static readonly (string Value, string Label)[] MediaKinds = { ("Music", "music"), ("Audiobooks", "audiobooks"), ("ExcludedVideo", "video (not imported)"), ("ExcludedPodcast", "podcasts and iTunes U (not imported)") };
    private static readonly (string Value, string Label)[] Locations = { ("Computer", "on this computer") };
    // WBTunes' own sidebar sections; "Media kind" instead follows the categories imported from iTunes.
    private static readonly (string Value, string Label)[] Sections = MediaCategories.All.Select(category => (category, MediaCategories.Label(category))).ToArray();
    public string PlaylistName => name.Text.Trim();
    public TrackQuery Query => query;

    public SmartPlaylistEditor(Window owner, string title, string playlistName, TrackQuery existing, IReadOnlyList<Playlist> playlists, Func<string, IReadOnlyList<string>> suggestions)
        : this(owner, title, playlistName, existing, playlists, suggestions, null) { }
    /// <summary>With a read-only note, shows the rules for reference and offers no way to change them.</summary>
    public SmartPlaylistEditor(Window owner, string title, string playlistName, TrackQuery existing, IReadOnlyList<Playlist> playlists, Func<string, IReadOnlyList<string>> suggestions, string? readOnlyNote)
    {
        readOnly = readOnlyNote != null;
        Owner = owner; Title = title; Width = 850; Height = 600; MinWidth = 680; MinHeight = 400; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // These lists scan the whole library (every title, for the default rule) and the rules are rebuilt after every change, so each field is read once.
        var known = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        this.suggestions = field => known.TryGetValue(field, out var list) ? list : known[field] = suggestions(field); query = existing; playlistOptions = playlists.Where(p => !p.IsFolder).ToArray(); query.RuleGroup ??= new SmartRuleGroup();
        mediaKindLibrary = playlists.FirstOrDefault(p => p.RawMetadata.Contains("\"Music\":true", StringComparison.Ordinal))?.LibraryId ?? "local";
        var panel = new DockPanel { Margin = new Thickness(16) }; Content = panel;
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top); panel.Children.Add(top);
        top.Children.Add(new TextBlock { Text = "Playlist name", Margin = new Thickness(0, 0, 0, 4) }); name.Text = playlistName; top.Children.Add(name);
        top.Children.Add(new TextBlock { Text = readOnlyNote ?? "Match rules below. Groups can match all or any rules.", Margin = new Thickness(0, 12, 0, 8), TextWrapping = TextWrapping.Wrap });
        var limitRow = BuildLimit(); limitRow.IsEnabled = !readOnly; top.Children.Add(limitRow); name.IsReadOnly = readOnly;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons);
        var cancel = new Button { Content = "Cancel", Width = 90, Margin = new Thickness(0, 0, 8, 0), IsCancel = true }; buttons.Children.Add(cancel);
        var save = new Button { Content = "Save", Width = 90, IsDefault = true }; if (readOnly) cancel.Content = "Close"; else buttons.Children.Add(save);
        save.Click += (_, _) =>
        {
            if (PlaylistName.Length == 0) { MessageBox.Show(this, "Enter a playlist name."); return; }
            if (query.SelectionLimit is { Value: <= 0 }) { MessageBox.Show(this, "Enter a limit greater than zero."); return; }
            if (!ValidateGroup(query.RuleGroup!)) return; DialogResult = true;
        };
        panel.Children.Add(new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto });
        root.IsEnabled = !readOnly;
        Render();
    }
    private readonly string mediaKindLibrary;
    private bool ValidateGroup(SmartRuleGroup group)
    {
        var numeric = new[] { "Year", "Rating", "PlayCount", "SkipCount", "DurationMs", "FileSizeBytes", "TrackNumber", "DiscNumber", "BitRate", "SampleRate", "BPM", "Compilation" };
        foreach (var rule in group.Rules)
        {
            var isNumeric = numeric.Contains(rule.Field);
            var isDate = rule.Field is "DateAdded" or "LastPlayed";
            if (rule.Field == "Location")
            {
                if (rule.Value != "Computer" || rule.Operator is not ("is" or "isNot")) { MessageBox.Show(this, $"Choose a value for {Label(rule.Field)}."); return false; }
                continue;
            }
            if (rule.Field == "Section")
            {
                if (!MediaCategories.IsValid(rule.Value) || rule.Operator is not ("is" or "isNot")) { MessageBox.Show(this, "Choose a section: Music, Audiobook or Voice Memo."); return false; }
                continue;
            }
            var isPlaylist = rule.Field is "Playlist" or "MediaKind";
            if ((rule.Field == "MediaKind" && !MediaKinds.Any(k => k.Value == rule.Value)) || (rule.Field is "Rating" or "Compilation" && rule.Value.Length == 0))
            { MessageBox.Show(this, $"Choose a value for {Label(rule.Field)}."); return false; }
            if (rule.Field == "DurationMs" && !long.TryParse(rule.Value, out _)) { MessageBox.Show(this, "Enter a time such as 3:30 or 1:05:00."); return false; }
            if (rule.Field == "FileSizeBytes" && !long.TryParse(rule.Value, out _)) { MessageBox.Show(this, "Enter a size in MB, such as 10 or 2.5."); return false; }
            var validDate = rule.Operator is "isAfter" or "isBefore" ? DateTimeOffset.TryParse(rule.Value, out _) :
                rule.Operator is "withinLast" or "notWithinLast" && long.TryParse(rule.Value, out var seconds) && seconds >= 0;
            if ((isPlaylist && (string.IsNullOrWhiteSpace(rule.SourceLibraryId) || string.IsNullOrWhiteSpace(rule.Value) || rule.Operator is not ("is" or "isNot"))) || (isDate && !validDate) || (isNumeric && (!long.TryParse(rule.Value, out _) || !new[] { "is", "isNot", "greaterThan", "lessThan", "atLeast", "atMost" }.Contains(rule.Operator))) ||
                (!isNumeric && !isDate && !isPlaylist && !new[] { "is", "isNot", "contains", "doesNotContain", "startsWith", "endsWith" }.Contains(rule.Operator)))
            { MessageBox.Show(this, $"Choose a valid operator and value for {Label(rule.Field)}."); return false; }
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
        if (!readOnly) AddButton(header, "+ Rule", () => { group.Rules.Add(new SmartRule()); Render(); });
        if (!readOnly) AddButton(header, "+ Group", () => { group.Groups.Add(new SmartRuleGroup()); Render(); });
        if (parent != null && !readOnly) AddButton(header, "Remove group", () => { parent.Groups.Remove(group); Render(); });
        foreach (var rule in group.Rules.ToArray())
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) }; body.Children.Add(row);
            var field = new ComboBox { ItemsSource = Fields.Select(x => new { Value = x, Label = Label(x) }), DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = rule.Field, Width = 135 }; row.Children.Add(field);
            field.SelectionChanged += (_, _) =>
            {
                // A typed value carries over only between text fields; other fields need a value of their own kind.
                var wasText = IsText(rule.Field); rule.Field = (string)field.SelectedValue; rule.Operator = AllowedOperators(rule.Field)[0];
                if (!wasText || !IsText(rule.Field)) rule.Value = "";
                Render();
            };
            var op = new ComboBox { ItemsSource = AllowedOperators(rule.Field).Select(x => new { Value = x, Label = Label(x) }), DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = rule.Operator, Width = 135, Margin = new Thickness(5, 0, 0, 0) }; row.Children.Add(op);
            op.SelectionChanged += (_, _) =>
            {
                var wasRelative = rule.Operator is "withinLast" or "notWithinLast"; var wasDate = rule.Operator is "isAfter" or "isBefore";
                rule.Operator = (string)op.SelectedValue;
                // The value control differs between absolute and relative dates, and their values don't carry over.
                if ((rule.Operator is "withinLast" or "notWithinLast") != wasRelative || (rule.Operator is "isAfter" or "isBefore") != wasDate) { rule.Value = ""; Render(); }
                else if (wasDate && ParseDay(rule.Value) is { } day) rule.Value = DateValue(day, rule.Operator);
            };
            if (rule.Field == "Playlist")
            {
                var picker = new ComboBox { ItemsSource = playlistOptions, DisplayMemberPath = "Name", Width = 190, Margin = new Thickness(5, 0, 0, 0), SelectedItem = playlistOptions.FirstOrDefault(p => p.LibraryId == rule.SourceLibraryId && p.PersistentId == rule.Value) };
                picker.SelectionChanged += (_, _) => { if (picker.SelectedItem is Playlist p) { rule.SourceLibraryId = p.LibraryId; rule.Value = p.PersistentId; } }; row.Children.Add(picker);
                // Say why a reference can't be followed, because saving such a rule is refused.
                var target = picker.SelectedItem as Playlist;
                var problem = target == null && rule.Value.Length > 0 ? "Missing playlist or folder" : target is { IsSmart: true, SmartQueryJson: "" } ? "Saved songs only" : null;
                if (problem != null) row.Children.Add(new TextBlock { Text = problem, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
            }
            else if (rule.Field is "MediaKind" or "Location" or "Section")
            {
                var choices = rule.Field switch { "MediaKind" => MediaKinds, "Section" => Sections, _ => Locations };
                var picker = new ComboBox { ItemsSource = choices.Select(x => new { x.Value, x.Label }), DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = rule.Value, Width = 190, Margin = new Thickness(5, 0, 0, 0) };
                picker.SelectionChanged += (_, _) => { rule.Value = (string)picker.SelectedValue; if (rule.Field == "MediaKind" && rule.SourceLibraryId.Length == 0) rule.SourceLibraryId = mediaKindLibrary; }; row.Children.Add(picker);
            }
            else if (rule.Field is "Rating" or "Compilation")
                row.Children.Add(BuildChoice(rule, rule.Field == "Rating" ? Ratings : Compilations));
            else if (rule.Field == "DurationMs")
                row.Children.Add(BuildScaled(rule, "m:ss", FormatTime, ParseTime));
            else if (rule.Field == "FileSizeBytes")
                row.Children.Add(BuildScaled(rule, "MB", FormatMegabytes, ParseMegabytes));
            else if (rule.Operator is "isAfter" or "isBefore")
                row.Children.Add(BuildDate(rule));
            else if (rule.Operator is "withinLast" or "notWithinLast")
                row.Children.Add(BuildRelativeDate(rule));
            else
            {
                if (new[] { "Title", "Artist", "AlbumArtist", "Album", "Genre", "Composer", "Grouping", "Year" }.Contains(rule.Field))
                {
                    var value = new ComboBox { IsEditable = true, IsTextSearchEnabled = true, Text = rule.Value, Width = 190, Margin = new Thickness(5, 0, 0, 0) };
                    var suggested = rule.Field; Dialogs.SuggestTypedValues(value, () => suggestions(suggested).Where(x => x != "Unknown"));
                    value.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => rule.Value = value.Text));
                    value.SelectionChanged += (_, _) => { if (value.SelectedItem is string selected) rule.Value = selected; };
                    row.Children.Add(value);
                }
                else
                {
                    var value = new TextBox { Text = rule.Value, Width = 190, Margin = new Thickness(5, 0, 0, 0) }; row.Children.Add(value); value.TextChanged += (_, _) => rule.Value = value.Text;
                    if (rule.Field is "BitRate" or "SampleRate") row.Children.Add(Suffix(rule.Field == "BitRate" ? "kbps" : "Hz"));
                }
            }
            if (!readOnly) AddButton(row, "−", () => { group.Rules.Remove(rule); Render(); });
        }
        foreach (var child in group.Groups.ToArray()) body.Children.Add(BuildGroup(child, group));
        return box;
    }
    private FrameworkElement BuildLimit()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var limit = query.SelectionLimit ?? new SmartLimit();
        var enabled = new CheckBox { Content = "Limit to", IsChecked = query.SelectionLimit != null, VerticalAlignment = VerticalAlignment.Center }; row.Children.Add(enabled);
        var amount = new TextBox { Text = limit.Value.ToString(System.Globalization.CultureInfo.CurrentCulture), Width = 60, Margin = new Thickness(6, 0, 0, 0) }; row.Children.Add(amount);
        var unit = new ComboBox { ItemsSource = SmartLimit.Units, SelectedItem = limit.Unit, Width = 80, Margin = new Thickness(5, 0, 0, 0) }; row.Children.Add(unit);
        row.Children.Add(new TextBlock { Text = "selected by", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
        var selection = new ComboBox { ItemsSource = SmartLimit.Selections.Select(x => new { x.Value, x.Label }), DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = limit.Selection, Width = 170, Margin = new Thickness(5, 0, 0, 0) }; row.Children.Add(selection);
        var randomNote = new TextBlock { Text = "keeps its songs until you refresh the selection", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) }; row.Children.Add(randomNote);
        void Update()
        {
            amount.IsEnabled = unit.IsEnabled = selection.IsEnabled = enabled.IsChecked == true;
            limit.Selection = (string)selection.SelectedValue;
            randomNote.Visibility = limit.Selection == "random" ? Visibility.Visible : Visibility.Collapsed;
            limit.Value = long.TryParse(amount.Text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.CurrentCulture, out var value) ? value : 0;
            limit.Unit = (string)unit.SelectedItem;
            query.SelectionLimit = enabled.IsChecked == true ? limit : null;
        }
        enabled.Click += (_, _) => Update(); amount.TextChanged += (_, _) => Update(); unit.SelectionChanged += (_, _) => Update(); selection.SelectionChanged += (_, _) => Update();
        Update();
        return row;
    }
    private static readonly (string Value, string Label)[] Ratings = { ("0", "no rating"), ("20", "★"), ("40", "★★"), ("60", "★★★"), ("80", "★★★★"), ("100", "★★★★★") };
    private static readonly (string Value, string Label)[] Compilations = { ("1", "yes"), ("0", "no") };
    private static bool IsText(string field) => AllowedOperators(field).Contains("contains");
    private static TextBlock Suffix(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
    private static UIElement BuildChoice(SmartRule rule, (string Value, string Label)[] choices)
    {
        // Imported ratings can fall between whole stars; keep such a value selectable rather than losing it.
        var items = choices.ToList();
        if (rule.Value.Length > 0 && !items.Any(x => x.Value == rule.Value)) items.Add((rule.Value, rule.Field == "Rating" ? $"{rule.Value} of 100" : rule.Value));
        var picker = new ComboBox { ItemsSource = items.Select(x => new { x.Value, x.Label }), DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = rule.Value, Width = 190, Margin = new Thickness(5, 0, 0, 0) };
        picker.SelectionChanged += (_, _) => rule.Value = (string)picker.SelectedValue;
        return picker;
    }
    /// <summary>Shows a stored number in friendlier units. The stored value changes only when the text is edited, so an untouched value is never rounded.</summary>
    private static UIElement BuildScaled(SmartRule rule, string unit, Func<long, string> format, Func<string, long?> parse)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var text = new TextBox { Text = long.TryParse(rule.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var stored) ? format(stored) : "", Width = 190, Margin = new Thickness(5, 0, 0, 0) };
        text.TextChanged += (_, _) => rule.Value = parse(text.Text.Trim()) is { } value ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        row.Children.Add(text); row.Children.Add(Suffix(unit));
        return row;
    }
    private static string FormatTime(long ms)
    {
        var time = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        var text = time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";
        return time.Milliseconds == 0 ? text : text + "." + time.Milliseconds.ToString("000", System.Globalization.CultureInfo.InvariantCulture);
    }
    /// <summary>Reads "m:ss" or "h:mm:ss", with optional fractional seconds, as milliseconds.</summary>
    private static long? ParseTime(string text)
    {
        var parts = text.Split(':');
        if (parts.Length is not (2 or 3) || !decimal.TryParse(parts[^1], System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var seconds) || seconds >= 60) return null;
        var whole = parts[..^1].Select(p => int.TryParse(p, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : -1).ToArray();
        if (whole.Any(n => n < 0) || (whole.Length == 2 && whole[1] >= 60)) return null;
        var minutes = whole.Length == 2 ? whole[0] * 60L + whole[1] : whole[0];
        return checked(minutes * 60_000 + (long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero));
    }
    private static string FormatMegabytes(long bytes) => (bytes / 1048576d).ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);
    private static long? ParseMegabytes(string text) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var mb) && mb >= 0 && mb < long.MaxValue / 1048576d ? (long)Math.Round(mb * 1048576, MidpointRounding.AwayFromZero) : null;
    // iTunes stores "is after D" as the end of day D and "is before D" as its start, so the chosen day itself is excluded.
    private static DateTime? ParseDay(string value) => DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var date) ? date.UtcDateTime.Date : null;
    private static string DateValue(DateTime day, string op) =>
        new DateTimeOffset(DateTime.SpecifyKind(op == "isAfter" ? day.AddDays(1).AddSeconds(-1) : day, DateTimeKind.Utc)).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
    private static UIElement BuildDate(SmartRule rule)
    {
        var picker = new DatePicker { SelectedDate = ParseDay(rule.Value), Width = 190, Margin = new Thickness(5, 0, 0, 0) };
        picker.SelectedDateChanged += (_, _) => rule.Value = picker.SelectedDate is { } day ? DateValue(day.Date, rule.Operator) : "";
        return picker;
    }
    private static readonly (string Label, long Seconds)[] RelativeUnits = { ("weeks", 604_800), ("days", 86_400), ("hours", 3_600), ("minutes", 60), ("seconds", 1) };
    private static UIElement BuildRelativeDate(SmartRule rule)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        long.TryParse(rule.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seconds);
        // Show the largest unit that represents the stored number of seconds exactly.
        var initial = seconds > 0 ? RelativeUnits.First(u => seconds % u.Seconds == 0) : RelativeUnits[1];
        var amount = new TextBox { Text = seconds > 0 ? (seconds / initial.Seconds).ToString(System.Globalization.CultureInfo.CurrentCulture) : "", Width = 80, Margin = new Thickness(5, 0, 0, 0) }; row.Children.Add(amount);
        var unit = new ComboBox { ItemsSource = RelativeUnits.Select(u => u.Label), SelectedItem = initial.Label, Width = 105, Margin = new Thickness(5, 0, 0, 0) }; row.Children.Add(unit);
        void Update() => rule.Value = long.TryParse(amount.Text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.CurrentCulture, out var count) && count >= 0
            ? (count * RelativeUnits.First(u => u.Label == (string)unit.SelectedItem).Seconds).ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        amount.TextChanged += (_, _) => Update(); unit.SelectionChanged += (_, _) => Update();
        return row;
    }
    private static string[] AllowedOperators(string field) => field switch
    {
        "DateAdded" or "LastPlayed" => new[] { "isAfter", "isBefore", "withinLast", "notWithinLast" },
        "Playlist" or "MediaKind" or "Location" or "Section" => new[] { "is", "isNot" },
        "Compilation" => new[] { "is", "isNot" },
        "Year" or "Rating" or "PlayCount" or "SkipCount" or "DurationMs" or "FileSizeBytes" or "TrackNumber" or "DiscNumber" or "BitRate" or "SampleRate" or "BPM" => new[] { "is", "isNot", "greaterThan", "lessThan", "atLeast", "atMost" },
        _ => new[] { "contains", "doesNotContain", "is", "isNot", "startsWith", "endsWith" }
    };
    // Fields are named as in the song list's columns, and operators read as a sentence, as in iTunes.
    private static string Label(string value) => value switch
    {
        "DurationMs" => "Time", "FileSizeBytes" => "Size", "PlayCount" => "Plays", "SkipCount" => "Skips", "BPM" => "BPM",
        "greaterThan" => "is greater than", "lessThan" => "is less than", "atLeast" => "is at least", "atMost" => "is at most",
        "withinLast" => "is in the last", "notWithinLast" => "is not in the last",
        _ when Fields.Contains(value) => SentenceCase(System.Text.RegularExpressions.Regex.Replace(value, "(?<!^)([A-Z])", " $1")),
        _ => System.Text.RegularExpressions.Regex.Replace(value, "(?<!^)([A-Z])", " $1").ToLowerInvariant()
    };
    private static string SentenceCase(string words) => words[..1] + words[1..].ToLowerInvariant();
    private static void AddButton(Panel panel, string label, Action action)
    {
        var button = new Button { Content = label, Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 2, 6, 2) }; button.Click += (_, _) => action(); panel.Children.Add(button);
    }
}
