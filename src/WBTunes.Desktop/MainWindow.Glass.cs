using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using WBTunes.Core;

namespace WBTunes.Desktop;

/// <summary>The Glass window chrome: the drawn title bar and window buttons, Mica, the narrow-window player row, and the selection shape in the song list.</summary>
public partial class MainWindow
{
    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr handle, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr handle, int index, int value);
    const int GwlStyle = -16, WsSysMenu = 0x80000;
    const int WmNcHitTest = 0x84, WmNcMouseMove = 0xA0, WmNcLButtonDown = 0xA1, WmNcLButtonUp = 0xA2, WmNcMouseLeave = 0x2A2, HtMaxButton = 9;
    /// <summary>The top bar's first row, which drags the window; the menus are in the row below it.</summary>
    const double TitleRowHeight = 40, ResizeBorder = 6;
    bool maximizeHovered, maximizePressed, narrowPlayerRow;
    /// <summary>Below this width the player row folds the times, volume slider and search field down to icons.</summary>
    const double NarrowWidth = 860;

    void InitializeGlassChrome()
    {
        // Mica needs the frame extended over the whole window and a transparent background for Windows to draw into.
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = TitleRowHeight - ResizeBorder, ResizeBorderThickness = new Thickness(ResizeBorder), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
            GlassFrameThickness = ThemePalette.BackdropSupported ? new Thickness(-1) : new Thickness(0, 0, 0, 1),
        });
        if (ThemePalette.BackdropSupported) Background = Brushes.Transparent;
        StateChanged += (_, _) => UpdateMaximizedLayout();
        SizeChanged += (_, _) => UpdatePlayerRowLayout();
        DpiChanged += (_, _) => UpdateMaximizedLayout();
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock)).AddValueChanged(ViewTitle, (_, _) => QueueOpenViewText());
        LibraryNavigation.SelectionChanged += (_, _) => QueueOpenViewText();
        DiscoverHost.IsVisibleChanged += (_, _) => QueueOpenViewText();
        InitializeWheelScrolling();
        VolumeArea.PreviewMouseWheel += (_, e) => { VolumeBar.Value = Math.Clamp(VolumeBar.Value + (e.Delta > 0 ? .05 : -.05), 0, 1); e.Handled = true; };
    }

    void EnableGlassBackdrop()
    {
        if (PresentationSource.FromVisual(this) is HwndSource source) source.AddHook(SnapLayoutHook);
        if (ThemePalette.BackdropSupported && !ThemePalette.EnableBackdrop(this))
        {
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = TitleRowHeight - ResizeBorder, ResizeBorderThickness = new Thickness(ResizeBorder), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false, GlassFrameThickness = new Thickness(0, 0, 0, 1) });
            SetResourceReference(BackgroundProperty, "WindowBackground");
        }
        else if (ThemePalette.BackdropSupported)
        {
            // With the frame extended for Mica, Windows also draws its own minimize, maximize and close buttons in the glass, behind
            // the app's. Without the system menu style it draws none, and the app's buttons, Alt+F4 and Snap layouts still work.
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, GwlStyle, GetWindowLong(handle, GwlStyle) & ~WsSysMenu);
        }
        UpdateMaximizedLayout();
    }

    /// <summary>A maximized window reaches past the screen by its resize frame; the content steps in by the same amount.</summary>
    void UpdateMaximizedLayout()
    {
        var maximized = WindowState == WindowState.Maximized;
        if (maximized)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var pixels = GetSystemMetricsForDpi(32, (uint)dpi.PixelsPerInchX) + GetSystemMetricsForDpi(92, (uint)dpi.PixelsPerInchX);
            RootGrid.Margin = new Thickness(pixels / dpi.DpiScaleX);
        }
        else RootGrid.Margin = new Thickness(0);
        // The caption is counted from below the resize border at the window's top edge, not from where the first row starts.
        WindowChrome.GetWindowChrome(this).CaptionHeight = RootGrid.Margin.Top + TitleRowHeight - ResizeBorder;
        MaximizeButton.Content = maximized ? "" : "";
        MaximizeButton.ToolTip = maximized ? "Restore down" : "Maximize";
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, maximized ? "Restore down" : "Maximize");
    }

    bool openViewTextPending;
    /// <summary>Names the open view in the top bar once the switch to it is complete, since it changes several things in turn.</summary>
    void QueueOpenViewText()
    {
        if (openViewTextPending) return;
        openViewTextPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { openViewTextPending = false; UpdateOpenViewText(); });
    }

    /// <summary>The playlist or shared library being shown, or else the sidebar's name for the part of the library: Songs, Albums and so on.</summary>
    void UpdateOpenViewText()
    {
        var name = playlistId.HasValue || RemoteView ? ViewTitle.Text
            : LibraryNavigation.SelectedItem is ListBoxItem { Content: Panel row } ? row.Children.OfType<TextBlock>().Last().Text : "";
        OpenViewText.Text = string.IsNullOrWhiteSpace(name) ? "" : $"— {name.ReplaceLineEndings(" ")}";
    }

    void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximized();
    void CloseWindow_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);
    void ToggleMaximized() { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); }

    /// <summary>Tells Windows the maximize button is there, so hovering it offers Snap layouts as it does in other Windows 11 apps.</summary>
    IntPtr SnapLayoutHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case WmNcHitTest:
                if (OverMaximizeButton(lParam)) { SetMaximizeHover(true); handled = true; return new IntPtr(HtMaxButton); }
                SetMaximizeHover(false);
                break;
            case WmNcLButtonDown when wParam.ToInt32() == HtMaxButton:
                maximizePressed = true; handled = true; MaximizeButton.Background = (Brush)FindResource("QuietFillPressed");
                break;
            case WmNcLButtonUp when wParam.ToInt32() == HtMaxButton:
                handled = true;
                if (maximizePressed) { maximizePressed = false; SetMaximizeHover(false); ToggleMaximized(); }
                break;
            case WmNcMouseLeave:
                maximizePressed = false; SetMaximizeHover(false);
                break;
            case WmNcMouseMove when wParam.ToInt32() != HtMaxButton:
                SetMaximizeHover(false);
                break;
        }
        return IntPtr.Zero;
    }

    bool OverMaximizeButton(IntPtr lParam)
    {
        if (!MaximizeButton.IsVisible || NowPlayingOpen && !CaptionButtons.IsVisible) return false;
        var value = lParam.ToInt64();
        var screen = new Point((short)(value & 0xFFFF), (short)((value >> 16) & 0xFFFF));
        try
        {
            var point = MaximizeButton.PointFromScreen(screen);
            return point.X >= 0 && point.Y >= 0 && point.X < MaximizeButton.ActualWidth && point.Y < MaximizeButton.ActualHeight;
        }
        catch (InvalidOperationException) { return false; }
    }

    void SetMaximizeHover(bool hovered)
    {
        if (maximizeHovered == hovered) return;
        maximizeHovered = hovered;
        if (hovered) MaximizeButton.SetResourceReference(BackgroundProperty, "QuietFillHover"); else MaximizeButton.ClearValue(BackgroundProperty);
    }

    /// <summary>Folds the player row down at narrow widths: times go, volume becomes its button (the wheel still changes it), and search becomes
    /// a magnifier that opens back up while it has focus or text.</summary>
    void UpdatePlayerRowLayout()
    {
        if (!IsInitialized || SearchPill == null) return;
        var narrow = PlayerRow.ActualWidth > 0 && PlayerRow.ActualWidth < NarrowWidth;
        if (narrow != narrowPlayerRow)
        {
            narrowPlayerRow = narrow;
            ElapsedText.Visibility = RemainingText.Visibility = VolumeBar.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            MuteButton.ToolTip = narrow ? "Mute (scroll to change the volume)" : settings.Muted ? "Unmute" : "Mute";
        }
        var folded = narrow && !SearchBox.IsKeyboardFocusWithin && SearchBox.Text.Length == 0 && !SearchField.IsDropDownOpen;
        // Wide, search takes whatever the capsule leaves once it reaches its widest.
        SearchPill.Width = folded ? 34 : double.NaN;
        SearchPill.HorizontalAlignment = folded ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        // A quarter of the row, unless it's folded to its magnifier and the player can have the room.
        SearchColumn.Width = folded ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        SearchColumn.MinWidth = folded ? 0 : 254;
        SearchTextArea.Visibility = SearchField.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        SearchIcon.Visibility = folded ? Visibility.Visible : Visibility.Collapsed;
        SearchPill.Margin = new Thickness(narrow ? 8 : 14, 0, 0, 0);
        if (folded) SearchShortcutHint.Visibility = Visibility.Collapsed; else SearchShortcutHint.ClearValue(VisibilityProperty);
    }

    void SearchPill_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (SearchBox.IsKeyboardFocusWithin) return;
        SearchTextArea.Visibility = SearchField.Visibility = Visibility.Visible; SearchIcon.Visibility = Visibility.Collapsed;
        SearchBox.Focus(); Keyboard.Focus(SearchBox);
        e.Handled = true;
    }
    void SearchBox_FocusChanged(object sender, KeyboardFocusChangedEventArgs e) => UpdatePlayerRowLayout();
    void PlayerRow_SizeChanged(object sender, SizeChangedEventArgs e) => UpdatePlayerRowLayout();

    const string SharedNoShuffle = "Shuffle plays songs from your own library. Play songs from a shared library one list at a time.";
    async void ShuffleView_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteView) { Status.Text = SharedNoShuffle; return; }
        try
        {
            if (FromBrowser(sender) && !await BrowserSettledAsync()) return;
            var query = Query(false);
            var first = (await Task.Run(() => store.QueryQueue(query))).FirstOrDefault();
            if (first == null) { Status.Text = "There's nothing in this list to shuffle."; return; }
            await PlayQueryAsync(query, first, shuffle: true);
        }
        catch (Exception ex) { Report(ex); }
    }
    void BrowserOptions_Click(object sender, RoutedEventArgs e)
    {
        if (ColumnBrowserMenu.IsChecked != true) { SetColumnBrowserVisible(true); SaveSettings(); }
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => BrowserOptionsPopup.IsOpen = true);
    }
    void BrowserToggle_Click(object sender, RoutedEventArgs e) { SetColumnBrowserVisible(BrowserToggle.IsChecked == true); SaveSettings(); }
    void ColumnsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ColumnsButton.ContextMenu is not { } menu) return;
        PopulateColumnMenu(menu);
        menu.PlacementTarget = ColumnsButton; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true;
    }

    /// <summary>The artist and album after the title in the player capsule.</summary>
    static string NowDetail(string artist, string album)
    {
        var parts = new[] { artist, album }.Where(part => !string.IsNullOrWhiteSpace(part)).ToArray();
        return string.Join(" · ", parts);
    }

    // The rows the list has drawn right now. Only these need their selection shape worked out, however long the list is.
    readonly HashSet<DataGridRow> realizedRows = new();
    bool rowShapesPending;
    void Tracks_LoadingRow(object? sender, DataGridRowEventArgs e) { realizedRows.Add(e.Row); QueueRowShapes(); }
    void Tracks_UnloadingRow(object? sender, DataGridRowEventArgs e) => realizedRows.Remove(e.Row);
    void QueueRowShapes()
    {
        if (rowShapesPending) return;
        rowShapesPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, UpdateRowShapes);
    }

    /// <summary>A run of selected songs reads as one rounded shape: only its first row rounds its top corners and only its last its bottom ones.</summary>
    void UpdateRowShapes()
    {
        rowShapesPending = false;
        if (realizedRows.Count == 0) return;
        var byIndex = new Dictionary<int, DataGridRow>(realizedRows.Count);
        foreach (var row in realizedRows) { var index = row.GetIndex(); if (index >= 0) byIndex[index] = row; }
        var grouping = SelectedGroupField();
        var blocks = AlbumBlocksActive;
        foreach (var (index, row) in byIndex)
        {
            if (!row.IsSelected) { if (RowShape.GetCorners(row) != RowShape.Round) RowShape.SetCorners(row, RowShape.Round); continue; }
            var above = Joins(index - 1, row); var below = Joins(index + 1, row);
            var corners = new CornerRadius(above ? 0 : 6, above ? 0 : 6, below ? 0 : 6, below ? 0 : 6);
            if (RowShape.GetCorners(row) != corners) RowShape.SetCorners(row, corners);
        }

        bool Joins(int index, DataGridRow row)
        {
            if (index < 0 || index >= TracksGrid.Items.Count) return false;
            var other = byIndex.TryGetValue(index, out var neighbour) ? neighbour.Item : TracksGrid.Items[index];
            var selected = neighbour?.IsSelected ?? TracksGrid.SelectedItems.Contains(other);
            if (!selected || row.Item is not TrackRow mine || other is not TrackRow theirs) return false;
            // A run never reaches across an album's heading or a group's.
            if (blocks) return ReferenceEquals(mine.Block, theirs.Block);
            return grouping is null or "None" || mine.GroupLabel == theirs.GroupLabel;
        }
    }
}

/// <summary>How a song list row draws its fill: its corners (so a run of selected rows joins up), where the fill starts (after the album
/// covers' column), and whether the selection is being dragged.</summary>
public static class RowShape
{
    public static readonly CornerRadius Round = new(6);
    public static readonly DependencyProperty CornersProperty = DependencyProperty.RegisterAttached("Corners", typeof(CornerRadius), typeof(RowShape), new FrameworkPropertyMetadata(Round));
    public static readonly DependencyProperty InsetProperty = DependencyProperty.RegisterAttached("Inset", typeof(Thickness), typeof(RowShape), new FrameworkPropertyMetadata(new Thickness(0)));
    public static readonly DependencyProperty DraggingProperty = DependencyProperty.RegisterAttached("Dragging", typeof(bool), typeof(RowShape), new FrameworkPropertyMetadata(false));
    public static CornerRadius GetCorners(DependencyObject element) => (CornerRadius)element.GetValue(CornersProperty);
    public static void SetCorners(DependencyObject element, CornerRadius value) => element.SetValue(CornersProperty, value);
    public static Thickness GetInset(DependencyObject element) => (Thickness)element.GetValue(InsetProperty);
    public static void SetInset(DependencyObject element, Thickness value) => element.SetValue(InsetProperty, value);
    public static bool GetDragging(DependencyObject element) => (bool)element.GetValue(DraggingProperty);
    public static void SetDragging(DependencyObject element, bool value) => element.SetValue(DraggingProperty, value);
}
