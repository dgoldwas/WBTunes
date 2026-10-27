using System.Windows;
using System.Windows.Media;

namespace WBTunes.Desktop;
internal static class ThemePalette
{
    private static readonly string[] PaletteColors = { "222222", "292929", "333333", "444444", "4D4D4D", "505050", "555555", "565656", "5B5B5B", "5C5C5C", "606060", "666666", "777777", "8C8C8C", "909090", "999999", "B3B3B3", "BEBEBE", "D2D2D2", "D4D4D4", "D8D8D8", "DADADA", "DCDCDC", "DEDEDE", "DFDFDF", "E1E1E1", "E2E2E2", "E3E3E3", "E8E8E8", "EAEAEA", "ECECEC", "EEEEEE", "F0F0F0", "F1F1F1", "F3F3F3", "F5F5F5", "F7F7F7", "FFFFFF" };
    public static void Apply(bool dark)
    {
        var resources = Application.Current.Resources;
        foreach (var text in PaletteColors)
        {
            var original = (Color)ColorConverter.ConvertFromString("#" + text);
            var lum = (original.R + original.G + original.B) / 3;
            var target = dark ? (byte)Math.Clamp((int)(lum < 160 ? 235 - lum * 0.45 : 28 + (255 - lum) * 0.60), 28, 235) : original.R;
            resources["Tone" + text] = new SolidColorBrush(dark ? Color.FromRgb(target, target, target) : original);
        }
        var windowBrush = new SolidColorBrush(dark ? Color.FromRgb(32, 32, 32) : Colors.White);
        var textBrush = new SolidColorBrush(dark ? Color.FromRgb(225, 225, 225) : Colors.Black);
        resources[SystemColors.WindowBrushKey] = windowBrush;
        resources[SystemColors.ControlBrushKey] = new SolidColorBrush(dark ? Color.FromRgb(48, 48, 48) : Color.FromRgb(240, 240, 240));
        resources[SystemColors.WindowTextBrushKey] = textBrush;
        resources[SystemColors.ControlTextBrushKey] = textBrush;
        resources[SystemColors.HighlightBrushKey] = new SolidColorBrush(dark ? Color.FromRgb(80, 80, 80) : Color.FromRgb(214, 214, 214));
        resources[SystemColors.HighlightTextBrushKey] = new SolidColorBrush(dark ? Colors.White : Color.FromRgb(34, 34, 34));
        resources[SystemColors.InactiveSelectionHighlightBrushKey] = new SolidColorBrush(dark ? Color.FromRgb(65, 65, 65) : Color.FromRgb(228, 228, 228));
        resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = new SolidColorBrush(dark ? Colors.White : Color.FromRgb(34, 34, 34));
    }
}

