using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;

namespace WBTunes.Desktop;

/// <summary>One page of the Help window: a section of the README or the FAQ.</summary>
internal sealed class HelpTopic(string group, string title, string body, IReadOnlyList<string> anchors)
{
    public string Group { get; } = group;
    public string Title { get; } = title;
    public string Body { get; } = body;
    /// <summary>The GitHub anchors of the section and of the headings inside it, so links into it can find it.</summary>
    public IReadOnlyList<string> Anchors { get; } = anchors;
    public string SearchText { get; } = (title + "\n" + body).Replace("**", "").Replace("`", "");
}

/// <summary>
/// The Help window's topics, read from the README and docs/FAQ.md built into the program, so Help works offline and
/// says the same as the GitHub page.
/// </summary>
internal static partial class HelpContent
{
    public const string StartHere = "Start here", Questions = "Questions", Guide = "Using WBTunes", Reference = "Reference";
    public const string FaqAnchor = "faq", StartAnchor = "get-started";

    // README sections that are for people building WBTunes, or that the Help window links to instead of showing.
    static readonly string[] Skipped = ["Build and checks", "Questions and help", "License"];
    static readonly string[] StartTitles = ["Get started", "Install and run", "Keyboard shortcuts"];
    static readonly string[] ReferenceTitles = ["Limits"];

    static IReadOnlyList<HelpTopic>? topics;
    public static IReadOnlyList<HelpTopic> Topics => topics ??= Load(Resource("Help.README.md"), Resource("Help.FAQ.md"));

    /// <summary>Getting started, install and shortcuts first, then the FAQ, then every other README section in order.</summary>
    internal static IReadOnlyList<HelpTopic> Load(string readme, string faq)
    {
        var list = new List<HelpTopic>();
        var readmeTop = Sections(readme, 2).ToList();
        static HelpTopic From(string group, (string Title, string Body) s, params string[] extra) =>
            new(group, s.Title, s.Body, [Slug(s.Title), .. extra, .. Headings(s.Body)]);

        foreach (var title in StartTitles)
            if (readmeTop.FirstOrDefault(s => s.Title == title) is { Title: not null } s) list.Add(From(StartHere, s));

        bool first = true;
        foreach (var s in Sections(faq, 2))
        {
            list.Add(From(Questions, s, first ? [FaqAnchor, Slug("Frequently asked questions")] : []));
            first = false;
        }

        foreach (var s in readmeTop.Where(s => !StartTitles.Contains(s.Title) && !Skipped.Contains(s.Title) && !ReferenceTitles.Contains(s.Title)))
            list.Add(From(Guide, s));
        foreach (var s in readmeTop.Where(s => ReferenceTitles.Contains(s.Title)))
            list.Add(From(Reference, s));
        return list;
    }

    static string Resource(string name)
    {
        using var stream = typeof(HelpContent).Assembly.GetManifestResourceStream(name);
        if (stream is null) return "";
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>The sections that start with a heading of exactly <paramref name="level"/>, outside code blocks.</summary>
    static IEnumerable<(string Title, string Body)> Sections(string markdown, int level)
    {
        string? title = null;
        var body = new StringBuilder();
        bool code = false;
        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.TrimStart().StartsWith("```")) code = !code;
            var m = code ? Match.Empty : HeadingPattern().Match(raw);
            if (m.Success && m.Groups[1].Length <= level)
            {
                if (title != null) yield return (title, body.ToString().Trim('\n'));
                title = m.Groups[1].Length == level ? m.Groups[2].Value.Trim() : null;
                body.Clear();
                continue;
            }
            if (title != null) body.Append(raw).Append('\n');
        }
        if (title != null) yield return (title, body.ToString().Trim('\n'));
    }

    static IEnumerable<string> Headings(string body) =>
        HeadingPattern().Matches(body).Select(m => Slug(m.Groups[2].Value));

    /// <summary>The anchor GitHub gives a heading: lower case, punctuation dropped, spaces as hyphens.</summary>
    public static string Slug(string heading)
    {
        var sb = new StringBuilder();
        foreach (char c in heading.Trim().ToLowerInvariant())
            if (char.IsLetterOrDigit(c) || c is '-' or '_') sb.Append(c);
            else if (c == ' ') sb.Append('-');
        return sb.ToString();
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$", RegexOptions.Multiline)]
    private static partial Regex HeadingPattern();
}

/// <summary>Where Help sends people on the web.</summary>
internal static class HelpLinks
{
    public const string Repository = "https://github.com/" + UpdateService.Repository;
    public const string Changelog = Repository + "/blob/main/CHANGELOG.md";
    public const string Releases = Repository + "/releases";
    public const string WarmButter = "https://warmbutter.com";

    public static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(null, $"WBTunes couldn't open your web browser.\n\n{url}", "WBTunes Help");
        }
    }

    /// <summary>Opens a new GitHub issue with the versions a bug report needs already filled in.</summary>
    public static void ReportProblem()
    {
        string body = "**What happened**\n\n\n**What you expected to happen**\n\n\n**How to make it happen**\n\n1. \n\n" +
                      $"---\nWBTunes {UpdateService.CurrentVersion} · {RuntimeInformation.OSDescription.Trim()} · {RuntimeInformation.OSArchitecture}";
        Open($"{Repository}/issues/new?body={Uri.EscapeDataString(body)}");
    }
}

/// <summary>
/// Help → WBTunes Help (F1): the README's guide and the FAQ, searchable, drawn from copies built into WBTunes so they
/// work without the internet. Links between topics stay in the window; other links open in the browser.
/// </summary>
internal sealed class HelpWindow : Window
{
    readonly ICollectionView view;
    readonly ListBox topicList = new() { FontSize = 13.5 };
    readonly TextBox search = new() { Padding = new Thickness(10, 6, 10, 6) };
    readonly TextBlock noMatch = new() { Text = "No topic mentions that.", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 0), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    readonly FlowDocumentScrollViewer viewer = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsToolBarVisible = false, Focusable = false };
    string[] words = [], marks = [];

    public HelpWindow(Window owner)
    {
        Owner = owner; Title = "WBTunes Help"; Width = 1040; Height = 740; MinWidth = 700; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = true; WindowPlacement.Remember(this, "Help");
        if (owner.Icon != null) Icon = owner.Icon;

        var root = new Grid { Margin = new Thickness(14) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        Content = root;

        // Topics, with search and links.
        var side = new DockPanel();
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 0, 12) };
        heading.Children.Add(new TextBlock { Text = "WBTunes Help", FontSize = 17, FontWeight = FontWeights.SemiBold });
        var version = new TextBlock { Text = "Version " + UpdateService.CurrentVersion, FontSize = 12, Margin = new Thickness(10, 0, 0, 2), VerticalAlignment = VerticalAlignment.Bottom };
        version.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        heading.Children.Add(version);
        DockPanel.SetDock(heading, Dock.Top); side.Children.Add(heading);

        var searchHost = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        System.Windows.Automation.AutomationProperties.SetName(search, "Search help");
        var placeholder = new TextBlock { Text = "Search help", Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "TextFaint");
        searchHost.Children.Add(search); searchHost.Children.Add(placeholder);
        DockPanel.SetDock(searchHost, Dock.Top); side.Children.Add(searchHost);

        var links = new StackPanel { Margin = new Thickness(8, 10, 4, 2) };
        links.Children.Add(Link("Report a problem…", HelpLinks.ReportProblem, "Open a new issue on GitHub, with your WBTunes and Windows versions filled in"));
        links.Children.Add(Link("What's new", () => HelpLinks.Open(HelpLinks.Changelog), "The changes in each version, on GitHub"));
        links.Children.Add(Link("WBTunes on GitHub", () => HelpLinks.Open(HelpLinks.Repository), HelpLinks.Repository));
        links.Children.Add(Link("Warm Butter Design", () => HelpLinks.Open(HelpLinks.WarmButter), HelpLinks.WarmButter));
        DockPanel.SetDock(links, Dock.Bottom); side.Children.Add(links);

        noMatch.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        ScrollViewer.SetHorizontalScrollBarVisibility(topicList, ScrollBarVisibility.Disabled);
        System.Windows.Automation.AutomationProperties.SetName(topicList, "Help topics");
        var item = new FrameworkElementFactory(typeof(TextBlock));
        item.SetBinding(TextBlock.TextProperty, new Binding(nameof(HelpTopic.Title)));
        item.SetBinding(ToolTipProperty, new Binding(nameof(HelpTopic.Title)));
        item.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        topicList.ItemTemplate = new DataTemplate { VisualTree = item };
        var header = new FrameworkElementFactory(typeof(TextBlock));
        header.SetBinding(TextBlock.TextProperty, new Binding(nameof(CollectionViewGroup.Name)));
        header.SetValue(TextBlock.FontSizeProperty, 11.5);
        header.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        header.SetValue(MarginProperty, new Thickness(8, 12, 0, 4));
        header.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        topicList.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = header } });
        var listHost = new Grid();
        listHost.Children.Add(topicList); listHost.Children.Add(noMatch);
        side.Children.Add(listHost);

        root.Children.Add(Panel(side, new Thickness(8), new Thickness(0, 0, 10, 0)));
        var page = Panel(viewer, new Thickness(2), new Thickness(0));
        Grid.SetColumn(page, 1); root.Children.Add(page);

        view = CollectionViewSource.GetDefaultView(HelpContent.Topics);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(HelpTopic.Group)));
        view.Filter = o => o is HelpTopic t && words.All(w => t.SearchText.Contains(w, StringComparison.CurrentCultureIgnoreCase));
        topicList.ItemsSource = view;
        topicList.SelectionChanged += (_, _) => ShowSelected();
        search.TextChanged += (_, _) => { placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Search(); };
        search.PreviewKeyDown += SearchKeyDown;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !search.IsKeyboardFocused) { e.Handled = true; Close(); } };

        if (HelpContent.Topics.Count == 0)
            viewer.Document = MarkdownDocument.Render("Help is missing", $"This copy of WBTunes was built without its help pages. Read them on [GitHub]({HelpLinks.Repository}#readme).", [], OpenLink);
        else topicList.SelectedIndex = 0;
        Loaded += (_, _) => search.Focus();
    }

    static Border Panel(UIElement child, Thickness padding, Thickness margin)
    {
        var border = new Border { Child = child, Padding = padding, Margin = margin, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceBackground");
        border.SetResourceReference(Border.BorderBrushProperty, "Border");
        return border;
    }

    static TextBlock Link(string text, Action click, string tip)
    {
        var link = new Hyperlink(new Run(text)) { TextDecorations = null, ToolTip = tip, Cursor = Cursors.Hand };
        link.SetResourceReference(TextElement.ForegroundProperty, "AccentInk");
        link.Click += (_, _) => click();
        link.MouseEnter += (_, _) => link.TextDecorations = TextDecorations.Underline;
        link.MouseLeave += (_, _) => link.TextDecorations = null;
        return new TextBlock(link) { Margin = new Thickness(0, 0, 0, 6) };
    }

    /// <summary>Shows the topic that holds <paramref name="anchor"/> (a GitHub heading anchor, or <see cref="HelpContent.FaqAnchor"/>).</summary>
    public bool ShowTopic(string anchor)
    {
        anchor = anchor.TrimStart('#').ToLowerInvariant();
        if (HelpContent.Topics.FirstOrDefault(t => t.Anchors.Contains(anchor)) is not { } topic) return false;
        if (!view.Contains(topic)) search.Clear();
        topicList.SelectedItem = topic;
        topicList.ScrollIntoView(topic);
        return true;
    }

    void ShowSelected()
    {
        if (topicList.SelectedItem is not HelpTopic topic) return;
        viewer.Document = MarkdownDocument.Render(topic.Title, topic.Body, marks, OpenLink);
        viewer.Document.Blocks.FirstBlock?.BringIntoView();
    }

    void Search()
    {
        words = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(w => w.Length > 1).ToArray();
        // Mark what was typed as a whole, and the longer words on their own; "in" would light up half the page.
        marks = words.Where(w => w.Length > 2).Prepend(string.Join(' ', words)).Where(w => w.Length > 2).Distinct().ToArray();
        var selected = topicList.SelectedItem as HelpTopic;
        view.Refresh();
        bool any = !view.IsEmpty;
        noMatch.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        if (selected != null && view.Contains(selected))
        {
            topicList.SelectedItem = selected;
            ShowSelected(); // draw it again with the new words marked
        }
        else if (any) topicList.SelectedIndex = 0;
    }

    void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && search.Text.Length > 0) { search.Clear(); e.Handled = true; }
        else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        else if (e.Key is Key.Down or Key.Up && !view.IsEmpty)
        {
            int count = topicList.Items.Count;
            topicList.SelectedIndex = Math.Clamp(topicList.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, count - 1);
            topicList.ScrollIntoView(topicList.SelectedItem);
            e.Handled = true;
        }
    }

    /// <summary>A link in a topic: another topic, a file in the repository, or a web page.</summary>
    void OpenLink(string target)
    {
        if (target.StartsWith("http://") || target.StartsWith("https://")) { HelpLinks.Open(target); return; }
        int hash = target.IndexOf('#');
        string path = hash >= 0 ? target[..hash] : target, anchor = hash >= 0 ? target[(hash + 1)..] : "";
        string file = Path.GetFileName(path);
        if (path.Length == 0 || file is "README.md" or "FAQ.md")
        {
            if (anchor.Length == 0) anchor = file == "FAQ.md" ? HelpContent.FaqAnchor : HelpContent.StartAnchor;
            if (ShowTopic(anchor)) return;
            HelpLinks.Open($"{HelpLinks.Repository}/blob/main/{(file == "FAQ.md" ? "docs/FAQ.md" : "README.md")}#{anchor}");
            return;
        }
        // Another file in the repository, such as CHANGELOG.md or docs/RADIOSTUDIO_INTEGRATION.md.
        string repoPath = string.Join('/', path.Split('/').Where(p => p is not ("." or "..")));
        HelpLinks.Open($"{HelpLinks.Repository}/blob/main/{repoPath}{(anchor.Length > 0 ? "#" + anchor : "")}");
    }
}
