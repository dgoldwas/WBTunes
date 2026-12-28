using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WBTunes.Audio;

namespace WBTunes.Desktop;

/// <summary>Active Shares: the zips with links, how often each was downloaded, and ways to copy a link, set a password or stop sharing.</summary>
internal sealed class SharesWindow : Window
{
    readonly ShareServer server;
    readonly ListView list = new() { SelectionMode = SelectionMode.Extended };
    readonly TextBlock empty = new() { Text = "Nothing is shared. Right-click songs or an album and choose Share… to make a link.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    readonly Button copy = new() { Content = "Copy link", Padding = new Thickness(10, 4, 10, 4) };
    readonly Button password = new() { Content = "Password…", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4) };
    readonly Button reveal = new() { Content = "Show in Explorer", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4) };
    readonly Button stop = new() { Content = "Stop sharing…", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4) };

    sealed record Row(SharedFile Share)
    {
        public string Name => Share.Name;
        public string Size => MainWindow.FormatBytes(Share.Size);
        public string Shared => Share.Created.ToLocalTime().ToString("g");
        public string Downloads => Share.Downloads == 0 ? "None yet" : $"{Share.Downloads:N0}{(Share.LastDownloaded is { } last ? $" · last {last.ToLocalTime():g}" : "")}";
        public string Protection => Share.HasPassword ? "Password" : "Anyone with the link";
    }

    public SharesWindow(Window owner, ShareServer server)
    {
        this.server = server;
        Owner = owner; Title = "Active Shares"; Width = 860; Height = 480; MinWidth = 600; MinHeight = 320; WindowStartupLocation = WindowStartupLocation.CenterOwner; WindowPlacement.Remember(this, "ActiveShares");
        var panel = new DockPanel { Margin = new Thickness(16) }; Content = panel;
        var intro = new TextBlock { Text = "Each link works while this computer is on and WBTunes is open. Stopping a share ends its link and moves its zip to the Recycle Bin.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(intro, Dock.Top); panel.Children.Add(intro);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(copy); buttons.Children.Add(password); buttons.Children.Add(reveal); buttons.Children.Add(stop);
        DockPanel.SetDock(status, Dock.Bottom); panel.Children.Add(status);
        DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons);
        DockPanel.SetDock(empty, Dock.Top); panel.Children.Add(empty);
        var columns = new GridView();
        foreach (var (header, path, width) in new[] { ("Name", nameof(Row.Name), 260.0), ("Size", nameof(Row.Size), 75.0), ("Shared", nameof(Row.Shared), 130.0), ("Downloads", nameof(Row.Downloads), 160.0), ("Who can download", nameof(Row.Protection), 145.0) })
            columns.Columns.Add(new GridViewColumn { Header = header, DisplayMemberBinding = new System.Windows.Data.Binding(path), Width = width });
        list.View = columns; panel.Children.Add(list);

        copy.Click += (_, _) => Copy();
        password.Click += (_, _) => ChangePassword();
        reveal.Click += (_, _) => { if (Selected().FirstOrDefault() is { } share) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{share.Path}\"") { UseShellExecute = true }); };
        stop.Click += (_, _) => Stop();
        list.SelectionChanged += (_, _) => UpdateButtons();
        list.MouseDoubleClick += (_, e) => { if (Selected().Count == 1) { e.Handled = true; Copy(); } };
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete) { e.Handled = true; Stop(); }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; Copy(); }
        };
        // Downloads change the counts while the window is open.
        void Changed() => Dispatcher.BeginInvoke(Load);
        server.Changed += Changed; Closed += (_, _) => server.Changed -= Changed;
        Load();
    }

    IReadOnlyList<SharedFile> Selected() => list.SelectedItems.Cast<Row>().Select(row => row.Share).ToArray();
    void Load()
    {
        var chosen = Selected().Select(share => share.Token).ToHashSet();
        var rows = server.Shares().Select(share => new Row(share)).ToArray();
        list.ItemsSource = rows;
        foreach (var row in rows.Where(row => chosen.Contains(row.Share.Token))) list.SelectedItems.Add(row);
        empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        list.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateButtons();
    }
    void UpdateButtons()
    {
        var selected = Selected();
        copy.IsEnabled = password.IsEnabled = reveal.IsEnabled = selected.Count == 1;
        stop.IsEnabled = selected.Count > 0;
        copy.Content = selected is [{ HasPassword: true }] ? "Copy link and password" : "Copy link";
    }

    void Copy()
    {
        if (Selected() is not [var share]) return;
        var secret = share.HasPassword ? server.Password(share.Token) : null;
        var text = secret == null ? share.Link : $"{share.Link}\nPassword: {secret}";
        try { Clipboard.SetText(text); status.Text = secret == null ? "Link copied." : "Link and password copied."; }
        catch (System.Runtime.InteropServices.ExternalException ex) { status.Text = "Couldn't copy: " + ex.Message; }
    }

    void ChangePassword()
    {
        if (Selected() is not [var share]) return;
        var card = new GlassCard(this, "Password for " + share.Name, 480) { Window = { Title = "Share password" } };
        card.AddText("Anyone opening the link must type this password before the download starts. Changing it signs out everyone who used the old one.", 12);
        var box = new TextBox { Text = server.Password(share.Token) ?? Suggest() };
        var suggest = new Button { Content = "Suggest", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4) };
        suggest.Click += (_, _) => { box.Text = Suggest(); box.Focus(); box.SelectAll(); };
        var row = new DockPanel(); DockPanel.SetDock(suggest, Dock.Right); row.Children.Add(suggest); row.Children.Add(box);
        card.Body.Children.Add(row);
        string? result = null; var chosen = false;
        if (share.HasPassword) card.AddButton("Remove password", () => { chosen = true; card.Window.Close(); });
        card.AddButton("Cancel", () => card.Window.Close(), cancel: true);
        card.AddButton("Save", () => { if (box.Text.Trim().Length == 0) { box.Focus(); return; } result = box.Text.Trim(); chosen = true; card.Window.Close(); }, primary: true);
        card.Window.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        card.Window.ShowDialog();
        if (!chosen) return;
        try
        {
            server.SetPassword(share.Token, result);
            status.Text = result == null ? "Password removed. Anyone with the link can download it." : "Password saved. Copy the link and password to send them.";
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    /// <summary>Easy to read out or type: no 0/O or 1/l/I.</summary>
    static string Suggest()
    {
        const string letters = "abcdefghijkmnpqrstuvwxyz23456789";
        var groups = Enumerable.Range(0, 3).Select(_ => new string(Enumerable.Range(0, 4).Select(_ => letters[RandomNumberGenerator.GetInt32(letters.Length)]).ToArray()));
        return string.Join("-", groups);
    }

    void Stop()
    {
        var shares = Selected();
        if (shares.Count == 0) return;
        var what = shares.Count == 1 ? shares[0].Name : $"{shares.Count} shares";
        if (MessageBox.Show(this, $"Stop sharing {what}?\n\nThe link stops working, and the zip moves to the Recycle Bin. Your music isn't touched.", "Delete share", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var problems = new List<string>();
        foreach (var share in shares)
        {
            server.Remove(share.Token);
            try { if (File.Exists(share.Path)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(share.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { problems.Add($"{share.Name}: {ex.Message}"); }
        }
        status.Text = problems.Count == 0 ? (shares.Count == 1 ? "Sharing stopped." : $"Stopped {shares.Count} shares.") : "The links stopped, but some zips couldn't be moved to the Recycle Bin: " + string.Join("; ", problems);
        Load();
    }
}
