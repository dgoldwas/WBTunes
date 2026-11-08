using System.Windows;
using System.Windows.Threading;

namespace WBTunes.Desktop;

// Shows "Update Available" in the sidebar when GitHub has a newer release, and installs it on request.
public partial class MainWindow
{
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    AvailableUpdate? availableUpdate;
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
        var update = await UpdateService.CheckAsync(lifetime.Token);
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
            if (update == null) MessageBox.Show(this, $"WBTunes is up to date. You have version {UpdateService.CurrentVersion}, the latest release.", "Check for Updates", MessageBoxButton.OK, MessageBoxImage.Information);
            else Update_Click(sender, e);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { MessageBox.Show(this, $"WBTunes couldn't check for updates: {ex.Message}", "Check for Updates", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { CheckForUpdatesMenu.IsEnabled = true; }
    }

    async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (busy) { MessageBox.Show(this, "Wait for the current operation to finish before updating WBTunes.", "WBTunes"); return; }
        if (pendingUpdateSetup != null) { UpdateButton.IsEnabled = false; UpdateButtonText.Text = "Installing update…"; Close(); return; }
        if (availableUpdate is not { } update || updateDownloading) return;
        var size = update.Size > 0 ? $" ({update.Size / 1048576.0:N0} MB)" : "";
        if (MessageBox.Show(this,
                $"WBTunes {update.Version} is available. You have {UpdateService.CurrentVersion}.\n\nDownload it{size} and install it now? WBTunes will close, Windows will ask for permission to install, and WBTunes will open again when the update is done.",
                "Update WBTunes", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
        updateDownloading = true;
        UpdateButton.IsEnabled = false;
        UpdateButtonText.Text = "Downloading update…";
        try
        {
            var progress = new Progress<double>(p => UpdateButtonText.Text = $"Downloading update… {p:P0}");
            var setup = await UpdateService.DownloadAsync(update, progress, lifetime.Token);
            pendingUpdateSetup = setup; pendingUpdateVersion = update.Version;
            updateDownloading = false;
            if (busy)
            {
                // Something started while downloading; install once it is done.
                UpdateButtonText.Text = "Install Update"; UpdateButton.IsEnabled = true;
                UpdateButton.ToolTip = $"WBTunes {update.Version} is downloaded. Click to close WBTunes and install it.";
                return;
            }
            UpdateButtonText.Text = "Installing update…";
            // Window_Closing starts the installer once the library is saved and WBTunes is about to exit.
            Close();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            updateDownloading = false; UpdateButton.IsEnabled = true; UpdateButtonText.Text = "Update Available";
            ShowNotice($"The update couldn't be downloaded: {ex.Message}", warning: true);
        }
    }

    /// <summary>Called as WBTunes finishes closing: hands a downloaded update to the installer helper.</summary>
    void LaunchPendingUpdate()
    {
        if (pendingUpdateSetup == null) return;
        try { UpdateService.LaunchInstallerAfterExit(pendingUpdateSetup, pendingUpdateVersion ?? ""); }
        catch (Exception ex) { MessageBox.Show(this, $"The update couldn't be started: {ex.Message}\n\nRun {pendingUpdateSetup} to install it.", "WBTunes", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
