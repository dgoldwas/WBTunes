using System.Windows;

namespace WBTunes.Desktop;

// The Help menu: the Help window (F1), the links to WBTunes on GitHub and warmbutter.com, and About.
public partial class MainWindow
{
    HelpWindow? help;

    /// <summary>Opens the Help window, or brings it forward, at the topic holding <paramref name="anchor"/> when one is given.</summary>
    void ShowHelp(string? anchor = null)
    {
        if (help is null)
        {
            help = new HelpWindow(this);
            help.Closed += (_, _) => help = null;
            help.Show();
        }
        else
        {
            if (help.WindowState == WindowState.Minimized) help.WindowState = WindowState.Normal;
            help.Activate();
        }
        if (anchor != null) help.ShowTopic(anchor);
    }

    void Help_Click(object sender, RoutedEventArgs e) => ShowHelp();
    void HelpFaq_Click(object sender, RoutedEventArgs e) => ShowHelp(HelpContent.FaqAnchor);
    void HelpShortcuts_Click(object sender, RoutedEventArgs e) => ShowHelp("keyboard-shortcuts");
    void ReportProblem_Click(object sender, RoutedEventArgs e) => HelpLinks.ReportProblem();
    void WhatsNew_Click(object sender, RoutedEventArgs e) => HelpLinks.Open(HelpLinks.Changelog);
    void OpenGitHub_Click(object sender, RoutedEventArgs e) => HelpLinks.Open(HelpLinks.Repository);
    void OpenWarmButter_Click(object sender, RoutedEventArgs e) => HelpLinks.Open(HelpLinks.WarmButter);

    void About_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this, $"WBTunes {UpdateService.CurrentVersion}\nWarm Butter Design\n\nA music-library manager for Windows: your iTunes library, " +
                              "played, organized and shared, without iTunes.\n\n" +
                              $"Copyright (c) 2026 Warm Butter Design. Free and open source under the MIT License.\n\n{HelpLinks.WarmButter}\n{HelpLinks.Repository}", "About WBTunes");
}
