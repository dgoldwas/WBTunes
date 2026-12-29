using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace WBTunes.Desktop;

/// <summary>A row of options with one chosen. Tab stops once, on the chosen option; the arrow keys, Home and End choose another.</summary>
internal sealed class SegmentPicker : Border
{
    readonly StackPanel row = new() { Orientation = Orientation.Horizontal };
    readonly string group = Guid.NewGuid().ToString("N");
    bool filling;
    /// <summary>Raised when the user chooses another option, not when <see cref="Fill"/> or <see cref="Selected"/> does.</summary>
    public event Action? Changed;

    public SegmentPicker()
    {
        SetResourceReference(StyleProperty, "SegmentedBar");
        HorizontalAlignment = HorizontalAlignment.Left;
        Child = row;
        PreviewKeyDown += Move;
    }

    IEnumerable<RadioButton> Buttons => row.Children.OfType<RadioButton>();

    /// <summary>The chosen option's value. An unknown value leaves the choice as it is.</summary>
    public string? Selected
    {
        get => Buttons.FirstOrDefault(b => b.IsChecked == true)?.Tag as string;
        set
        {
            if (Buttons.FirstOrDefault(b => Equals(b.Tag, value)) is not { } button) return;
            filling = true; button.IsChecked = true; filling = false;
        }
    }

    /// <summary>Replaces the options. None is chosen until <see cref="Selected"/> is set.</summary>
    public void Fill(string name, params (string Value, string Label, string Tip)[] options)
    {
        row.Children.Clear();
        foreach (var (value, label, tip) in options)
        {
            var button = new RadioButton { Content = label, Tag = value, ToolTip = tip, GroupName = group, IsTabStop = false };
            AutomationProperties.SetName(button, $"{name}: {label}");
            button.SetResourceReference(StyleProperty, "SegmentButton");
            button.Checked += (_, _) => { button.IsTabStop = true; if (!filling) Changed?.Invoke(); };
            button.Unchecked += (_, _) => button.IsTabStop = false;
            row.Children.Add(button);
        }
    }

    void Move(object sender, KeyEventArgs e)
    {
        var buttons = Buttons.ToArray(); var at = Array.FindIndex(buttons, b => b.IsChecked == true);
        var to = e.Key switch { Key.Left or Key.Up => at - 1, Key.Right or Key.Down => at + 1, Key.Home => 0, Key.End => buttons.Length - 1, _ => int.MinValue };
        if (to == int.MinValue || buttons.Length == 0) return;
        e.Handled = true;
        var next = buttons[Math.Clamp(to, 0, buttons.Length - 1)];
        next.IsChecked = true; next.Focus();
    }
}
