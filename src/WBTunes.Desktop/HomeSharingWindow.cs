using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WBTunes.Audio;
using WBTunes.Core;

namespace WBTunes.Desktop;

internal sealed class HomeSharingWindow : Window
{
    private readonly LibraryStore store;
    private readonly string mediaRoot;
    private readonly TextBox code = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 65 };
    private readonly ListView tracks = new() { SelectionMode = SelectionMode.Extended };
    private ListViewItem? dragItem;
    private Point dragStart;
    private bool deferredClick;
    private readonly TextBox search = new() { Width = 160, Margin = new Thickness(8, 8, 0, 0), IsEnabled = false, ToolTip = "Search the connected library" };
    private readonly Button find = new() { Content = "Search", Margin = new Thickness(4, 8, 0, 0), IsEnabled = false };
    private readonly Button previous = new() { Content = "Previous", Margin = new Thickness(8, 8, 0, 0), IsEnabled = false };
    private readonly Button next = new() { Content = "Next", Margin = new Thickness(8, 8, 0, 0), IsEnabled = false };
    private int offset;
    private bool transferring;
    private readonly TextBlock status = new() { Text = "Share this library or enter a connection code.", Margin = new Thickness(0, 8, 0, 0) };
    private readonly ProgressBar progress = new() { Height = 8, Margin = new Thickness(0, 6, 0, 0), Minimum = 0, Maximum = 100 };
    private readonly Button connect = new() { Content = "Connect", Margin = new Thickness(0, 8, 8, 0), Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button copy = new() { Content = "Copy selected to library", Margin = new Thickness(0, 8, 8, 0), Padding = new Thickness(10, 4, 10, 4), IsEnabled = false };
    private readonly CancellationTokenSource closing = new();
    private HomeSharingSession session;
    private readonly bool ownsSession;
    private HomeShareClient? client;
    private ShareTicket? ticket;
    public bool Imported { get; private set; }
    public event Action<ShareTicket>? Connected;
    bool announced;

    public HomeSharingWindow(Window owner, LibraryStore library, string managedRoot) : this(owner, library, managedRoot, new HomeSharingSession(), true) { }
    public HomeSharingWindow(Window owner, LibraryStore library, string managedRoot, HomeSharingSession sharedSession) : this(owner, library, managedRoot, sharedSession, false) { }
    private HomeSharingWindow(Window owner, LibraryStore library, string managedRoot, HomeSharingSession sharedSession, bool ownSession)
    {
        session = sharedSession; ownsSession = ownSession;
        Owner = owner; Title = "Home Sharing"; Width = 850; Height = 620; MinWidth = 600; MinHeight = 400; WindowStartupLocation = WindowStartupLocation.CenterOwner; WindowPlacement.Remember(this, "HomeSharing");
        store = library; mediaRoot = managedRoot;
        var panel = new DockPanel { Margin = new Thickness(16) }; Content = panel;
        var header = new StackPanel(); DockPanel.SetDock(header, Dock.Top); panel.Children.Add(header);
        header.Children.Add(new TextBlock { Text = "Start sharing and send the connection code once. Trusted computers reconnect automatically while WBTunes is open and both computers can reach each other.", TextWrapping = TextWrapping.Wrap });
        var shareButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) }; header.Children.Add(shareButtons);
        var start = new Button { Content = "Start sharing this library", Padding = new Thickness(10, 4, 10, 4) }; shareButtons.Children.Add(start);
        var stop = new Button { Content = "Stop sharing", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4), IsEnabled = false }; shareButtons.Children.Add(stop);
        start.Click += (_, _) =>
        {
            try
            {
                var addresses = Dns.GetHostAddresses(Dns.GetHostName()).Where(x => x.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(x)).Select(x => x.ToString()).ToArray();
                if (addresses.Length == 0) throw new IOException("No local IPv4 network address was found.");
                var address = addresses.Length == 1 ? addresses[0] : Dialogs.Choose(this, "Choose network", "Choose the address reachable by the other computer", addresses);
                if (address == null) return;
                session.Start(store, address); code.Text = session.Code; start.IsEnabled = false; stop.IsEnabled = true;
                status.Text = "Sharing is on. Give the connection code only to someone you trust; allow WBTunes through Windows Firewall on private networks if prompted.";
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Home Sharing"); }
        };
        stop.Click += (_, _) => { session.Stop(); start.IsEnabled = true; stop.IsEnabled = false; code.Clear(); status.Text = "Sharing stopped. Trusted computers will reconnect if sharing is started again."; };
        header.Children.Add(new TextBlock { Text = "Connection code — paste the code from the sharing computer here", Margin = new Thickness(0, 2, 0, 4) }); header.Children.Add(code);
        var copyCode = new Button { Content = "Copy connection code", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        var codeButtons = new StackPanel { Orientation = Orientation.Horizontal }; header.Children.Add(codeButtons);
        copyCode.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(code.Text)) Clipboard.SetText(code.Text.Trim()); }; codeButtons.Children.Add(copyCode);
        var pasteCode = new Button { Content = "Paste connection code", Margin = new Thickness(8, 6, 0, 0), ToolTip = "Paste the complete code copied from the other computer" };
        pasteCode.Click += (_, _) => { try { if (Clipboard.ContainsText()) { code.Text = Clipboard.GetText().Trim(); code.Focus(); } else status.Text = "The clipboard does not contain a connection code."; } catch (Exception ex) { status.Text = "Could not read the clipboard: " + ex.Message; } };
        codeButtons.Children.Add(pasteCode);
        var remembered = new ComboBox { MinWidth = 220, Margin = new Thickness(0, 8, 8, 0), DisplayMemberPath = "LibraryName" };
        var forget = new Button { Content = "Disconnect selected computer", Margin = new Thickness(0, 8, 0, 0) };
        var rememberedRow = new StackPanel { Orientation = Orientation.Horizontal }; header.Children.Add(rememberedRow); rememberedRow.Children.Add(remembered); rememberedRow.Children.Add(forget);
        void UpdateRemembered() { remembered.ItemsSource = session.Remembered.ToArray(); if (remembered.Items.Count > 0) remembered.SelectedIndex = 0; forget.IsEnabled = remembered.Items.Count > 0; }
        forget.Click += (_, _) => { if (remembered.SelectedItem is ShareTicket selected) { session.Forget(selected.LibraryId); UpdateRemembered(); status.Text = "Computer disconnected and forgotten."; } };
        session.RememberedChanged += UpdateRemembered; UpdateRemembered();
        var actions = new StackPanel { Orientation = Orientation.Horizontal }; header.Children.Add(actions); actions.Children.Add(connect); actions.Children.Add(copy); actions.Children.Add(search);
        actions.Children.Add(find); actions.Children.Add(previous); actions.Children.Add(next);
        find.Click += async (_, _) => { offset = 0; await LoadPageAsync(); };
        previous.Click += async (_, _) => { offset = Math.Max(0, offset - 500); await LoadPageAsync(); };
        next.Click += async (_, _) => { offset += 500; await LoadPageAsync(); };
        var footer = new StackPanel(); DockPanel.SetDock(footer, Dock.Bottom); panel.Children.Add(footer); footer.Children.Add(progress); footer.Children.Add(status);
        var grid = new GridView(); grid.Columns.Add(new GridViewColumn { Header = "Title", DisplayMemberBinding = new System.Windows.Data.Binding("Metadata.Title"), Width = 280 });
        grid.Columns.Add(new GridViewColumn { Header = "Artist", DisplayMemberBinding = new System.Windows.Data.Binding("Metadata.Artist"), Width = 190 });
        grid.Columns.Add(new GridViewColumn { Header = "Album", DisplayMemberBinding = new System.Windows.Data.Binding("Metadata.Album"), Width = 200 }); tracks.View = grid; panel.Children.Add(tracks);
        tracks.PreviewMouseLeftButtonDown += TracksPressed;
        tracks.PreviewMouseLeftButtonUp += TracksReleased;
        tracks.PreviewMouseMove += TracksMoved;
        connect.Click += Connect_Click; copy.Click += Copy_Click;
        if (session.IsSharing) { code.Text = session.Code; start.IsEnabled = false; stop.IsEnabled = true; status.Text = "Sharing is on; WBTunes can remain open while the other computer connects."; }
        Closed += (_, _) => { closing.Cancel(); session.RememberedChanged -= UpdateRemembered; if (ownsSession) session.Dispose(); };
    }
    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        connect.IsEnabled = false; copy.IsEnabled = false; search.IsEnabled = false; find.IsEnabled = false;
        client = null; ticket = null; announced = false; tracks.ItemsSource = null; previous.IsEnabled = false; next.IsEnabled = false;
        try
        {
            ticket = HomeShareCode.Parse(code.Text);
            client = new HomeShareClient(ticket); offset = 0; await LoadPageAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { status.Text = "Could not connect."; MessageBox.Show(this, ex.Message, "Home Sharing"); }
        finally { connect.IsEnabled = true; }
    }
    private async Task LoadPageAsync()
    {
        if (client == null) return;
        connect.IsEnabled = false; copy.IsEnabled = false; previous.IsEnabled = false; next.IsEnabled = false;
        try
        {
            status.Text = "Loading shared library…";
            var result = await client.ListPageAsync(offset, search.Text.Trim(), closing.Token);
            if (!announced && ticket != null) { announced = true; session.Remember(ticket); Connected?.Invoke(ticket); }
            tracks.ItemsSource = result; search.IsEnabled = true; find.IsEnabled = true; copy.IsEnabled = result.Count > 0; previous.IsEnabled = offset > 0; next.IsEnabled = result.Count == 500;
            status.Text = $"Connected: showing {offset + (result.Count > 0 ? 1 : 0):N0}–{offset + result.Count:N0}. Select tracks to copy or drag them to your desktop or a folder.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { status.Text = "Could not load shared library."; MessageBox.Show(this, ex.Message, "Home Sharing"); }
        finally { connect.IsEnabled = true; }
    }
    private void TracksPressed(object sender, MouseButtonEventArgs e)
    {
        dragItem = ItemsControl.ContainerFromElement(tracks, e.OriginalSource as DependencyObject) as ListViewItem;
        dragStart = e.GetPosition(tracks);
        // Keep a multi-selection intact until we know whether this is a click or a drag.
        deferredClick = dragItem?.IsSelected == true && tracks.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None;
        if (deferredClick) e.Handled = true;
    }
    private void TracksReleased(object sender, MouseButtonEventArgs e)
    {
        if (deferredClick && dragItem != null && ItemsControl.ContainerFromElement(tracks, e.OriginalSource as DependencyObject) == dragItem)
        {
            tracks.SelectedItems.Clear();
            tracks.SelectedItems.Add(dragItem.Content);
            dragItem.Focus();
            e.Handled = true;
        }
        dragItem = null;
    }
    private void TracksMoved(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || dragItem?.IsSelected != true || ticket == null || transferring) return;
        var point = e.GetPosition(tracks);
        if (Math.Abs(point.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        dragItem = null;
        tracks.ReleaseMouseCapture();
        var selected = tracks.SelectedItems.Cast<SharedTrack>().ToArray();
        if (selected.Length == 0) return;
        e.Handled = true;
        var data = new MainWindow.RemoteDrag(ticket, selected).CreateData(closing.Token, new Progress<string>(message => status.Text = message));
        using var preview = new TrackDragPreview(this, selected.Select(item => item.Metadata).ToArray());
        DragDrop.DoDragDrop(tracks, data, DragDropEffects.Copy);
    }
    private async void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (client == null || ticket == null) return;
        var selected = tracks.SelectedItems.Cast<SharedTrack>().ToArray(); if (selected.Length == 0) return;
        var duplicateAction = SharedDuplicateAction.KeepExisting;
        var existing = store.FindExistingSharedTracks(ticket.LibraryId, selected.Select(item => (item.Id, item.Metadata)));
        if (existing.Count > 0)
        {
            if (Dialogs.SharedDuplicates(this, selected.Where(item => existing.ContainsKey(item.Id)).Select(item => item.Metadata.Title).ToArray(), selected.Length) is not { } choice) return;
            duplicateAction = choice;
        }
        copy.IsEnabled = false; connect.IsEnabled = false; transferring = true; int copied = 0, overwritten = 0, duplicates = 0, failed = 0;
        var failures = new List<string>(); var watch = System.Diagnostics.Stopwatch.StartNew();
        var tempRoot = Path.Combine(Path.GetTempPath(), "WBTunes-share-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(tempRoot);
        var service = new HomeShareImportService(store, client, ticket, mediaRoot, tempRoot, Path.Combine(App.DataDirectory, "journals"));
        try
        {
            for (int i = 0; i < selected.Length; i++)
            {
                closing.Token.ThrowIfCancellationRequested(); var item = selected[i];
                var eta = i == 0 ? "estimating" : TimeSpan.FromSeconds(watch.Elapsed.TotalSeconds * (selected.Length - i) / i).ToString(@"hh\:mm\:ss");
                status.Text = $"Copying {i + 1:N0} of {selected.Length:N0} · elapsed {watch.Elapsed:hh\\:mm\\:ss} · remaining {eta} · {item.Metadata.Title}";
                try
                {
                    var currentIndex = i;
                    var transferProgress = new Progress<(long Bytes, long Total)>(p =>
                    {
                        if (closing.IsCancellationRequested || !transferring) return;
                        var portion = p.Total > 0 ? (double)p.Bytes / p.Total : 0;
                        var completed = currentIndex + portion;
                        progress.Value = 100d * completed / selected.Length;
                        var remainingSeconds = completed > 0 ? watch.Elapsed.TotalSeconds * (selected.Length - completed) / completed : 0;
                        var remaining = completed > 0 && double.IsFinite(remainingSeconds) && remainingSeconds < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(remainingSeconds).ToString(@"hh\:mm\:ss") : "estimating";
                        status.Text = $"Copying {currentIndex + 1:N0} of {selected.Length:N0} · elapsed {watch.Elapsed:hh\\:mm\\:ss} · remaining {remaining} · {item.Metadata.Title}";
                    });
                    var result = await service.ImportAsync(item, null, closing.Token, duplicateAction, transferProgress);
                    if (result.AlreadyImported) duplicates++; else { if (result.Overwritten) overwritten++; else copied++; Imported = true; }
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { failed++; failures.Add($"{item.Metadata.Title}: {ex.Message}"); }
                finally { progress.Value = (i + 1) * 100d / selected.Length; }
            }
            status.Text = $"Copied {copied:N0}; overwrote {overwritten:N0}; already imported {duplicates:N0}; failed {failed:N0}.";
            if (failed > 0)
            {
                var dir = Path.Combine(App.DataDirectory, "Import Logs"); Directory.CreateDirectory(dir);
                var log = Path.Combine(dir, $"home-sharing-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log"); await File.WriteAllLinesAsync(log, failures);
                MessageBox.Show(this, $"{status.Text}\n\nFailure log: {log}", "Home Sharing");
            }
        }
        catch (OperationCanceledException) { status.Text = "Copy canceled; completed tracks remain in the library."; }
        finally { transferring = false; try { Directory.Delete(tempRoot, true); } catch (IOException) { } copy.IsEnabled = true; connect.IsEnabled = true; }
    }
}


internal sealed class HomeSharingSession : IDisposable
{
    private HomeShareServer? server;
    private LibraryStore? store;
    private List<ShareTicket> remembered = new();
    public IReadOnlyList<ShareTicket> Remembered => remembered;
    public event Action? RememberedChanged;
    public string Code { get; private set; } = "";
    public string LibraryName { get; set; } = "";
    public bool IsSharing => server != null;
    public void Initialize(LibraryStore library)
    {
        if (store != null) return;
        store = library;
        remembered = HomeShareStorage.Read<List<ShareTicket>>(library, "home-share-peers-v1") ?? new();
        var address = HomeShareStorage.Read<string>(library, "home-share-active-address-v1");
        if (!string.IsNullOrWhiteSpace(address)) StartCore(library, address);
    }
    public void Remember(ShareTicket ticket)
    {
        if (store == null) return;
        var next = remembered.Where(x => x.LibraryId != ticket.LibraryId).Append(ticket).ToList();
        HomeShareStorage.Write(store, "home-share-peers-v1", next); remembered = next; RememberedChanged?.Invoke();
    }
    public void Forget(string libraryId)
    {
        if (store == null) return;
        var next = remembered.Where(x => x.LibraryId != libraryId).ToList();
        HomeShareStorage.Write(store, "home-share-peers-v1", next); remembered = next; RememberedChanged?.Invoke();
    }
    public void Start(LibraryStore store, string address)
    {
        if (server != null) throw new InvalidOperationException("This library is already being shared.");
        this.store ??= store;
        StartCore(store, address);
        HomeShareStorage.Write(store, "home-share-active-address-v1", address);
    }
    private void StartCore(LibraryStore store, string address)
    {
        server = new HomeShareServer(store, LibraryName, persistent: true);
        Code = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(server.Ticket(address)));
    }
    public void Stop() { server?.Dispose(); server = null; Code = ""; if (store != null) HomeShareStorage.Write(store, "home-share-active-address-v1", ""); }
    public void Dispose() { server?.Dispose(); server = null; Code = ""; }
}
