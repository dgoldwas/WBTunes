using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace WBTunes.Desktop;

/// <summary>
/// Stands in for <see cref="System.Windows.MessageBox"/> everywhere in the app, so every alert and question is a Glass card
/// rather than the system box. The calls keep their usual shape and results.
/// </summary>
internal static class MessageBox
{
    public static MessageBoxResult Show(string text) => GlassAlert.Show(null, text, "", MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
    public static MessageBoxResult Show(string text, string caption) => GlassAlert.Show(null, text, caption, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
    public static MessageBoxResult Show(string text, string caption, MessageBoxButton buttons) => GlassAlert.Show(null, text, caption, buttons, MessageBoxImage.None, MessageBoxResult.None);
    public static MessageBoxResult Show(string text, string caption, MessageBoxButton buttons, MessageBoxImage image) => GlassAlert.Show(null, text, caption, buttons, image, MessageBoxResult.None);
    public static MessageBoxResult Show(Window? owner, string text) => GlassAlert.Show(owner, text, "", MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
    public static MessageBoxResult Show(Window? owner, string text, string caption) => GlassAlert.Show(owner, text, caption, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons) => GlassAlert.Show(owner, text, caption, buttons, MessageBoxImage.None, MessageBoxResult.None);
    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage image) => GlassAlert.Show(owner, text, caption, buttons, image, MessageBoxResult.None);
    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult) => GlassAlert.Show(owner, text, caption, buttons, image, defaultResult);
}

/// <summary>A small dialog drawn as one rounded card: a title, words, and its buttons at the bottom right.</summary>
internal sealed class GlassCard
{
    public Window Window { get; }
    public StackPanel Body { get; } = new();
    public StackPanel Buttons { get; } = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, -4, 0) };
    readonly TextBlock heading;
    readonly DockPanel headingRow = new() { Margin = new Thickness(0, 0, 0, 8) };

    public GlassCard(Window? owner, string title, double width = 460)
    {
        Window = new Window
        {
            Owner = owner, Title = title, Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen, ShowInTaskbar = owner == null,
        };
        MakeFrameless(Window);
        heading = new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        headingRow.Children.Add(heading);
        var root = new StackPanel { Margin = new Thickness(24, 22, 24, 22) };
        root.Children.Add(headingRow); root.Children.Add(Body); root.Children.Add(Buttons);
        Window.Content = root;
    }

    /// <summary>A Fluent icon in front of the title, for errors and warnings.</summary>
    public void SetIcon(string glyph, string colourRole)
    {
        var icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 18, Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.ForegroundProperty, colourRole);
        DockPanel.SetDock(icon, Dock.Left); headingRow.Children.Insert(0, icon);
    }

    public TextBlock AddText(string text, double bottom = 0)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new Thickness(0, 0, 0, bottom) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextBody");
        Body.Children.Add(block);
        return block;
    }

    public Button AddButton(string label, Action click, bool primary = false, bool danger = false, bool cancel = false)
    {
        var button = new Button { Content = label, MinWidth = 84, IsCancel = cancel, IsDefault = primary && !danger };
        if (danger) button.SetResourceReference(FrameworkElement.StyleProperty, "DangerButton");
        button.Click += (_, _) => click();
        Buttons.Children.Add(button);
        return button;
    }

    /// <summary>Removes the system title bar but keeps the Windows frame, so Windows 11 still rounds the corners and draws the shadow.
    /// The card can be dragged from anywhere that isn't a control.</summary>
    public static void MakeFrameless(Window window, double resizeBorder = 0)
    {
        WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(resizeBorder), GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        window.SourceInitialized += (_, _) => ThemePalette.RoundCorners(new WindowInteropHelper(window).Handle);
        window.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed || e.OriginalSource is TextBox) return;
            try { window.DragMove(); } catch (InvalidOperationException) { }
        };
        window.SetResourceReference(Control.BorderBrushProperty, "Border");
        window.BorderThickness = ThemePalette.BackdropSupported ? new Thickness(0) : new Thickness(1);
    }
}

internal static class GlassAlert
{
    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult)
    {
        // Before the theme is loaded (a failure while starting up) there are no Glass roles to draw with.
        if (!ThemePalette.IsApplied || Application.Current?.Dispatcher.CheckAccess() != true)
            return owner == null ? System.Windows.MessageBox.Show(text, caption, buttons, image, defaultResult) : System.Windows.MessageBox.Show(owner, text, caption, buttons, image, defaultResult);
        owner ??= Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;
        if (owner is { IsLoaded: false }) owner = null;
        var (title, body) = Split(text ?? "", caption ?? "");
        var card = new GlassCard(owner, title);
        if (image is MessageBoxImage.Error) card.SetIcon("", "DangerText");
        else if (image is MessageBoxImage.Warning) card.SetIcon("", "TextSecondary");
        if (body.Length > 0) card.AddText(body);

        var cancelResult = buttons switch { MessageBoxButton.OK => MessageBoxResult.OK, MessageBoxButton.YesNo => MessageBoxResult.No, _ => MessageBoxResult.Cancel };
        var result = cancelResult;
        var choices = buttons switch
        {
            MessageBoxButton.OKCancel => new[] { MessageBoxResult.Cancel, MessageBoxResult.OK },
            MessageBoxButton.YesNo => new[] { MessageBoxResult.No, MessageBoxResult.Yes },
            MessageBoxButton.YesNoCancel => new[] { MessageBoxResult.Cancel, MessageBoxResult.No, MessageBoxResult.Yes },
            _ => new[] { MessageBoxResult.OK },
        };
        var primary = defaultResult != MessageBoxResult.None && choices.Contains(defaultResult) ? defaultResult : choices[^1];
        // Confirming a deletion is the one red button.
        var destructive = choices.Length > 1 && (image == MessageBoxImage.Warning || caption?.StartsWith("Delete", StringComparison.OrdinalIgnoreCase) == true) && primary is MessageBoxResult.OK or MessageBoxResult.Yes;
        foreach (var choice in choices)
        {
            var isPrimary = choice == primary;
            var button = card.AddButton(Label(choice), () => { result = choice; card.Window.Close(); }, primary: isPrimary, danger: isPrimary && destructive, cancel: choice == cancelResult);
            if (isPrimary) button.Loaded += (_, _) => button.Focus();
        }
        card.Window.ShowDialog();
        return result;
    }

    static string Label(MessageBoxResult choice) => choice switch { MessageBoxResult.Yes => "Yes", MessageBoxResult.No => "No", MessageBoxResult.Cancel => "Cancel", _ => "OK" };

    /// <summary>The card's bold line: the first paragraph when the message has several, else the caption, else the message itself when it's short.</summary>
    static (string Title, string Body) Split(string text, string caption)
    {
        var generic = string.IsNullOrWhiteSpace(caption) || caption == "WBTunes";
        var paragraphs = text.Split("\n\n", 2);
        if (paragraphs.Length == 2 && paragraphs[0].Length <= 120 && !paragraphs[0].Contains('\n')) return (paragraphs[0].Trim(), paragraphs[1].Trim());
        if (!generic) return (caption, text.Trim());
        if (text.Length <= 110 && !text.Contains('\n')) return (text.Trim(), "");
        return ("WBTunes", text.Trim());
    }
}
