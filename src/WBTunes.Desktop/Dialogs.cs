using System.Windows;
using System.Windows.Controls;
using WBTunes.Core;
namespace WBTunes.Desktop;
internal static class Dialogs
{
    public static bool? RemoveFromLibrary(Window owner, string question)
    {
        var card = new GlassCard(owner, question, 500) { Window = { Title = "Remove from library" } };
        card.AddText("You can keep the audio files where they are, or move them to the Recycle Bin.");
        bool? result = null;
        card.AddButton("Cancel", () => card.Window.Close(), cancel: true);
        card.AddButton("Keep files", () => { result = false; card.Window.Close(); }, primary: true);
        card.AddButton("Move to Recycle Bin", () => { result = true; card.Window.Close(); }, danger: true);
        card.Window.ShowDialog();
        return result;
    }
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
    /// <summary>Asks what to do with remote tracks already in the library. Returns null to cancel the whole copy.</summary>
    public static WBTunes.Audio.SharedDuplicateAction? SharedDuplicates(Window owner, IReadOnlyList<string> titles, int total)
    {
        const int shown = 6;
        var heading = titles.Count == 1 && total == 1 ? "This track is already in your library" : $"{titles.Count:N0} of the {total:N0} tracks you're copying are already in your library";
        var card = new GlassCard(owner, heading, 520) { Window = { Title = "Already in your library" } };
        // The titles sit in a quiet block of their own, as a list rather than a sentence.
        var list = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 10) };
        list.SetResourceReference(Border.BackgroundProperty, "SubtleBackground");
        var names = new StackPanel(); list.Child = names;
        foreach (var title in titles.Take(shown)) { var line = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis }; line.SetResourceReference(TextBlock.ForegroundProperty, "TextBody"); names.Children.Add(line); }
        if (titles.Count > shown) { var more = new TextBlock { Text = $"and {titles.Count - shown:N0} more" }; more.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted"); names.Children.Add(more); }
        card.Body.Children.Add(list);
        card.AddText("Overwrite replaces your file and song details with the shared version but keeps your rating, plays and playlists. Add as new copy keeps yours and adds a second track. Keep existing copies nothing for these tracks.");
        WBTunes.Audio.SharedDuplicateAction? result = null;
        void Add(string label, WBTunes.Audio.SharedDuplicateAction? action, bool isDefault = false) => card.AddButton(label, () => { result = action; card.Window.Close(); }, primary: isDefault, cancel: action == null);
        Add("Cancel", null); Add("Overwrite", WBTunes.Audio.SharedDuplicateAction.Overwrite); Add("Add as new copy", WBTunes.Audio.SharedDuplicateAction.AddCopy); Add("Keep existing", WBTunes.Audio.SharedDuplicateAction.KeepExisting, isDefault: true);
        card.Window.ShowDialog();
        return result;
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
    /// <summary>What Find and Replace changes: <see cref="Find"/> becomes <see cref="Replace"/> wherever it appears in one field.</summary>
    internal sealed record FindReplaceRequest(string Field, string Find, string Replace, bool MatchCase)
    {
        public string Apply(string text) => Find.Length == 0 ? text : text.Replace(Find, Replace, MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }
    // The field and Match case are kept for the next time, since a cleanup usually runs over several albums.
    static string? findReplaceField; static bool findReplaceMatchCase;
    /// <summary>Asks what to find and replace in one field of the songs, showing as it is typed how many songs would change.</summary>
    public static FindReplaceRequest? FindReplace(Window owner, IReadOnlyList<Track> tracks, (string Property, string Label)[] fields)
    {
        var card = new GlassCard(owner, "Find and replace", 480) { Window = { Title = "Find and replace" } };
        card.AddText(tracks.Count == 1 ? $"In “{tracks[0].Title}”" : $"In {tracks.Count:N0} selected songs", 6);
        TextBlock Label(string text) { var label = new TextBlock { Text = text, Margin = new Thickness(0, 10, 0, 5) }; label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary"); return label; }
        var field = new ComboBox { ItemsSource = fields.Select(f => f.Label).ToArray(), SelectedIndex = Math.Max(0, Array.FindIndex(fields, f => f.Property == findReplaceField)) };
        var find = new TextBox(); var replace = new TextBox();
        var matchCase = new CheckBox { Content = "Match case", IsChecked = findReplaceMatchCase, Margin = new Thickness(0, 12, 0, 0) };
        var preview = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new Thickness(0, 14, 0, 0) };
        preview.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        card.Body.Children.Add(Label("Field")); card.Body.Children.Add(field);
        card.Body.Children.Add(Label("Find")); card.Body.Children.Add(find);
        card.Body.Children.Add(Label("Replace with")); card.Body.Children.Add(replace);
        card.Body.Children.Add(matchCase); card.Body.Children.Add(preview);
        FindReplaceRequest Request() => new(fields[Math.Max(0, field.SelectedIndex)].Property, find.Text, replace.Text, matchCase.IsChecked == true);
        FindReplaceRequest? result = null;
        card.AddButton("Cancel", () => card.Window.Close(), cancel: true);
        var apply = card.AddButton("Replace", () => { result = Request(); card.Window.Close(); }, primary: true);
        void Update()
        {
            var request = Request(); var property = typeof(Track).GetProperty(request.Field)!;
            var changes = request.Find.Length == 0 ? Array.Empty<(string Before, string After)>()
                : tracks.Select(t => (string)property.GetValue(t)!).Select(before => (Before: before, After: request.Apply(before))).Where(c => c.After != c.Before).ToArray();
            apply.IsEnabled = changes.Length > 0;
            preview.Text = request.Find.Length == 0 ? "Type the text to find."
                : changes.Length == 0 ? $"No {fields[Math.Max(0, field.SelectedIndex)].Label.ToLowerInvariant()} contains “{request.Find}”."
                : (tracks.Count == 1 ? "" : $"Changes {changes.Length:N0} of {tracks.Count:N0} songs, for example:\n") + $"{changes[0].Before}  →  {(changes[0].After.Length == 0 ? "(empty)" : changes[0].After)}";
        }
        field.SelectionChanged += (_, _) => Update(); find.TextChanged += (_, _) => Update(); replace.TextChanged += (_, _) => Update();
        matchCase.Checked += (_, _) => Update(); matchCase.Unchecked += (_, _) => Update();
        find.Loaded += (_, _) => find.Focus();
        Update();
        card.Window.ShowDialog();
        if (result != null) { findReplaceField = result.Field; findReplaceMatchCase = result.MatchCase; }
        return result;
    }
    internal sealed record TrackDetailsResult(string[] Values, bool ArtworkChanged, byte[]? Artwork, bool LyricsChanged, string Lyrics, int Move = 0);
    /// <summary>The fewest letters typed before an editable box suggests values.</summary>
    internal const int SuggestAfterLetters = 2;
    /// <summary>Makes an editable box suggest the values that start with what has been typed, once <see cref="SuggestAfterLetters"/> letters are typed; the list
    /// opens by itself. A library has hundreds of thousands of titles, too many to list, so <paramref name="values"/> is read only when first needed.</summary>
    internal static void SuggestTypedValues(ComboBox box, Func<IEnumerable<string>> values)
    {
        // The pulldown creates rows only as they scroll into view, so a long list opens quickly.
        box.StaysOpenOnEdit = true; box.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
        VirtualizingPanel.SetIsVirtualizing(box, true); VirtualizingPanel.SetVirtualizationMode(box, VirtualizationMode.Recycling);
        TextBox? Editor() => box.Template?.FindName("PART_EditableTextBox", box) as TextBox;
        string[]? all = null; string? listed = null; var updating = false;
        void List(string prefix)
        {
            if (prefix.Length < SuggestAfterLetters) prefix = "";
            if (prefix == listed) return;
            listed = prefix;
            // Replacing the list drops a selected value, which makes the box clear its text, so what was typed is put back.
            var editor = Editor(); var text = box.Text; var start = editor?.SelectionStart ?? 0; var length = editor?.SelectionLength ?? 0;
            updating = true;
            try
            {
                box.ItemsSource = prefix.Length == 0 ? Array.Empty<string>() : (all ??= values().Where(value => !string.IsNullOrWhiteSpace(value)).ToArray()).Where(value => value.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase)).ToArray();
                if (box.Text != text) box.Text = text;
                editor?.Select(start, length);
            }
            finally { updating = false; }
        }
        string? typed = null; var typing = false;
        box.PreviewTextInput += (_, _) => typing = true;
        box.PreviewKeyDown += (_, e) => typing = e.Key is System.Windows.Input.Key.Back or System.Windows.Input.Key.Delete;
        box.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) =>
        {
            // Choosing with the arrow keys also changes the text, and shouldn't narrow the list being browsed.
            if (!typing || updating) return;
            // Typing completes the text with a selected remainder, which isn't part of what was typed. It has to be read now, because opening the list selects all the text.
            box.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
            {
                var editor = Editor(); var text = box.Text;
                typed = editor is { SelectionLength: > 0, SelectionStart: > 0 } && editor.SelectionStart + editor.SelectionLength == text.Length ? text[..editor.SelectionStart] : text;
                List(typed);
                var open = box.Items.Count > 0 && box.IsKeyboardFocusWithin;
                if (open == box.IsDropDownOpen) return;
                // Opening the list selects all the text, which the next letter typed would replace, so the caret goes back where it was.
                var start = editor?.SelectionStart ?? 0; var length = editor?.SelectionLength ?? 0;
                box.IsDropDownOpen = open;
                if (open) box.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => Editor()?.Select(start, length));
            });
        }));
        // Up and Down move through the open list, filling the box with each value in turn, and Enter keeps it. The editable box's own arrow
        // handling goes nowhere while the caret is in its text, and the box handles the keys before its own handlers see them, so they're taken
        // at the window, on the way down to the box.
        void Arrow(object? sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key is not (System.Windows.Input.Key.Down or System.Windows.Input.Key.Up) || System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None) return;
            if (!box.IsKeyboardFocusWithin || !box.IsDropDownOpen || box.Items.Count == 0) return;
            e.Handled = true;
            var index = box.SelectedIndex < 0 || !string.Equals(box.Text, box.SelectedItem as string, StringComparison.CurrentCulture)
                ? (e.Key == System.Windows.Input.Key.Down ? 0 : box.Items.Count - 1)
                : Math.Clamp(box.SelectedIndex + (e.Key == System.Windows.Input.Key.Down ? 1 : -1), 0, box.Items.Count - 1);
            typing = false; updating = true;
            try { box.SelectedIndex = index; var value = (string)box.Items[index]; if (box.Text != value) box.Text = value; Editor()?.SelectAll(); }
            finally { updating = false; }
            // The list creates rows only as they scroll into view, so it is scrolled by position rather than by row.
            if (box.Template?.FindName("PART_Popup", box) is System.Windows.Controls.Primitives.Popup { Child: { } child } && FindPanel(child) is { } panel) panel.BringIndexIntoViewPublic(index);
            else (box.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement)?.BringIntoView();
        }
        static VirtualizingStackPanel? FindPanel(DependencyObject node)
        {
            if (node is VirtualizingStackPanel { IsItemsHost: true } found) return found;
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++) if (FindPanel(System.Windows.Media.VisualTreeHelper.GetChild(node, i)) is { } inner) return inner;
            return null;
        }
        Window? host = null;
        box.Loaded += (_, _) => { host?.RemoveHandler(UIElement.PreviewKeyDownEvent, (System.Windows.Input.KeyEventHandler)Arrow); host = Window.GetWindow(box); host?.AddHandler(UIElement.PreviewKeyDownEvent, (System.Windows.Input.KeyEventHandler)Arrow); };
        box.Unloaded += (_, _) => { host?.RemoveHandler(UIElement.PreviewKeyDownEvent, (System.Windows.Input.KeyEventHandler)Arrow); host = null; };
        box.DropDownOpened += (_, _) => { var text = box.Text; List(typed != null && text.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase) ? typed : text); };
        // Emptied once closed, so the box doesn't complete a single typed letter from the last list.
        box.DropDownClosed += (_, _) => { typing = false; typed = null; List(""); };
    }
    /// <summary>The song Song Info moves on to, and where that leaves it in the list.</summary>
    /// <summary>Where Song Info was last left. The main window loads it from settings and saves it again through <see cref="SongInfoPlacementSaved"/>.</summary>
    internal static SavedWindowPlacement? SongInfoPlacement;
    internal static Action<SavedWindowPlacement>? SongInfoPlacementSaved;
    internal sealed record SongInfoStep(IReadOnlyList<Track> Tracks, (string Label, string Value)[] Fields, bool CanPrevious, bool CanNext);
    /// <summary>Opens Song Info. Previous and Next call step, which saves and returns the neighbor (or null to stay), and the same window then shows that song.</summary>
    public static TrackDetailsResult? TrackDetails(Window owner, IReadOnlyList<Track> tracks, (string Label, string Value)[] fields, Func<string, IReadOnlyList<string>> suggestions, bool openArtwork = false, bool canPrevious = false, bool canNext = false, Func<TrackDetailsResult, Task<SongInfoStep?>>? step = null)
    {
        var window = new Window { Owner = owner, Title = tracks.Count == 1 ? "Song Info" : $"Edit {tracks.Count:N0} Songs", Width = 540, Height = 760, MinWidth = 500, MinHeight = 590, WindowStartupLocation = SongInfoPlacement == null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.Manual };
        // Song Info opens where it was last left, at the size it was left.
        window.SourceInitialized += (_, _) => { if (!WindowPlacement.Apply(window, SongInfoPlacement)) window.WindowStartupLocation = WindowStartupLocation.CenterOwner; };
        window.Closing += (_, _) => { if (WindowPlacement.Read(window) is { } placement) { SongInfoPlacement = placement; SongInfoPlacementSaved?.Invoke(placement); } };
        // As in iTunes, moving into a field by tabbing or clicking selects its text so typing replaces it; a second click places the caret. The editable boxes set
        // their own selection as they take focus, so this waits for that.
        window.AddHandler(UIElement.GotKeyboardFocusEvent, new System.Windows.Input.KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.NewFocus is TextBox box) box.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => { if (box.IsKeyboardFocused) box.SelectAll(); });
        }));
        window.PreviewMouseLeftButtonDown += (_, e) =>
        {
            var node = e.OriginalSource as DependencyObject;
            while (node != null && node is not TextBox) node = node is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            if (node is not TextBox { IsKeyboardFocusWithin: false, IsEnabled: true } field) return;
            // Taking the press keeps the click from moving the caret into the text just selected.
            field.Focus(); e.Handled = true;
        };
        // These lists scan the whole library, so moving between songs reuses them.
        var known = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        IReadOnlyList<string> Suggestions(string field) => known.TryGetValue(field, out var list) ? list : known[field] = suggestions(field);
        TrackDetailsResult? accepted = null; var stepping = false; SongInfoContent content = null!;
        void Refocus(string? label)
        {
            if (label != null && content.Boxes.TryGetValue(label, out var target))
                window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => { if (target.IsEnabled) target.Focus(); if (target is TextBox box) box.SelectAll(); });
        }
        async void Step(TrackDetailsResult request)
        {
            if (stepping || step == null) return;
            stepping = true;
            var focused = content.Boxes.FirstOrDefault(pair => pair.Value.IsKeyboardFocusWithin).Key; var tab = content.Tabs.SelectedIndex;
            content.Root.IsEnabled = false;
            SongInfoStep? next = null;
            try { next = await step(request); }
            catch (Exception ex) { MessageBox.Show(window, ex.Message, "Song Info"); }
            stepping = false;
            if (!window.IsVisible) return;
            if (next == null) content.Root.IsEnabled = true;
            else content = BuildSongInfo(window, next.Tracks, next.Fields, Suggestions, false, next.CanPrevious, next.CanNext, tab, result => accepted = result, Step);
            Refocus(focused);
        }
        content = BuildSongInfo(window, tracks, fields, Suggestions, openArtwork, canPrevious, canNext, null, result => accepted = result, Step);
        return window.ShowDialog() == true ? accepted : null;
    }
    sealed record SongInfoContent(UIElement Root, TabControl Tabs, Dictionary<string, FrameworkElement> Boxes);
    static SongInfoContent BuildSongInfo(Window window, IReadOnlyList<Track> tracks, (string Label, string Value)[] fields, Func<string, IReadOnlyList<string>> suggestions, bool openArtwork, bool canPrevious, bool canNext, int? tab, Action<TrackDetailsResult> accept, Action<TrackDetailsResult> requestStep)
    {
        Func<int, TrackDetailsResult> collect = null!;
        var root = new DockPanel();
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(24, 20, 24, 14) };
        var cover = new System.Windows.Controls.Image { Width = 64, Height = 64, Margin = new Thickness(0, 0, 16, 0), Stretch = System.Windows.Media.Stretch.UniformToFill, Clip = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, 64, 64), 8, 8) };
        // Selections share one artwork when every file holds identical image bytes (or none); larger selections skip the comparison.
        const int SharedArtworkLimit = 200;
        byte[]? artwork = null; var artworkChanged = false; var artworkVaries = tracks.Count > 1;
        if (tracks.Count <= SharedArtworkLimit)
        {
            try
            {
                var first = WBTunes.Audio.AudioTagWriter.ReadArtwork(tracks[0].Location);
                var shared = tracks.Skip(1).All(track => WBTunes.Audio.AudioTagWriter.ReadArtwork(track.Location) is var next && (first == null ? next == null : next != null && first.AsSpan().SequenceEqual(next)));
                if (shared)
                {
                    artwork = first; artworkVaries = false;
                    if (first != null) { var bitmap = new System.Windows.Media.Imaging.BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bitmap.StreamSource = new System.IO.MemoryStream(first); bitmap.EndInit(); bitmap.Freeze(); cover.Source = bitmap; }
                }
            }
            catch { /* Artwork is optional and must not prevent editing metadata. */ }
        }
        DockPanel.SetDock(cover, Dock.Left); header.Children.Add(cover);
        var description = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        description.Children.Add(new TextBlock { Text = tracks.Count == 1 ? tracks[0].Title : $"{tracks.Count:N0} selected songs", FontSize = 18, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        string? Shared(Func<Track, string?> value) => tracks.Select(value).Distinct(StringComparer.Ordinal).Count() == 1 ? value(tracks[0]) : null;
        var byline = string.Join(" · ", new[] { Shared(track => track.Artist), Shared(track => track.Album) }.Where(line => !string.IsNullOrEmpty(line)));
        if (byline.Length > 0) { var text = new TextBlock { Text = byline, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) }; text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary"); description.Children.Add(text); }
        header.Children.Add(description); DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 14, 20, 20) };
        var save = new Button { Content = "OK", IsDefault = true, MinWidth = 84 }; save.Click += (_, _) => { accept(collect(0)); window.DialogResult = true; };
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 84 }); buttons.Children.Add(save);
        // Previous and Next save this song, like OK, then show its neighbor in the song list.
        StackPanel navigation; var navigationButtons = new Dictionary<string, FrameworkElement>(StringComparer.Ordinal);
        var footer = new DockPanel(); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        if (tracks.Count == 1)
        {
            navigation = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 14, 0, 20) }; DockPanel.SetDock(navigation, Dock.Left); footer.Children.Add(navigation);
            void AddStep(string label, string tip, int step, bool enabled)
            {
                var button = new Button { Content = label == "‹" ? "\uE76B" : "\uE76C", Style = (Style)Application.Current.FindResource("IconButton"), FontSize = 11, Margin = new Thickness(0, 0, 4, 0), ToolTip = tip, IsEnabled = enabled };
                System.Windows.Automation.AutomationProperties.SetName(button, tip);
                button.Click += (_, _) => requestStep(collect(step)); navigation.Children.Add(button); navigationButtons[tip] = button;
            }
            AddStep("‹", "Previous song", -1, canPrevious); AddStep("›", "Next song", 1, canNext);
        }
        footer.Children.Add(buttons);
        var tabs = new TabControl { Margin = new Thickness(24, 0, 24, 0) };
        var values = new Func<string>[fields.Length];
        var boxes = new Dictionary<string, FrameworkElement>(navigationButtons, StringComparer.Ordinal);
        var details = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) }); details.ColumnDefinitions.Add(new ColumnDefinition());
        void AddLabel(Grid grid, int row, string label)
        {
            var text = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 10, 4) }; text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            Grid.SetRow(text, row); grid.Children.Add(text);
        }
        TextBox MakeBox(int index)
        {
            var field = fields[index]; var box = new TextBox { Text = field.Value, Margin = new Thickness(0, 3, 0, 3), MinHeight = field.Label == "Comments" ? 60 : 32, AcceptsReturn = field.Label == "Comments", TextWrapping = field.Label == "Comments" ? TextWrapping.Wrap : TextWrapping.NoWrap };
            values[index] = () => box.Text; boxes[field.Label] = box; return box;
        }
        ComboBox MakeSuggestedBox(int index, string facet)
        {
            var box = new ComboBox { IsEditable = true, IsTextSearchEnabled = true, Text = fields[index].Value, Margin = new Thickness(0, 3, 0, 3), MinHeight = 32 };
            System.Windows.Automation.AutomationProperties.SetName(box, fields[index].Label);
            SuggestTypedValues(box, () => suggestions(facet));
            values[index] = () => box.Text;
            boxes[fields[index].Label] = box;
            return box;
        }
        int Index(string label) => Array.FindIndex(fields, f => f.Label == label);
        var order = new[] { "Title", "Artist", "Album", "Album artist", "Composer", "Grouping", "Genre", "Year", "Track number", "Disc number", "Part of a compilation", "Rating (0–100)", "Section", "Comments" };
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
            if (label == "Section")
            {
                // Which sidebar section shows the song. Changing it only updates the library; the audio file isn't touched.
                var field = fields[index]; var section = new ComboBox { Margin = new Thickness(0, 3, 0, 3), MinHeight = 24, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 160 };
                System.Windows.Automation.AutomationProperties.SetName(section, "Section");
                section.ToolTip = "Music appears in Songs, Albums and Discover. Audiobooks and voice memos have their own sections and are left out of music shuffles.";
                if (field.Value == "(Multiple values)") section.Items.Add(new ComboBoxItem { Content = field.Value, Tag = field.Value });
                foreach (var category in MediaCategories.All) section.Items.Add(new ComboBoxItem { Content = MediaCategories.Label(category), Tag = category });
                section.SelectedItem = section.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == field.Value) ?? section.Items[0];
                values[index] = () => (section.SelectedItem as ComboBoxItem)?.Tag as string ?? field.Value; boxes[label] = section;
                Grid.SetRow(section, row); Grid.SetColumn(section, 1); details.Children.Add(section); continue;
            }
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
        var artworkPage = new DockPanel { Margin = new Thickness(12), AllowDrop = true, Background = System.Windows.Media.Brushes.Transparent };
        var artworkActions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var chooseArtwork = new Button { Content = "Choose image…", Margin = new Thickness(0, 0, 8, 0) };
        var removeArtwork = new Button { Content = "Remove artwork" };
        artworkActions.Children.Add(chooseArtwork); artworkActions.Children.Add(removeArtwork);
        DockPanel.SetDock(artworkActions, Dock.Bottom); artworkPage.Children.Add(artworkActions);
        var artworkHint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) }; artworkHint.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        DockPanel.SetDock(artworkHint, Dock.Top); artworkPage.Children.Add(artworkHint);
        var artworkPreview = new System.Windows.Controls.Image { Stretch = System.Windows.Media.Stretch.Uniform, Source = cover.Source, Margin = new Thickness(10) };
        var artworkEmpty = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20) }; artworkEmpty.SetResourceReference(TextBlock.ForegroundProperty, "TextFaint");
        var artworkFrame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = new Grid { Children = { artworkEmpty, artworkPreview } } };
        artworkFrame.SetResourceReference(Border.BorderBrushProperty, "Border"); artworkFrame.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBackground");
        artworkPage.Children.Add(artworkFrame);
        void UpdateArtworkPage()
        {
            var variesUnchanged = artworkVaries && !artworkChanged;
            artworkHint.Text = tracks.Count > 1 ? $"A new image or removal applies to all {tracks.Count:N0} selected songs. Drop an image here or choose a file." : "Drop an image here or choose a file.";
            artworkEmpty.Text = !variesUnchanged ? "No artwork"
                : tracks.Count > SharedArtworkLimit ? "Each song keeps its current artwork unless you change it here."
                : "The selected songs have different artwork. Each keeps its own unless you change it here.";
            artworkEmpty.Visibility = artworkPreview.Source == null ? Visibility.Visible : Visibility.Collapsed;
            removeArtwork.IsEnabled = artwork != null || variesUnchanged;
        }
        void SetArtwork(byte[]? bytes)
        {
            System.Windows.Media.Imaging.BitmapImage? bitmap = null;
            if (bytes != null) { bitmap = new System.Windows.Media.Imaging.BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bitmap.StreamSource = new System.IO.MemoryStream(bytes); bitmap.EndInit(); bitmap.Freeze(); }
            artwork = bytes; artworkChanged = true; artworkPreview.Source = bitmap; cover.Source = bitmap; UpdateArtworkPage();
        }
        void LoadArtwork(string path)
        {
            try
            {
                var info = new System.IO.FileInfo(path);
                if (!info.Exists || info.Length > 20 * 1024 * 1024) throw new System.IO.InvalidDataException("Choose an image smaller than 20 MB.");
                SetArtwork(System.IO.File.ReadAllBytes(path));
            }
            catch (Exception ex) { MessageBox.Show(window, ex.Message, "Artwork"); }
        }
        chooseArtwork.Click += (_, _) => { var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Artwork images|*.jpg;*.jpeg;*.png;*.bmp;*.gif|All files|*.*" }; if (picker.ShowDialog(window) == true) LoadArtwork(picker.FileName); };
        removeArtwork.Click += (_, _) => SetArtwork(null);
        artworkPage.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        artworkPage.Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) LoadArtwork(files[0]); };
        UpdateArtworkPage();
        var artworkTab = new TabItem { Header = "Artwork", Content = artworkPage };
        tabs.Items.Add(artworkTab);
        if (openArtwork) tabs.SelectedItem = artworkTab;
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
        if (tab.HasValue) tabs.SelectedIndex = tab.Value;
        root.Children.Add(tabs); window.Content = root;
        collect = move => new TrackDetailsResult(values.Select(value => value()).ToArray(), artworkChanged, artwork, lyricsChanged, lyricsBox.Text, move);
        return new SongInfoContent(root, tabs, boxes);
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
