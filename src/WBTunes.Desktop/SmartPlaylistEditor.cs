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
        Owner = owner; Title = title; Width = 860; Height = 720; MinWidth = 700; MinHeight = 440; WindowStartupLocation = WindowStartupLocation.CenterOwner; WindowPlacement.Remember(this, "SmartPlaylist");
        // These lists scan the whole library (every title, for the default rule) and the rules are rebuilt after every change, so each field is read once.
        var known = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        this.suggestions = field => known.TryGetValue(field, out var list) ? list : known[field] = suggestions(field); query = existing; playlistOptions = playlists.Where(p => !p.IsFolder).ToArray(); query.RuleGroup ??= new SmartRuleGroup();
        mediaKindLibrary = playlists.FirstOrDefault(p => p.RawMetadata.Contains("\"Music\":true", StringComparison.Ordinal))?.LibraryId ?? "local";
        GlassCard.MakeFrameless(this, 6);
        var layout = new Grid(); Content = layout;
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); layout.RowDefinitions.Add(new RowDefinition()); layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var top = new StackPanel { Margin = new Thickness(28, 24, 28, 4) }; layout.Children.Add(top);
        top.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold });
        if (readOnlyNote != null) top.Children.Add(Muted(readOnlyNote, new Thickness(0, 6, 0, 0)));
        top.Children.Add(SectionLabel("Name", 18)); name.Text = playlistName; name.FontSize = 14; name.MinHeight = 38; name.IsReadOnly = readOnly; top.Children.Add(name);
        var scrolled = new StackPanel { Margin = new Thickness(28, 0, 28, 20) };
        scrolled.Children.Add(SectionLabel("Rules", 20)); scrolled.Children.Add(root);
        scrolled.Children.Add(SectionLabel("Limit", 22)); var limitRow = BuildLimit(); limitRow.IsEnabled = !readOnly; scrolled.Children.Add(limitRow);
        var scroller = new ScrollViewer { Content = scrolled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroller, 1); layout.Children.Add(scroller);
        var footer = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(24, 14, 24, 16) }; footer.SetResourceReference(Border.BorderBrushProperty, "Divider");
        Grid.SetRow(footer, 2); layout.Children.Add(footer);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; footer.Child = buttons;
        var cancel = new Button { Content = "Cancel", MinWidth = 96, IsCancel = true }; buttons.Children.Add(cancel);
        var save = new Button { Content = "Save", MinWidth = 96, IsDefault = true }; if (readOnly) cancel.Content = "Close"; else buttons.Children.Add(save);
        save.Click += (_, _) =>
        {
            if (PlaylistName.Length == 0) { MessageBox.Show(this, "Enter a playlist name."); return; }
            if (query.SelectionLimit is { Value: <= 0 }) { MessageBox.Show(this, "Enter a limit greater than zero."); return; }
            if (!ValidateGroup(query.RuleGroup!)) return; DialogResult = true;
        };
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
        // The outer group is a card; a nested group is a tinted panel inside it, so the nesting reads without hard outlines.
        var body = new StackPanel();
        var box = new Border { CornerRadius = new CornerRadius(parent == null ? 12 : 10), BorderThickness = new Thickness(1), Padding = parent == null ? new Thickness(16, 14, 16, 12) : new Thickness(14, 12, 12, 10), Margin = new Thickness(0, parent == null ? 0 : 10, 0, 0), Child = body };
        box.SetResourceReference(Border.BackgroundProperty, "SubtleBackground"); box.SetResourceReference(Border.BorderBrushProperty, "Border");
        var header = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 4) }; body.Children.Add(header);
        if (parent != null && !readOnly)
        {
            var remove = IconButton("\uE74D", "Remove group", () => { parent.Groups.Remove(group); Render(); }); DockPanel.SetDock(remove, Dock.Right); header.Children.Add(remove);
        }
        header.Children.Add(new TextBlock { Text = "Match", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        var bar = new Border { Style = (Style)FindResource("SegmentedBar"), VerticalAlignment = VerticalAlignment.Center }; header.Children.Add(bar);
        var matchChoices = new StackPanel { Orientation = Orientation.Horizontal }; bar.Child = matchChoices;
        var groupName = "SmartMatch" + Guid.NewGuid().ToString("N");
        foreach (var choice in new[] { "all", "any" })
        {
            var option = new RadioButton { Content = choice, GroupName = groupName, IsChecked = group.Match == choice, Style = (Style)FindResource("SegmentButton"), MinWidth = 52 };
            option.Checked += (_, _) => group.Match = choice; matchChoices.Children.Add(option);
        }
        header.Children.Add(Muted(parent == null ? "of the following rules" : "of these rules", new Thickness(10, 0, 0, 0)));
        foreach (var rule in group.Rules.ToArray())
        {
            // Fixed columns line every rule up under the one above it.
            var row = new Grid { Margin = new Thickness(0, 8, 0, 0) }; body.Children.Add(row);
            foreach (var width in new[] { 150d, 8, 160, 8, -1, 4, 36 }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = width < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width), MinWidth = width < 0 ? 160 : 0 });
            void Place(UIElement element, int column) { Grid.SetColumn(element, column); row.Children.Add(element); }
            var field = new ComboBox { ItemsSource = Fields.Select(x => new { Value = x, Label = Label(x) }), DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = rule.Field }; Place(field, 0);
            field.SelectionChanged += (_, _) =>
            {
                // A typed value carries over only between text fields; other fields need a value of their own kind.
                var wasText = IsText(rule.Field); rule.Field = (string)field.SelectedValue; rule.Operator = AllowedOperators(rule.Field)[0];
                if (!wasText || !IsText(rule.Field)) rule.Value = "";
                Render();
            };
            var op = new ComboBox { ItemsSource = AllowedOperators(rule.Field).Select(x => new { Value = x, Label = Label(x) }), DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = rule.Operator }; Place(op, 2);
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
                var cell = new DockPanel(); Place(cell, 4);
                var picker = new ComboBox { ItemsSource = playlistOptions, DisplayMemberPath = "Name", SelectedItem = playlistOptions.FirstOrDefault(p => p.LibraryId == rule.SourceLibraryId && p.PersistentId == rule.Value) };
                picker.SelectionChanged += (_, _) => { if (picker.SelectedItem is Playlist p) { rule.SourceLibraryId = p.LibraryId; rule.Value = p.PersistentId; } };
                // Say why a reference can't be followed, because saving such a rule is refused.
                var target = picker.SelectedItem as Playlist;
                var problem = target == null && rule.Value.Length > 0 ? "Missing playlist or folder" : target is { IsSmart: true, SmartQueryJson: "" } ? "Saved songs only" : null;
                if (problem != null)
                {
                    var warning = new TextBlock { Text = problem, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
                    warning.SetResourceReference(TextBlock.ForegroundProperty, "DangerText"); DockPanel.SetDock(warning, Dock.Right); cell.Children.Add(warning);
                }
                cell.Children.Add(picker);
            }
            else if (rule.Field is "MediaKind" or "Location" or "Section")
            {
                var choices = rule.Field switch { "MediaKind" => MediaKinds, "Section" => Sections, _ => Locations };
                var picker = new ComboBox { ItemsSource = choices.Select(x => new { x.Value, x.Label }), DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = rule.Value };
                picker.SelectionChanged += (_, _) => { rule.Value = (string)picker.SelectedValue; if (rule.Field == "MediaKind" && rule.SourceLibraryId.Length == 0) rule.SourceLibraryId = mediaKindLibrary; }; Place(picker, 4);
            }
            else if (rule.Field is "Rating" or "Compilation")
                Place(BuildChoice(rule, rule.Field == "Rating" ? Ratings : Compilations), 4);
            else if (rule.Field == "DurationMs")
                Place(BuildScaled(rule, "m:ss", FormatTime, ParseTime), 4);
            else if (rule.Field == "FileSizeBytes")
                Place(BuildScaled(rule, "MB", FormatMegabytes, ParseMegabytes), 4);
            else if (rule.Operator is "isAfter" or "isBefore")
                Place(BuildDate(rule), 4);
            else if (rule.Operator is "withinLast" or "notWithinLast")
                Place(BuildRelativeDate(rule), 4);
            else
            {
                if (new[] { "Title", "Artist", "AlbumArtist", "Album", "Genre", "Composer", "Grouping", "Year" }.Contains(rule.Field))
                {
                    var value = new ComboBox { IsEditable = true, IsTextSearchEnabled = true, Text = rule.Value };
                    var suggested = rule.Field; Dialogs.SuggestTypedValues(value, () => suggestions(suggested).Where(x => x != "Unknown"));
                    value.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => rule.Value = value.Text));
                    value.SelectionChanged += (_, _) => { if (value.SelectedItem is string selected) rule.Value = selected; };
                    Place(value, 4);
                }
                else
                {
                    var value = new TextBox { Text = rule.Value }; value.TextChanged += (_, _) => rule.Value = value.Text;
                    Place(rule.Field is "BitRate" or "SampleRate" ? WithSuffix(value, rule.Field == "BitRate" ? "kbps" : "Hz") : value, 4);
                }
            }
            if (!readOnly) Place(IconButton("\uE711", "Remove rule", () => { group.Rules.Remove(rule); Render(); }), 6);
        }
        if (group.Rules.Count == 0 && group.Groups.Count == 0) body.Children.Add(Muted("No rules yet, so this group matches every song.", new Thickness(0, 10, 0, 2)));
        foreach (var child in group.Groups.ToArray()) body.Children.Add(BuildGroup(child, group));
        if (!readOnly)
        {
            var adders = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 2) }; body.Children.Add(adders);
            adders.Children.Add(AddButton("Add rule", () => { group.Rules.Add(new SmartRule()); Render(); }));
            adders.Children.Add(AddButton("Add group", () => { group.Groups.Add(new SmartRuleGroup()); Render(); }));
        }
        return box;
    }
    private FrameworkElement BuildLimit()
    {
        var card = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(16, 14, 16, 14) };
        card.SetResourceReference(Border.BackgroundProperty, "SubtleBackground"); card.SetResourceReference(Border.BorderBrushProperty, "Border");
        var stack = new StackPanel(); card.Child = stack;
        var row = new WrapPanel { Orientation = Orientation.Horizontal }; stack.Children.Add(row);
        var limit = query.SelectionLimit ?? new SmartLimit();
        var enabled = new CheckBox { Content = "Limit to", IsChecked = query.SelectionLimit != null, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) }; row.Children.Add(enabled);
        var amount = new TextBox { Text = limit.Value.ToString(System.Globalization.CultureInfo.CurrentCulture), Width = 72, HorizontalContentAlignment = HorizontalAlignment.Right }; row.Children.Add(amount);
        var unit = new ComboBox { ItemsSource = SmartLimit.Units, SelectedItem = limit.Unit, Width = 110, Margin = new Thickness(8, 0, 0, 0) }; row.Children.Add(unit);
        row.Children.Add(new TextBlock { Text = "selected by", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) });
        var selection = new ComboBox { ItemsSource = SmartLimit.Selections.Select(x => new { x.Value, x.Label }), DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = limit.Selection, Width = 200 }; row.Children.Add(selection);
        var randomNote = Muted("A random pick keeps its songs until you refresh the selection.", new Thickness(30, 10, 0, 0)); stack.Children.Add(randomNote);
        void Update()
        {
            amount.IsEnabled = unit.IsEnabled = selection.IsEnabled = enabled.IsChecked == true;
            limit.Selection = (string)selection.SelectedValue;
            randomNote.Visibility = enabled.IsChecked == true && limit.Selection == "random" ? Visibility.Visible : Visibility.Collapsed;
            limit.Value = long.TryParse(amount.Text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.CurrentCulture, out var value) ? value : 0;
            limit.Unit = (string)unit.SelectedItem;
            query.SelectionLimit = enabled.IsChecked == true ? limit : null;
        }
        enabled.Click += (_, _) => Update(); amount.TextChanged += (_, _) => Update(); unit.SelectionChanged += (_, _) => Update(); selection.SelectionChanged += (_, _) => Update();
        Update();
        return card;
    }
    private static readonly (string Value, string Label)[] Ratings = { ("0", "no rating"), ("20", "★"), ("40", "★★"), ("60", "★★★"), ("80", "★★★★"), ("100", "★★★★★") };
    private static readonly (string Value, string Label)[] Compilations = { ("1", "yes"), ("0", "no") };
    private static bool IsText(string field) => AllowedOperators(field).Contains("contains");
    private static TextBlock Suffix(string text)
    {
        var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0) }; block.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        return block;
    }
    /// <summary>A value box with its unit after it, the box taking the rest of the width.</summary>
    private static DockPanel WithSuffix(UIElement value, string unit)
    {
        var cell = new DockPanel(); var suffix = Suffix(unit); DockPanel.SetDock(suffix, Dock.Right); cell.Children.Add(suffix); cell.Children.Add(value);
        return cell;
    }
    private static TextBlock Muted(string text, Thickness margin)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = margin }; block.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        return block;
    }
    private static TextBlock SectionLabel(string text, double top)
    {
        var block = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, top, 0, 8) }; block.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        return block;
    }
    private static UIElement BuildChoice(SmartRule rule, (string Value, string Label)[] choices)
    {
        // Imported ratings can fall between whole stars; keep such a value selectable rather than losing it.
        var items = choices.ToList();
        if (rule.Value.Length > 0 && !items.Any(x => x.Value == rule.Value)) items.Add((rule.Value, rule.Field == "Rating" ? $"{rule.Value} of 100" : rule.Value));
        var picker = new ComboBox { ItemsSource = items.Select(x => new { x.Value, x.Label }), DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = rule.Value };
        picker.SelectionChanged += (_, _) => rule.Value = (string)picker.SelectedValue;
        return picker;
    }
    /// <summary>Shows a stored number in friendlier units. The stored value changes only when the text is edited, so an untouched value is never rounded.</summary>
    private static UIElement BuildScaled(SmartRule rule, string unit, Func<long, string> format, Func<string, long?> parse)
    {
        var text = new TextBox { Text = long.TryParse(rule.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var stored) ? format(stored) : "" };
        text.TextChanged += (_, _) => rule.Value = parse(text.Text.Trim()) is { } value ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        return WithSuffix(text, unit);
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
        var picker = new DatePicker { SelectedDate = ParseDay(rule.Value) };
        picker.SelectedDateChanged += (_, _) => rule.Value = picker.SelectedDate is { } day ? DateValue(day.Date, rule.Operator) : "";
        return picker;
    }
    private static readonly (string Label, long Seconds)[] RelativeUnits = { ("weeks", 604_800), ("days", 86_400), ("hours", 3_600), ("minutes", 60), ("seconds", 1) };
    private static UIElement BuildRelativeDate(SmartRule rule)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) }); row.ColumnDefinitions.Add(new ColumnDefinition());
        long.TryParse(rule.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seconds);
        // Show the largest unit that represents the stored number of seconds exactly.
        var initial = seconds > 0 ? RelativeUnits.First(u => seconds % u.Seconds == 0) : RelativeUnits[1];
        var amount = new TextBox { Text = seconds > 0 ? (seconds / initial.Seconds).ToString(System.Globalization.CultureInfo.CurrentCulture) : "", HorizontalContentAlignment = HorizontalAlignment.Right }; row.Children.Add(amount);
        var unit = new ComboBox { ItemsSource = RelativeUnits.Select(u => u.Label), SelectedItem = initial.Label }; Grid.SetColumn(unit, 2); row.Children.Add(unit);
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
    /// <summary>A small neutral filled button with a plus, like the app's other secondary buttons. Its accessible name is the plain label.</summary>
    private static Button AddButton(string label, Action action)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var plus = new TextBlock { Text = "", FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) };
        plus.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont"); content.Children.Add(plus);
        content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Content = content, Margin = new Thickness(0, 0, 8, 0), MinHeight = 28, Padding = new Thickness(11, 0, 13, 0), FontSize = 12 };
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        button.Click += (_, _) => action();
        return button;
    }
    private Button IconButton(string glyph, string tip, Action action)
    {
        var button = new Button { Content = glyph, ToolTip = tip, Style = (Style)FindResource("IconButton"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        System.Windows.Automation.AutomationProperties.SetName(button, tip); button.Click += (_, _) => action();
        return button;
    }
}
