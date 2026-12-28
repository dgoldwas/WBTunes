using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WBTunes.Audio;

namespace WBTunes.Desktop;

/// <summary>Shows where every file will go before Clean Up Album Folders moves anything.</summary>
internal sealed class AlbumCleanupWindow : Window
{
    /// <param name="Heading">What the row is listed under: the destination folder, how many files go there and, when files come from several folders, which.</param>
    /// <param name="Folder">The destination folder, from the managed folder down.</param>
    internal sealed record Row(string Heading, string Folder, string Now, string After)
    {
        /// <summary>What a screen reader announces for the row.</summary>
        public override string ToString() => $"{Now}, moves to {Folder} as {After}";
    }

    readonly AlbumFolderCleanup cleanup;
    readonly CheckBox includeOthers = new() { Margin = new Thickness(0, 10, 0, 0) };
    readonly ListView list = new() { SelectionMode = SelectionMode.Single };
    readonly TextBlock summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    readonly Button apply = new() { Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0), IsDefault = true };

    public AlbumFolderPlan Plan { get; private set; }

    public AlbumCleanupWindow(Window owner, AlbumFolderCleanup cleanup, AlbumFolderPlan chosenOnly, AlbumFolderPlan everything)
    {
        SetResourceReference(StyleProperty, typeof(Window));
        this.cleanup = cleanup; Plan = everything;
        Owner = owner; Title = "Clean Up Album Folders"; Width = 1120; Height = 640; MinWidth = 720; MinHeight = 400; WindowStartupLocation = WindowStartupLocation.CenterOwner; WindowPlacement.Remember(this, "AlbumCleanup");
        var panel = new DockPanel { Margin = new Thickness(16) }; Content = panel;

        var skipped = (cleanup.Missing.Count > 0 ? $" {Files(cleanup.Missing.Count)} missing from disk will be skipped." : "")
            + (cleanup.Outside > 0 ? $" {Files(cleanup.Outside)} outside this folder will stay where they are." : "");
        var intro = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
            Text = $"Each album gets its own folder in {cleanup.Root}, and files are named after their disc, track number, and title. Playlists, ratings, and play counts stay as they are.{skipped}",
        };
        DockPanel.SetDock(intro, Dock.Top); panel.Children.Add(intro);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(new Button { Content = "Cancel", Padding = new Thickness(12, 4, 12, 4), IsCancel = true });
        buttons.Children.Add(apply); apply.Click += (_, _) => DialogResult = true;
        DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons);
        DockPanel.SetDock(summary, Dock.Bottom); panel.Children.Add(summary);

        // Left out when the folders hold nothing else that needs to move.
        var otherMoves = everything.Moves.Select(move => move.TrackId).Except(chosenOnly.Moves.Select(move => move.TrackId)).ToArray();
        if (otherMoves.Length > 0)
        {
            var albums = otherMoves.Select(AlbumOf).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            includeOthers.Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = albums.Length == 1
                ? $"Also move “{albums[0]}”, which shares a folder with this selection" : $"Also move the {albums.Length:N0} other albums that share a folder with this selection" };
            includeOthers.IsChecked = true;
            includeOthers.Click += (_, _) => Show(includeOthers.IsChecked == true ? everything : chosenOnly);
            DockPanel.SetDock(includeOthers, Dock.Bottom); panel.Children.Add(includeOthers);
        }

        VirtualizingPanel.SetIsVirtualizing(list, true); VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling); VirtualizingPanel.SetIsVirtualizingWhenGrouping(list, true);
        var columns = new GridView();
        foreach (var (header, path, width) in new[] { ("Current file name", nameof(Row.Now), 500.0), ("New file name", nameof(Row.After), 530.0) })
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding(path)); text.SetBinding(ToolTipProperty, new Binding(path));
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            columns.Columns.Add(new GridViewColumn { Header = header, Width = width, CellTemplate = new DataTemplate { VisualTree = text } });
        }
        list.View = columns; panel.Children.Add(list);
        // The folder gets a line of its own, whole, because the ends of these names are what tells the albums apart.
        var heading = new FrameworkElementFactory(typeof(TextBlock));
        heading.SetBinding(TextBlock.TextProperty, new Binding("Name"));
        heading.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold); heading.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        heading.SetValue(MarginProperty, new Thickness(8, 12, 8, 4));
        list.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = heading } });
        Show(everything);
    }

    static string Files(int count) => count == 1 ? "1 file" : $"{count:N0} files";
    string AlbumOf(long id) => cleanup.Tracks[id].Album is { Length: > 0 } album ? album : "(No album)";

    void Show(AlbumFolderPlan plan)
    {
        Plan = plan;
        var oneSource = plan.Moves.Select(move => Path.GetDirectoryName(move.Source)).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2;
        string Folder(string file) => Path.GetRelativePath(cleanup.Root, Path.GetDirectoryName(file)!);
        var rows = plan.Moves.GroupBy(move => Folder(move.Destination), StringComparer.OrdinalIgnoreCase).OrderBy(folder => folder.Key, StringComparer.OrdinalIgnoreCase).SelectMany(folder =>
        {
            var from = folder.Select(move => Folder(move.Source)).Distinct(StringComparer.OrdinalIgnoreCase).Where(source => !string.Equals(source, folder.Key, StringComparison.OrdinalIgnoreCase)).ToArray();
            var heading = $"{folder.Key}  ·  {folder.Count():N0}" + (oneSource || from.Length == 0 ? "" : $"\nfrom {string.Join("; ", from)}");
            return folder.OrderBy(move => move.Destination, StringComparer.OrdinalIgnoreCase).Select(move => new Row(heading, folder.Key, Path.GetFileName(move.Source), Path.GetFileName(move.Destination)));
        }).ToArray();
        var view = new ListCollectionView(rows); view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Row.Heading)));
        list.ItemsSource = view;
        var moving = plan.Moves.Where(move => !string.Equals(Path.GetDirectoryName(move.Source), Path.GetDirectoryName(move.Destination), StringComparison.OrdinalIgnoreCase)).ToArray();
        var folders = moving.Select(move => Path.GetDirectoryName(move.Destination)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var parts = new List<string>();
        if (moving.Length > 0) parts.Add($"{Files(moving.Length)} will move into {(folders == 1 ? "1 folder" : $"{folders:N0} folders")}.");
        if (plan.Moves.Count > moving.Length) parts.Add($"{Files(plan.Moves.Count - moving.Length)} will be renamed in the same folder.");
        if (plan.Moves.Count == 0) parts.Add("The selected albums are already in the right place.");
        else if (plan.InPlace > 0) parts.Add($"{Files(plan.InPlace)} already in the right place.");
        summary.Text = string.Join(" ", parts);
        apply.Content = plan.Moves.Count == 0 ? "Clean up" : $"Clean up {Files(plan.Moves.Count)}";
        apply.IsEnabled = plan.Moves.Count > 0;
    }
}
