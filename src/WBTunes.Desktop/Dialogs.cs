using System.Windows;
using System.Windows.Controls;
using WBTunes.Core;
namespace WBTunes.Desktop;
internal static class Dialogs
{
    public static IReadOnlyList<string>? MultiSelect(Window owner, string title, string label, IEnumerable<(string Value, string Label)> options, IEnumerable<string> selected)
    {
        var w = new Window { Owner = owner, Title = title, Width = 430, Height = 540, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var root = new DockPanel { Margin = new Thickness(20) };
        var apply = new Button { Content = "Apply", IsDefault = true, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(apply, Dock.Bottom); root.Children.Add(apply);
        var panel = new StackPanel(); panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var chosen = new HashSet<string>(selected, StringComparer.Ordinal);
        var checks = options.Select(option => (option.Value, Check: new CheckBox { Content = option.Label, IsChecked = chosen.Contains(option.Value), Margin = new Thickness(4, 7, 4, 7) })).ToArray();
        foreach (var item in checks) panel.Children.Add(item.Check);
        root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        apply.Click += (_, _) => { if (!checks.Any(item => item.Check.IsChecked == true)) { MessageBox.Show(w, "Choose at least one filter field."); return; } w.DialogResult = true; };
        w.Content = root;
        return w.ShowDialog() == true ? checks.Where(item => item.Check.IsChecked == true).Select(item => item.Value).ToArray() : null;
    }
    public static string? Text(Window owner, string title, string label, string initial = "")
    {
        var values = Form(owner, title, new[] { (label, initial) });
        return values?[0];
    }
    public static string[]? Form(Window owner, string title, IEnumerable<(string Label, string Value)> fields, string? note = null, IReadOnlySet<string>? checkboxFields = null)
    {
        var w = new Window { Owner = owner, Title = title, Width = 510, SizeToContent = SizeToContent.Height, MaxHeight = 850, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        var root = new StackPanel { Margin = new Thickness(22) };
        var values = new List<Func<string>>();
        if (note != null)
            root.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        foreach (var f in fields)
        {
            if (checkboxFields?.Contains(f.Label) == true)
            {
                var check = new CheckBox { Content = f.Label, IsThreeState = true, IsChecked = f.Value == "(Multiple values)" ? null : bool.TryParse(f.Value, out var checkedValue) ? checkedValue : null, Margin = new Thickness(0, 2, 0, 6) };
                values.Add(() => check.IsChecked.HasValue ? check.IsChecked.Value.ToString() : f.Value);
                root.Children.Add(check);
            }
            else
            {
                root.Children.Add(new TextBlock { Text = f.Label, Margin = new Thickness(0, 8, 0, 5) });
                var e = new TextBox { Text = f.Value, AcceptsReturn = f.Label == "Comments", MinHeight = f.Label == "Comments" ? 65 : 0 };
                values.Add(() => e.Text);
                root.Children.Add(e);
            }
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var ok = new Button { Content = "Save", IsDefault = true };
        ok.Click += (_, _) => w.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        w.Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return w.ShowDialog() == true ? values.Select(value => value()).ToArray() : null;
    }
    public static string? Choose(Window owner, string title, string label, IEnumerable<string> items, string? selected = null)
    {
        var choices = items.ToArray();
        var w = new Window { Owner = owner, Title = title, Width = 470, Height = 225, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        var p = new StackPanel { Margin = new Thickness(22) };
        p.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 15) });
        var initialIndex = selected is null ? 0 : Array.IndexOf(choices, selected);
        var combo = new ComboBox { ItemsSource = choices, SelectedIndex = Math.Max(0, initialIndex) };
        p.Children.Add(combo);
        var b = new Button { Content = "Continue", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        b.Click += (_, _) => { if (combo.SelectedItem != null) w.DialogResult = true; };
        p.Children.Add(b);
        w.Content = p;
        return w.ShowDialog() == true ? combo.SelectedItem as string : null;
    }
    public static void Columns(Window owner, DataGrid grid)
    {
        var window = new Window { Owner = owner, Title = "Visible columns", Width = 350, Height = 650, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var root = new DockPanel { Margin = new Thickness(20) };
        var save = new Button { Content = "Apply", IsDefault = true, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(save, Dock.Bottom);
        root.Children.Add(save);
        var panel = new StackPanel();
        var checks = grid.Columns.OrderBy(c => c.DisplayIndex).Select(c => (Column: c, Check: new CheckBox { Content = c.Header, IsChecked = c.Visibility == Visibility.Visible, Margin = new Thickness(6) })).ToArray();
        foreach (var item in checks)
            panel.Children.Add(item.Check);
        root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        save.Click += (_, _) => { if (!checks.Any(c => c.Check.IsChecked == true)) { MessageBox.Show(window, "Keep at least one column visible."); return; } foreach (var item in checks) item.Column.Visibility = item.Check.IsChecked == true ? Visibility.Visible : Visibility.Collapsed; window.DialogResult = true; };
        window.Content = root;
        window.ShowDialog();
    }
}
