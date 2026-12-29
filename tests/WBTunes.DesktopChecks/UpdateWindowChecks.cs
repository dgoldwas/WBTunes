using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WBTunes.Desktop;

/// <summary>Every update state shows in the one update window. GitHub's part is played by a local stand-in, and nothing is ever installed.</summary>
internal static class UpdateWindowChecks
{
    const string New = "2099.01.02.3", Folder = "WBTunes-Update";
    const long Megabyte = 1048576;
    static readonly byte[] installer = new byte[3 * Megabyte];

    /// <summary>Stands in for GitHub: answers a check with Release and a download with Installer.</summary>
    sealed class FakeGitHub : HttpMessageHandler
    {
        public Func<CancellationToken, Task<HttpResponseMessage>> Release = _ => throw new InvalidOperationException();
        public Func<CancellationToken, Task<HttpResponseMessage>> Installer = _ => throw new InvalidOperationException();
        public int Checks, Downloads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            if (request.RequestUri!.AbsoluteUri.EndsWith("/releases/latest")) { Checks++; return Release(cancellation); }
            if (request.RequestUri.Host == "example.invalid") { Downloads++; return Installer(cancellation); }
            throw new InvalidOperationException($"Unexpected request: {request.RequestUri}");
        }
    }

    /// <summary>Hands out the first megabyte, then waits until the check lets the rest through or breaks the connection.</summary>
    sealed class HeldStream(TaskCompletionSource gate) : MemoryStream(installer, writable: false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellation = default)
        {
            if (Position >= Megabyte) await gate.Task.WaitAsync(cancellation);
            else if (Position + buffer.Length > Megabyte) buffer = buffer[..(int)(Megabyte - Position)];
            return await base.ReadAsync(buffer, cancellation);
        }
    }

    static HttpResponseMessage Json(string version, string? sha = null) => new(HttpStatusCode.OK)
    {
        Content = new StringContent($$"""
            {"tag_name":"v{{version}}","name":"WBTunes {{version}}","draft":false,"prerelease":false,"html_url":"https://github.com/dgoldwas/WBTunes/releases/tag/v{{version}}",
             "assets":[{"name":"WBTunes-{{version}}-Setup.exe","url":"https://example.invalid/setup","size":{{installer.Length}},"digest":"sha256:{{sha ?? Convert.ToHexString(SHA256.HashData(installer))}}"}]}
            """),
    };

    static HttpResponseMessage Held(TaskCompletionSource gate) => new(HttpStatusCode.OK) { Content = new StreamContent(new HeldStream(gate)) { Headers = { ContentLength = installer.Length } } };

    sealed record Shown(Window Window, string Title, string Heading, string Text, string[] Buttons, string? Accent)
    {
        public Button Button(string label) => Program.Descendants(Window).OfType<Button>().Single(b => Equals(b.Content, label));
    }

    public static async Task RunAsync(MainWindow window)
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo Field(string name) => typeof(MainWindow).GetField(name, Private) ?? throw new Exception($"No field {name}");
        MethodInfo Method(string name) => typeof(MainWindow).GetMethod(name, Private) ?? throw new Exception($"No method {name}");
        var current = UpdateService.CurrentVersion;
        var check = (MenuItem)window.FindName("CheckForUpdatesMenu"); var pill = (Button)window.FindName("UpdateButton"); var pillText = (TextBlock)window.FindName("UpdateButtonText");
        var notice = (FrameworkElement)window.FindName("NoticeBox");
        var noticeText = (TextBlock)window.FindName("Notice");
        // Starting up can show a notice about something else at any moment.
        bool Noticed() => notice.IsVisible && (noticeText.Text.Contains("update", StringComparison.OrdinalIgnoreCase) || noticeText.Text.Contains("GitHub"));
        var problems = new List<string>(); var passed = 0; var gates = new List<TaskCompletionSource>();
        // The stand-in needs no sign-in, and the installer goes to a folder of its own instead of the one the real app uses.
        var saved = new[] { "WBTUNES_GITHUB_TOKEN", "TMP", "TEMP" }.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        var temp = Path.Combine(App.DataDirectory, "update-temp"); Directory.CreateDirectory(temp);
        Environment.SetEnvironmentVariable("WBTUNES_GITHUB_TOKEN", "stand-in"); Environment.SetEnvironmentVariable("TMP", temp); Environment.SetEnvironmentVariable("TEMP", temp);
        if (!UpdateService.WorkDirectory.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) throw new Exception("The checks would use the real update folder");
        var github = new FakeGitHub(); UpdateService.AnswerWith(github);

        Window[] Dialogs() => window.OwnedWindows.Cast<Window>().Where(w => w.IsVisible).ToArray();
        Shown? Read()
        {
            var open = Dialogs();
            if (open.Length == 0) return null;
            if (open.Length > 1) throw new Exception($"{open.Length} windows are open at once");
            open[0].UpdateLayout();
            var parts = Program.Descendants(open[0]).ToArray();
            var buttons = parts.OfType<Button>().Where(b => b.IsVisible && b.Content is string).ToArray();
            var texts = parts.OfType<TextBlock>().Where(t => t.IsVisible && !buttons.Any(b => b.IsAncestorOf(t))).ToArray();
            return new(open[0], open[0].Title, texts.FirstOrDefault()?.Text ?? "", string.Join("\n\n", texts.Skip(1).Select(t => t.Text)), buttons.Select(b => (string)b.Content).ToArray(), buttons.SingleOrDefault(b => b.IsDefault)?.Content as string);
        }
        async Task<bool> Until(Func<bool> done, int milliseconds = 4000)
        {
            for (var end = Environment.TickCount64 + milliseconds; Environment.TickCount64 < end; await Task.Delay(25)) if (done()) return true;
            return done();
        }
        async Task<Shown> Wait(string heading)
        {
            await Until(() => Read()?.Heading == heading, 4000);
            var shown = Read() ?? throw new Exception("no window opened" + (Noticed() ? ", only a notice" : ""));
            return shown.Heading == heading ? shown : throw new Exception($"the window says \"{shown.Title}\" / \"{shown.Heading}\" / \"{shown.Text}\" [{string.Join(", ", shown.Buttons)}] instead of \"{heading}\"");
        }
        void Expect(Shown shown, string title, string text, string[] buttons, string? accent)
        {
            var wrong = new List<string>();
            if (shown.Title != title) wrong.Add($"title \"{shown.Title}\"");
            if (shown.Text != text) wrong.Add($"text \"{shown.Text}\" instead of \"{text}\"");
            if (!shown.Buttons.SequenceEqual(buttons)) wrong.Add($"buttons {string.Join(", ", shown.Buttons)}");
            if (shown.Accent != accent) wrong.Add($"accent button {shown.Accent ?? "none"}");
            if (shown.Window.Owner != window || shown.Window.WindowStartupLocation != WindowStartupLocation.CenterOwner || shown.Window.ShowInTaskbar || shown.Window.WindowStyle != WindowStyle.SingleBorderWindow) wrong.Add("not a titled window centered on WBTunes");
            if (!ComponentDispatcher()) wrong.Add("not modal");
            if (shown.Window.GetType().Name != "UpdateDialog" || shown.Window.ActualWidth is < 515 or > 525) wrong.Add($"a {shown.Window.GetType().Name} {shown.Window.ActualWidth:0} wide");
            var heading = Program.Descendants(shown.Window).OfType<TextBlock>().First();
            if (heading.FontSize != 21 || heading.FontWeight != FontWeights.SemiBold) wrong.Add("heading in another size or weight");
            foreach (var part in Program.Descendants(shown.Window).OfType<FrameworkElement>().Where(p => p.IsVisible && p is Button or ProgressBar))
                if (part is ProgressBar ? AutomationProperties.GetName(part) == "" : UIElementAutomationPeer.CreatePeerForElement(part).GetName() == "" || !part.Focusable) wrong.Add("a control without a name for screen readers");
            if (Noticed()) wrong.Add("a notice as well");
            // The spacing of the window Dan approved: 8 between buttons, and the accent button's own margin around it.
            foreach (var label in shown.Buttons)
            {
                var margin = shown.Button(label).Margin; var last = label == shown.Buttons[^1];
                if (label == accent ? shown.Button(label).ReadLocalValue(FrameworkElement.MarginProperty) != DependencyProperty.UnsetValue : margin != new Thickness(0, 0, last ? 0 : 8, 0)) wrong.Add($"{label} is spaced {margin}");
            }
            if (wrong.Count > 0) throw new Exception(string.Join("; ", wrong));

            static bool ComponentDispatcher() => System.Windows.Interop.ComponentDispatcher.IsThreadModal;
        }
        void Click(Button button) => ((System.Windows.Automation.Provider.IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
        // Queued, because the window is modal and the click only returns once it closes.
        void Later(Action action) => window.Dispatcher.BeginInvoke(action);
        void Check() => Later(() => check.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)));
        void Pill() => Later(() => { if (pill is { IsEnabled: true, IsVisible: true }) Click(pill); });
        void Press(Shown shown, string label) => Later(() => { if (shown.Button(label).IsEnabled) Click(shown.Button(label)); });
        void Escape(Shown shown) => Type(shown, Key.Escape);
        void Type(Shown shown, Key key) => Later(() =>
        {
            var source = PresentationSource.FromVisual(shown.Window)!;
            foreach (var step in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
                if (!source.IsDisposed) InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = step });
        });
        void ExpectFocusOnLater(Shown shown)
        {
            if (FocusManager.GetFocusedElement(shown.Window) != shown.Button("Later")) throw new Exception($"the focus starts on {(FocusManager.GetFocusedElement(shown.Window) as Button)?.Content ?? "nothing"} instead of Later");
        }
        async Task Gone(string how) { if (!await Until(() => Dialogs().Length == 0)) throw new Exception($"{how} didn't close the window"); }
        async Task Case(string name, Func<Task> body)
        {
            try { await body(); passed++; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { problems.Add($"{name}: {ex.Message}"); }
            finally
            {
                // Leaves nothing behind for the next case, whatever went wrong in this one.
                if (typeof(MainWindow).GetField("updateDownload", Private)?.GetValue(window) is CancellationTokenSource running) running.Cancel();
                foreach (var gate in gates) gate.TrySetResult();
                gates.Clear(); await Until(() => !IsDownloading(), 2000); await Task.Delay(50);
                for (var tries = 0; tries < 40 && Dialogs() is { Length: > 0 } open; tries++) { foreach (var dialog in open) dialog.Close(); await Task.Delay(50); }
                Field("pendingUpdateSetup").SetValue(window, null); Field("availableUpdate").SetValue(window, null); Field("installPendingUpdate").SetValue(window, false); Field("busy").SetValue(window, false); Field("closing").SetValue(window, false);
                pill.Visibility = Visibility.Collapsed; pill.IsEnabled = true; notice.Visibility = Visibility.Collapsed; window.UpdateLayout();
            }
        }
        bool IsDownloading() => typeof(MainWindow).GetField("updateDownload", Private) is { } now ? now.GetValue(window) != null : (bool)Field("updateDownloading").GetValue(window)!;
        Task<HttpResponseMessage> Fail(Exception error) => Task.FromException<HttpResponseMessage>(error);
        async Task StartDownload(TaskCompletionSource gate)
        {
            gates.Add(gate); github.Release = _ => Task.FromResult(Json(New)); github.Installer = _ => Task.FromResult(Held(gate));
            Check(); Press(await Wait("A new version is available"), "Download and install"); await Gone("Download and install");
            if (!await Until(() => pillText.Text.Contains("33"))) throw new Exception($"the sidebar button says \"{pillText.Text}\" instead of the progress");
        }

        string[] offer = ["Release notes", "Later", "Download and install"];
        var available = $"WBTunes {New} is available. You have {current}.\n\nDownload the installer (3 MB) while you keep working. WBTunes will ask before closing to install it and reopen.";
        const string RetryCheck = "Check the internet connection, then try again.", RetryDownload = "then choose Help > Check for Updates to try again.";
        try
        {
            await Case("Up to date", async () =>
            {
                github.Release = _ => Task.FromResult(Json(current));
                foreach (var how in new[] { "Close", "Esc", "the close button" })
                {
                    Check(); var shown = await Wait("WBTunes is up to date");
                    Expect(shown, "Check for Updates", $"You have WBTunes {current}.", ["Release notes", "Close"], null);
                    if (how == "Close") Press(shown, how); else if (how == "Esc") Escape(shown); else Later(shown.Window.Close);
                    await Gone(how);
                }
            });
            await Case("Available", async () =>
            {
                github.Release = _ => Task.FromResult(Json(New)); github.Downloads = 0;
                Check(); var shown = await Wait("A new version is available");
                Expect(shown, "Update available", available, offer, "Download and install");
                Press(shown, "Later"); await Gone("Later");
                Pill(); shown = await Wait("A new version is available");
                Expect(shown, "Update available", available, offer, "Download and install");
                Escape(shown); await Gone("Esc");
                if (github.Downloads != 0 || pill.Visibility != Visibility.Visible) throw new Exception("Later started a download or hid the sidebar button");
            });
            await Case("Available during a library operation", async () =>
            {
                github.Release = _ => Task.FromResult(Json(New)); Field("busy").SetValue(window, true);
                Check(); Expect(await Wait("A new version is available"), "Update available", available, offer, "Download and install");
            });
            await Case("Quick check", async () =>
            {
                var checking = false; github.Release = async token => { await Task.Delay(200, token); return Json(current); };
                Check(); await Until(() => { var shown = Read(); checking |= shown?.Heading.StartsWith("Checking") == true; return shown?.Heading == "WBTunes is up to date"; });
                if (checking || Read() == null) throw new Exception("a check of a fifth of a second showed the checking window or no result");
            });
            await Case("Checking", async () =>
            {
                var answer = new TaskCompletionSource<HttpResponseMessage>(); github.Release = answer.Task.WaitAsync; github.Checks = 0;
                Check(); var shown = await Wait("Checking for updates…");
                Expect(shown, "Check for Updates", "", ["Cancel"], null);
                if (Program.Descendants(shown.Window).OfType<ProgressBar>().SingleOrDefault() is not { IsIndeterminate: true }) throw new Exception("no progress indicator");
                Check(); await Task.Delay(700);
                if (github.Checks != 1 || Read()?.Window != shown.Window) throw new Exception("a second check didn't keep to the open window");
                var middle = shown.Window.Top + shown.Window.ActualHeight / 2;
                answer.SetResult(Json(New)); var result = await Wait("A new version is available");
                if (result.Window != shown.Window) throw new Exception("the result opened another window");
                Expect(result, "Update available", available, offer, "Download and install");
                await Task.Delay(100);
                if (Math.Abs(shown.Window.Top + shown.Window.ActualHeight / 2 - middle) > 1.5) throw new Exception("the window isn't centered anymore after growing");
            });
            await Case("Canceling a check", async () =>
            {
                foreach (var how in new[] { "Cancel", "Esc", "the close button" })
                {
                    var stopped = false; github.Release = async token => { try { await Task.Delay(-1, token); } finally { stopped = true; } return Json(New); };
                    Check(); var shown = await Wait("Checking for updates…");
                    if (how == "Cancel") Press(shown, how); else if (how == "Esc") Escape(shown); else Later(shown.Window.Close);
                    await Gone(how); await Task.Delay(100);
                    if (!stopped || Dialogs().Length > 0 || Noticed()) throw new Exception($"{how} didn't stop the check quietly");
                    github.Release = _ => Task.FromResult(Json(current)); Check(); shown = await Wait("WBTunes is up to date"); Press(shown, "Close"); await Gone("Close");
                }
            });
            foreach (var (name, error, text) in new (string, Func<Task<HttpResponseMessage>>, string)[]
            {
                ("offline", () => Fail(new HttpRequestException("No such host is known. (api.github.com:443)")), $"GitHub couldn't be reached. {RetryCheck}"),
                ("limited", () => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)), "GitHub is limiting how often this computer can ask. Try again in an hour."),
                ("GitHub's fault", () => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)), "GitHub is having a problem. Try again later."),
                ("no release", () => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)), $"GitHub has no WBTunes release to install. Try again later, or see {HelpLinks.Releases}."),
                ("unreadable", () => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") }), $"GitHub's answer couldn't be read. Try again later, or see {HelpLinks.Releases}."),
            })
                await Case($"Check failed, {name}", async () =>
                {
                    github.Release = _ => error(); Check(); var shown = await Wait("WBTunes couldn't check for updates");
                    Expect(shown, "Check for Updates", text, ["Close"], null); Escape(shown); await Gone("Esc");
                });
            await Case("Automatic check", async () =>
            {
                foreach (var (answer, offered) in new (Func<Task<HttpResponseMessage>>, bool)[] { (() => Task.FromResult(Json(current)), false), (() => Fail(new HttpRequestException("offline")), false), (() => Task.FromResult(Json(New)), true) })
                {
                    github.Release = _ => answer(); await (Task)Method("CheckForUpdateAsync").Invoke(window, null)!; await Task.Delay(700);
                    if (Dialogs().Length > 0 || Noticed() || pill.IsVisible != offered) throw new Exception("it showed a window or notice, or the wrong sidebar button");
                }
            });
            await Case("Downloading", async () =>
            {
                var gate = new TaskCompletionSource(); await StartDownload(gate);
                foreach (var open in new[] { Check, Pill })
                {
                    open(); var shown = await Wait("Downloading the update");
                    Expect(shown, "Update available", "1 MB of 3 MB\n\nYou can keep working.", ["Cancel download", "Close"], null);
                    if (Program.Descendants(shown.Window).OfType<ProgressBar>().SingleOrDefault() is not { IsIndeterminate: false, Value: > .3 and < .4 }) throw new Exception("the bar doesn't show a third");
                    Press(shown, "Close"); await Gone("Close");
                    if (!IsDownloading()) throw new Exception("Close stopped the download");
                }
                Check(); var last = await Wait("Downloading the update"); gate.SetResult();
                var ready = await Wait("The update is ready");
                if (ready.Window != last.Window) throw new Exception("the finished download opened another window");
                ExpectFocusOnLater(ready);
            });
            await Case("Canceling a download", async () =>
            {
                await StartDownload(new()); Check(); Press(await Wait("Downloading the update"), "Cancel download"); await Gone("Cancel download");
                if (!await Until(() => !IsDownloading()) || Noticed() || pillText.Text != "Update Available" || !pill.IsEnabled) throw new Exception("the download didn't stop quietly");
                if (Directory.GetFiles(UpdateService.WorkDirectory, "*.partial").Length > 0) throw new Exception("a part of the installer was left behind");
                Check(); await Wait("A new version is available");
            });
            foreach (var (name, answer, text) in new (string, Func<HttpResponseMessage>, string)[]
            {
                ("offline", () => throw new HttpRequestException("No such host is known."), $"GitHub couldn't be reached. Check the internet connection, {RetryDownload}"),
                ("connection lost", () => { var gate = new TaskCompletionSource(); gate.SetException(new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely.")); return Held(gate); }, $"The connection to GitHub was lost. Check the internet connection, {RetryDownload}"),
                ("installer gone", () => new HttpResponseMessage(HttpStatusCode.NotFound), "GitHub no longer has this installer. Choose Help > Check for Updates to look for a newer one."),
            })
                await Case($"Download failed, {name}", async () =>
                {
                    github.Release = _ => Task.FromResult(Json(New)); github.Installer = _ => Task.FromResult(answer());
                    Check(); Press(await Wait("A new version is available"), "Download and install");
                    var shown = await Wait("The update couldn't be downloaded"); Expect(shown, "Update available", text, ["Close"], null);
                    Escape(shown); await Gone("Esc");
                    if (pillText.Text != "Update Available" || !pill.IsEnabled || !pill.IsVisible) throw new Exception("the sidebar button doesn't offer the update again");
                });
            await Case("Download failed, damaged", async () =>
            {
                github.Release = _ => Task.FromResult(Json(New, new string('a', 64))); github.Installer = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(installer) });
                Check(); Press(await Wait("A new version is available"), "Download and install");
                Expect(await Wait("The update couldn't be downloaded"), "Update available", $"The downloaded installer was damaged, so WBTunes deleted it. Choose Help > Check for Updates to try again.", ["Close"], null);
            });
            await Case("Ready to install", async () =>
            {
                var gate = new TaskCompletionSource(); await StartDownload(gate); gate.SetResult();
                var ready = $"WBTunes will close, install {New} and reopen. Windows will ask for permission.";
                // It opens by itself while someone may be typing, so a stray Enter or Space must not install.
                foreach (var how in new[] { "Enter", "Space", "Later", "Esc" })
                {
                    var shown = await Wait("The update is ready"); Expect(shown, "Update ready", ready, ["Later", "Install now"], "Install now");
                    ExpectFocusOnLater(shown);
                    if (how == "Later") Press(shown, how); else Type(shown, how switch { "Enter" => Key.Enter, "Space" => Key.Space, _ => Key.Escape });
                    await Gone(how); if ((bool)Field("installPendingUpdate").GetValue(window)!) throw new Exception($"{how} installs");
                    Check();
                }
                Press(await Wait("The update is ready"), "Later"); await Gone("Later");
                // A library operation has to finish first; the button wakes up by itself when it does.
                Field("busy").SetValue(window, true); Pill(); var waiting = await Wait("The update is ready");
                Expect(waiting, "Update ready", ready + "\n\nWBTunes is still working on your library. Let that finish first.", ["Later", "Install now"], "Install now");
                if (waiting.Button("Install now").IsEnabled) throw new Exception("it can be installed during a library operation");
                Field("busy").SetValue(window, false);
                if (!await Until(() => waiting.Button("Install now").IsEnabled && Read()!.Text == ready)) throw new Exception("Install now stayed off after the operation");
                // As if WBTunes were closing already, so that this stops short of closing it and starting the installer.
                Field("closing").SetValue(window, true); Press(waiting, "Install now"); await Gone("Install now");
                if (!(bool)Field("installPendingUpdate").GetValue(window)!) throw new Exception("Install now doesn't install");
            });
            await Case("Installer can't start", async () =>
            {
                // A file where the update folder belongs, so the helper can't be written and nothing starts.
                Directory.Delete(UpdateService.WorkDirectory, true); File.WriteAllText(Path.Combine(temp, Folder), "");
                try
                {
                    var setup = Path.Combine(temp, "Setup.exe"); Field("pendingUpdateSetup").SetValue(window, setup); Field("pendingUpdateVersion").SetValue(window, New); Field("installPendingUpdate").SetValue(window, true); Field("closing").SetValue(window, true);
                    Later(() => Method("LaunchPendingUpdate").Invoke(window, null));
                    var shown = await Wait("The update couldn't be started");
                    if (!shown.Text.EndsWith($"\n\nWBTunes will close now. To install the update, run {setup}.")) throw new Exception($"the text is \"{shown.Text}\"");
                    Expect(shown, "Update ready", shown.Text, ["Close"], null); Press(shown, "Close"); await Gone("Close");
                }
                finally { File.Delete(Path.Combine(temp, Folder)); }
            });
        }
        finally
        {
            UpdateService.AnswerWith(new FakeGitHub());
            foreach (var (name, value) in saved) Environment.SetEnvironmentVariable(name, value);
        }
        if (problems.Count > 0) throw new Exception($"{problems.Count} of {problems.Count + passed} update states are wrong:\n  " + string.Join("\n  ", problems));
        Console.WriteLine($"PASS Every update state shows in the one update window, with its own title, text and buttons ({passed} cases)");
    }
}
