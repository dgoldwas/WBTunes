using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

namespace WBTunes.Desktop;

// Shows "Update Available" in the sidebar when GitHub has a newer release, and installs it on request.
// Whatever a person asks about updates is answered in the one UpdateDialog.
public partial class MainWindow
{
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    AvailableUpdate? availableUpdate, latestRelease;
    bool installPendingUpdate;
    string? pendingUpdateSetup, pendingUpdateVersion;
    UpdateDialog? updateDialog;
    // The check a person asked for, and the download, while they run.
    CancellationTokenSource? updateCheck, updateDownload;
    double updateDownloaded; long updateDownloadSize;
    static readonly TimeSpan checkingDelay = TimeSpan.FromMilliseconds(500);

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
        if (updateDownload != null || closing || pendingUpdateSetup != null) return;
        try { await RefreshUpdateAsync(lifetime.Token); }
        catch (Exception) { } // Offline, GitHub unavailable or WBTunes closing: try again later.
    }

    async Task RefreshUpdateAsync(CancellationToken cancellation)
    {
        var latest = await UpdateService.CheckLatestAsync(cancellation) ?? throw new NoReleaseException();
        latestRelease = latest;
        if (closing || updateDownload != null || pendingUpdateSetup != null) return;
        availableUpdate = UpdateService.IsNewer(latest.Version, UpdateService.CurrentVersion) ? latest : null;
        UpdateButton.Visibility = availableUpdate == null ? Visibility.Collapsed : Visibility.Visible;
        if (availableUpdate != null) OfferUpdateInSidebar(availableUpdate);
    }

    sealed class NoReleaseException : Exception;

    void OfferUpdateInSidebar(AvailableUpdate update) =>
        SetUpdateButton("Update Available", "Update available", $"WBTunes {update.Version} is available (you have {UpdateService.CurrentVersion}). Click to download and install it.");

    void SetUpdateButton(string text, string name, string toolTip)
    {
        UpdateButtonText.Text = text; UpdateButton.ToolTip = toolTip; AutomationProperties.SetName(UpdateButton, name);
    }

    // Help > Check for Updates: asks GitHub now and says what it found, offering to install a newer release.
    async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (updateDialog != null) { updateDialog.Activate(); return; }
        if (updateCheck != null || closing) return; // Its answer or the checking window is half a second away at most.
        if (updateDownload != null || pendingUpdateSetup != null) { ShowUpdateDialog(FillWithCurrentState); return; }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        updateCheck = cancel;
        try
        {
            var check = RefreshUpdateAsync(cancel.Token);
            if (await Task.WhenAny(check, Task.Delay(checkingDelay)) != check)
                // Queued, because the window is modal and this method has to go on to wait for the answer.
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (!check.IsCompleted && updateDialog == null) ShowUpdateDialog(dialog => dialog.ShowChecking(() => { if (updateCheck == cancel) { updateCheck = null; cancel.Cancel(); } }));
                });
            string? failure = null;
            try { await check; }
            catch (Exception ex) { failure = DescribeCheckFailure(ex); }
            if (updateCheck != cancel) return; // Canceled.
            updateCheck = null;
            // The sidebar button may have opened the window in the meantime; that one stays as it is.
            if (updateDialog is { IsChecking: false }) { updateDialog.Activate(); return; }
            ShowUpdateDialog(dialog => { if (failure != null) dialog.ShowCheckFailed(failure); else FillWithCurrentState(dialog); });
        }
        finally { if (updateCheck == cancel) updateCheck = null; }
    }

    void Update_Click(object sender, RoutedEventArgs e)
    {
        if (updateDialog != null) updateDialog.Activate();
        else if (updateDownload != null || pendingUpdateSetup != null || availableUpdate != null) ShowUpdateDialog(FillWithCurrentState);
    }

    /// <summary>Fills the open update window with another state, or opens it and carries out the choice made there.</summary>
    void ShowUpdateDialog(Action<UpdateDialog> fill, bool whileClosing = false)
    {
        if (closing && !whileClosing) return;
        if (updateDialog != null) { fill(updateDialog); return; }
        var dialog = new UpdateDialog(this);
        fill(dialog);
        updateDialog = dialog;
        try { dialog.ShowDialog(); }
        finally { updateDialog = null; }
        dialog.Chosen?.Invoke();
    }

    void FillWithCurrentState(UpdateDialog dialog)
    {
        if (updateDownload is { } download) dialog.ShowDownloading(updateDownloadSize, updateDownloaded, () => { if (updateDownload == download) download.Cancel(); });
        else if (pendingUpdateSetup != null) dialog.ShowReady(pendingUpdateVersion, () => busy, InstallPendingUpdate);
        else if (availableUpdate is { } update) dialog.ShowAvailable(update, () => _ = DownloadUpdateAsync(update));
        else dialog.ShowUpToDate(latestRelease);
    }

    async Task DownloadUpdateAsync(AvailableUpdate update)
    {
        if (updateDownload != null || pendingUpdateSetup != null || closing) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        updateDownload = cancel; updateDownloaded = 0; updateDownloadSize = update.Size;
        SetUpdateButton("Downloading update…", "Downloading update", $"WBTunes {update.Version} is downloading. Click to see how far it is or to cancel it.");
        string? failure = null;
        try
        {
            var progress = new Progress<double>(done =>
            {
                if (updateDownload != cancel) return;
                updateDownloaded = done; UpdateButtonText.Text = $"Downloading update… {done:P0}"; updateDialog?.SetDownloaded(done);
            });
            var setup = await UpdateService.DownloadAsync(update, progress, cancel.Token);
            if (!cancel.IsCancellationRequested) { pendingUpdateSetup = setup; pendingUpdateVersion = update.Version; }
        }
        catch (Exception ex) { if (!cancel.IsCancellationRequested) failure = DescribeDownloadFailure(ex); }
        if (cancel.IsCancellationRequested) UpdateService.DiscardPartialDownload(update);
        updateDownload = null;
        if (pendingUpdateSetup != null)
        {
            SetUpdateButton("Restart to update", "Restart to update", $"WBTunes {update.Version} is downloaded. Click to install it.");
            ShowUpdateDialog(FillWithCurrentState);
            return;
        }
        OfferUpdateInSidebar(update);
        if (failure != null) ShowUpdateDialog(dialog => dialog.ShowDownloadFailed(failure));
    }

    void InstallPendingUpdate()
    {
        installPendingUpdate = true;
        Close();
    }

    /// <summary>Called as WBTunes finishes closing: hands a downloaded update to the installer helper.</summary>
    void LaunchPendingUpdate()
    {
        if (!installPendingUpdate || pendingUpdateSetup == null) return;
        try { UpdateService.LaunchInstallerAfterExit(pendingUpdateSetup, pendingUpdateVersion ?? ""); }
        catch (Exception ex) { ShowUpdateDialog(dialog => dialog.ShowInstallFailed($"{ex.Message}\n\nWBTunes will close now. To install the update, run {pendingUpdateSetup}."), whileClosing: true); }
    }

    /// <summary>Says why GitHub didn't answer in words a user can act on.</summary>
    static string DescribeCheckFailure(Exception ex) => ex switch
    {
        NoReleaseException or HttpRequestException { StatusCode: HttpStatusCode.NotFound } => $"GitHub has no WBTunes release to install. Try again later, or see {HelpLinks.Releases}.",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } => "GitHub is limiting how often this computer can ask. Try again in an hour.",
        HttpRequestException { StatusCode: not null } => "GitHub is having a problem. Try again later.",
        HttpRequestException or IOException or OperationCanceledException => "GitHub couldn't be reached. Check the internet connection, then try again.",
        _ => $"GitHub's answer couldn't be read. Try again later, or see {HelpLinks.Releases}.",
    };

    static string DescribeDownloadFailure(Exception ex)
    {
        const string retry = "choose Help > Check for Updates to try again.";
        return ex switch
        {
            HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "GitHub no longer has this installer. Choose Help > Check for Updates to look for a newer one.",
            HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } => $"GitHub is limiting how often this computer can ask. Wait an hour, then {retry}",
            HttpRequestException { StatusCode: not null } => $"GitHub is having a problem. Wait a while, then {retry}",
            HttpRequestException => $"GitHub couldn't be reached. Check the internet connection, then {retry}",
            InvalidDataException => $"The downloaded installer was damaged, so WBTunes deleted it. C{retry[1..]}",
            // A connection that breaks partway is reported as a file error too.
            HttpIOException or OperationCanceledException or IOException { InnerException: System.Net.Sockets.SocketException } => $"The connection to GitHub was lost. Check the internet connection, then {retry}",
            IOException or UnauthorizedAccessException => $"The installer couldn't be saved in {UpdateService.WorkDirectory}. {ex.Message} Check that the drive has free space, then {retry}",
            _ => $"{ex.Message} C{retry[1..]}",
        };
    }
}
