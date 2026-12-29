using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;

namespace WBTunes.Desktop;

/// <summary>
/// The one window for everything about updates. Each Show method fills it with one state, also while it is open,
/// so a check and its result, or a download and the question to install it, share the same window.
/// </summary>
internal sealed class UpdateDialog : Window
{
    const string CheckTitle = "Check for Updates", AvailableTitle = "Update available", ReadyTitle = "Update ready";
    readonly StackPanel panel = new() { Margin = new Thickness(24) };
    readonly DispatcherTimer busyTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    Action? stopWaiting;
    TextBlock? details;
    ProgressBar? bar;
    long downloadSize;

    /// <summary>What to do once the window has closed: the action of the chosen button, or null for Later and Close.</summary>
    public Action? Chosen { get; private set; }
    /// <summary>The window is waiting for GitHub's answer, which may replace what it shows.</summary>
    public bool IsChecking { get; private set; }

    public UpdateDialog(Window owner)
    {
        Owner = owner; Width = 520; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "SurfaceBackground");
        Content = panel;
        // Another state can be taller or shorter; the window grows and shrinks around its middle.
        SizeChanged += (_, e) => { if (IsLoaded && e.HeightChanged) Top -= (e.NewSize.Height - e.PreviousSize.Height) / 2; };
        Closed += (_, _) => busyTimer.Stop();
    }

    public void ShowChecking(Action cancel)
    {
        // Esc and the close button cancel too.
        Fill(CheckTitle, "Checking for updates…", null, Progress("Checking for updates"), Dismiss("Cancel"));
        bar!.IsIndeterminate = true; IsChecking = true; Chosen = cancel;
    }

    public void ShowUpToDate(AvailableUpdate? release) =>
        Fill(CheckTitle, "WBTunes is up to date", $"You have WBTunes {UpdateService.CurrentVersion}.", null, ReleaseNotes(release), Dismiss("Close"));

    public void ShowCheckFailed(string reason) => Fill(CheckTitle, "WBTunes couldn't check for updates", reason, null, Dismiss("Close"));

    public void ShowAvailable(AvailableUpdate update, Action download)
    {
        var size = update.Size > 0 ? $" ({Megabytes(update.Size)} MB)" : "";
        Fill(AvailableTitle, "A new version is available",
            $"WBTunes {update.Version} is available. You have {UpdateService.CurrentVersion}.\n\nDownload the installer{size} while you keep working. WBTunes will ask before closing to install it and reopen.",
            null, ReleaseNotes(update), Dismiss("Later"), Choice("Download and install", download, primary: true));
    }

    public void ShowDownloading(long size, double done, Action cancel)
    {
        downloadSize = size;
        Fill(AvailableTitle, "Downloading the update", "", Progress("Downloading the update"), Choice("Cancel download", cancel), Dismiss("Close"));
        SetDownloaded(done);
    }

    /// <summary>Moves the download's bar and words along; does nothing in another state.</summary>
    public void SetDownloaded(double done)
    {
        if (bar is not { IsIndeterminate: false } || details == null) return;
        bar.Value = done;
        details.Text = (downloadSize > 0 ? $"{Megabytes((long)(done * downloadSize))} MB of {Megabytes(downloadSize)} MB" : $"{done:P0}") + "\n\nYou can keep working.";
    }

    public void ShowDownloadFailed(string reason) => Fill(AvailableTitle, "The update couldn't be downloaded", reason, null, Dismiss("Close"));

    /// <summary>Asks to close and install. While <paramref name="busy"/>, it says what to wait for and the button stays off.</summary>
    public void ShowReady(string? version, Func<bool> busy, Action install)
    {
        var button = Choice("Install now", install, primary: true);
        var later = Dismiss("Later");
        Fill(ReadyTitle, "The update is ready", "", null, later, button);
        // This can open by itself while someone is typing, so a stray Enter or Space must mean Later.
        if (IsLoaded) later.Focus(); else later.Loaded += (_, _) => later.Focus();
        void Refresh()
        {
            button.IsEnabled = !busy();
            details!.Text = $"WBTunes will close, install {version} and reopen. Windows will ask for permission." + (button.IsEnabled ? "" : "\n\nWBTunes is still working on your library. Let that finish first.");
        }
        Refresh();
        EventHandler tick = (_, _) => Refresh();
        busyTimer.Tick += tick; busyTimer.Start(); stopWaiting = () => { busyTimer.Stop(); busyTimer.Tick -= tick; };
    }

    public void ShowInstallFailed(string reason) => Fill(ReadyTitle, "The update couldn't be started", reason, null, Dismiss("Close"));

    void Fill(string title, string headingText, string? text, ProgressBar? progress, params Button?[] buttons)
    {
        stopWaiting?.Invoke(); stopWaiting = null; Chosen = null; IsChecking = false; details = null; bar = progress;
        var hadFocus = IsKeyboardFocusWithin;
        panel.Children.Clear(); Title = title;
        var heading = new TextBlock { Text = headingText, FontSize = 21, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary"); panel.Children.Add(heading);
        AutomationProperties.SetLiveSetting(heading, AutomationLiveSetting.Polite);
        if (progress != null) panel.Children.Add(progress);
        if (text != null)
        {
            details = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 20) };
            details.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary"); panel.Children.Add(details);
        }
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var button in buttons.OfType<Button>())
        {
            // The accent button keeps the margin of its own style.
            if (!button.IsDefault) button.Margin = new Thickness(0, 0, button == buttons[^1] ? 0 : 8, 0);
            actions.Children.Add(button);
        }
        panel.Children.Add(actions);
        if (!IsLoaded) return;
        // The button that had the keyboard is gone, and a screen reader has to hear that the window says something else.
        if (hadFocus) buttons[^1]!.Focus();
        UIElementAutomationPeer.CreatePeerForElement(heading)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    static string Megabytes(long bytes) => $"{bytes / 1048576.0:N0}";

    static ProgressBar Progress(string name)
    {
        var progress = new ProgressBar { Minimum = 0, Maximum = 1, Margin = new Thickness(0, 4, 0, 16) };
        AutomationProperties.SetName(progress, name);
        return progress;
    }

    static Button Dismiss(string label) => new() { Content = label, IsCancel = true };

    Button Choice(string label, Action action, bool primary = false)
    {
        var button = new Button { Content = label, IsDefault = primary };
        if (primary) button.SetResourceReference(StyleProperty, "PrimaryButton");
        button.Click += (_, _) => { Chosen = action; Close(); };
        return button;
    }

    Button? ReleaseNotes(AvailableUpdate? release)
    {
        if (release == null || !Uri.TryCreate(release.ReleaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) return null;
        var notes = new Button { Content = "Release notes", ToolTip = "Open the release notes in your browser" };
        notes.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); } catch (Exception ex) { MessageBox.Show(this, $"Could not open the release notes: {ex.Message}", "WBTunes", MessageBoxButton.OK, MessageBoxImage.Warning); } };
        return notes;
    }
}
