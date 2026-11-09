using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace WBTunes.Desktop;

internal sealed class UpdateDialog : Window
{
    public UpdateDialog(Window owner, AvailableUpdate? release, bool newer)
    {
        Owner = owner; Title = newer ? "Update available" : "Check for Updates";
        Width = 520; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "SurfaceBackground");
        var panel = new StackPanel { Margin = new Thickness(24) };
        var heading = new TextBlock { Text = newer ? "A new version is available" : "WBTunes is up to date", FontSize = 21, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary"); panel.Children.Add(heading);
        var versionText = newer ? $"WBTunes {release!.Version} is available. You have {UpdateService.CurrentVersion}." : $"You have WBTunes {UpdateService.CurrentVersion}.";
        var size = release is { Size: > 0 } ? $" ({release.Size / 1048576.0:N0} MB)" : "";
        var details = new TextBlock { Text = newer ? $"{versionText}\n\nDownload the installer{size} while you keep working. WBTunes will ask before closing to install it and reopen." : versionText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 20) };
        details.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary"); panel.Children.Add(details);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        if (release != null && Uri.TryCreate(release.ReleaseUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            var notes = new Button { Content = "Release notes", Margin = new Thickness(0, 0, 8, 0), ToolTip = "Open the release notes in your browser" };
            notes.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); } catch (Exception ex) { MessageBox.Show(this, $"Could not open the release notes: {ex.Message}", "WBTunes", MessageBoxButton.OK, MessageBoxImage.Warning); } };
            actions.Children.Add(notes);
        }
        var later = new Button { Content = newer ? "Later" : "Close", IsCancel = true, Margin = new Thickness(0, 0, newer ? 8 : 0, 0) };
        actions.Children.Add(later);
        if (newer)
        {
            var download = new Button { Content = "Download and install", IsDefault = true };
            download.SetResourceReference(StyleProperty, "PrimaryButton");
            download.Click += (_, _) => DialogResult = true; actions.Children.Add(download);
        }
        panel.Children.Add(actions); Content = panel;
    }
}
