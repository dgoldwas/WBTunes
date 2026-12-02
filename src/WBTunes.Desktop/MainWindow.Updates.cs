using System.Windows;
using System.Windows.Threading;

namespace WBTunes.Desktop;

// Shows "Update Available" in the sidebar when GitHub has a newer release, and installs it on request.
public partial class MainWindow
{
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    AvailableUpdate? availableUpdate, latestRelease;
    bool installPendingUpdate;
    string? pendingUpdateSetup, pendingUpdateVersion;
    bool updateDownloading;

    void StartUpdateChecks()
    {
        // Only the WBTunes app itself checks; test hosts that open MainWindow leave GitHub alone.
        if (System.Reflection.Assembly.GetEntryAssembly() != typeof(MainWindow).Assembly) return;
        if (UpdateService.TakeLastResult() is { } result && result.StartsWith("failed", StringComparison.OrdinalIgnoreCase))
            ShowNotice($"The last update didn't install ({result["failed: ".Length..]}). WBTunes will offer it again.", warning: true);
        updateTimer.Tick += async (_, _) => await CheckForUpdateAsync();
        updateTimer.Start();
        // Let the library open first; the check is only a single small request.
        _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(TimeSpan.FromSeconds(5)); await CheckForUpdateAsync(); }, DispatcherPriority.ApplicationIdle);
    }

    async Task CheckForUpdateAsync()
    {
        if (updateDownloading || closing || pendingUpdateSetup != null) return;
        try { await RefreshUpdateAsync(); }
        catch (Exception) { } // Offline, GitHub unavailable or WBTunes closing: try again later.
    }

    async Task<AvailableUpdate?> RefreshUpdateAsync()
    {
        latestRelease = await UpdateService.CheckLatestAsync(lifetime.Token);
        if (latestRelease == null) throw new InvalidOperationException("No published release with an installer was found.");
        var update = UpdateService.IsNewer(latestRelease.Version, UpdateService.CurrentVersion) ? latestRelease : null;
        if (closing || updateDownloading) return null;
        availableUpdate = update;
        UpdateButton.Visibility = update == null ? Visibility.Collapsed : Visibility.Visible;
        if (update != null)
        {
            UpdateButtonText.Text = "Update Available";
            UpdateButton.ToolTip = $"WBTunes {update.Version} is available (you have {UpdateService.CurrentVersion}). Click to download and install it.";
        }
        return update;
    }

    // Edit > Check for Updates: asks GitHub now and says what it found, offering to install a newer release.
    async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (updateDownloading) { MessageBox.Show(this, "WBTunes is already downloading an update.", "Check for Updates"); return; }
        if (pendingUpdateSetup != null) { Update_Click(sender, e); return; }
        CheckForUpdatesMenu.IsEnabled = false;
        try
        {
            var update = await RefreshUpdateAsync();
            if (closing) return;
            if (update == null) new UpdateDialog(this, latestRelease, false).ShowDialog();
            else Update_Click(sender, e);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { MessageBox.Show(this, $"WBTunes couldn't check for updates. {DescribeCheckFailure(ex)}", "Check for Updates", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { CheckForUpdatesMenu.IsEnabled = true; }
    }

    /// <summary>Says why GitHub didn't answer in words a user can act on.</summary>
    static string DescribeCheckFailure(Exception ex) => ex switch
    {
        System.Net.Http.HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests } =>
            $"GitHub is limiting how often this computer can ask. Try again in an hour, or see the releases at {HelpLinks.Releases}.",
        System.Net.Http.HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } =>
            $"GitHub didn't find a WBTunes release. See {HelpLinks.Releases}.",
        System.Net.Http.HttpRequestException or TaskCanceledException => "GitHub couldn't be reached. Check the internet connection and try again.\n\n" + ex.Message,
        _ => ex.Message,
    };

    async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (busy) { MessageBox.Show(this, "Wait for the current operation to finish before updating WBTunes.", "WBTunes"); return; }
        if (pendingUpdateSetup != null) { ConfirmInstallUpdate(); return; }
        if (availableUpdate is not { } update || updateDownloading) return;
        if (new UpdateDialog(this, update, true).ShowDialog() != true) return;
        updateDownloading = true;
        UpdateButton.IsEnabled = false;
        UpdateButtonText.Text = "Downloading update…";
        try
        {
            var progress = new Progress<double>(p => UpdateButtonText.Text = $"Downloading update… {p:P0}");
            var setup = await UpdateService.DownloadAsync(update, progress, lifetime.Token);
            pendingUpdateSetup = setup; pendingUpdateVersion = update.Version;
            updateDownloading = false;
            UpdateButtonText.Text = "Restart to update"; UpdateButton.IsEnabled = true;
            UpdateButton.ToolTip = $"WBTunes {update.Version} is downloaded. Click to install it.";
            ConfirmInstallUpdate();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            updateDownloading = false; UpdateButton.IsEnabled = true; UpdateButtonText.Text = "Update Available";
            ShowNotice($"The update couldn't be downloaded: {ex.Message}", warning: true);
        }
    }

    void ConfirmInstallUpdate()
    {
        if (busy) { MessageBox.Show(this, "Wait for the current operation to finish before updating WBTunes.", "WBTunes"); return; }
        if (MessageBox.Show(this, $"WBTunes {pendingUpdateVersion} is ready. Close WBTunes to install it and reopen?", "Update ready", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        installPendingUpdate = true;
        Close();
    }

    /// <summary>Called as WBTunes finishes closing: hands a downloaded update to the installer helper.</summary>
    void LaunchPendingUpdate()
    {
        if (!installPendingUpdate || pendingUpdateSetup == null) return;
        try { UpdateService.LaunchInstallerAfterExit(pendingUpdateSetup, pendingUpdateVersion ?? ""); }
        catch (Exception ex) { MessageBox.Show(this, $"The update couldn't be started: {ex.Message}\n\nRun {pendingUpdateSetup} to install it.", "WBTunes", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
