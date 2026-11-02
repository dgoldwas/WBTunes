using System.Windows;
using System.Windows.Media;

namespace WBTunes.Desktop;
internal static class ThemePalette
{
    private static readonly string[] PaletteColors = { "222222", "292929", "333333", "444444", "4D4D4D", "505050", "555555", "565656", "5B5B5B", "5C5C5C", "606060", "666666", "777777", "8C8C8C", "909090", "999999", "B3B3B3", "BEBEBE", "D2D2D2", "D4D4D4", "D8D8D8", "DADADA", "DCDCDC", "DEDEDE", "DFDFDF", "E1E1E1", "E2E2E2", "E3E3E3", "E8E8E8", "EAEAEA", "ECECEC", "EEEEEE", "F0F0F0", "F1F1F1", "F3F3F3", "F5F5F5", "F7F7F7", "FFFFFF" };
    public static void Apply(bool dark)
    {
        var spotify = dark;
        var resources = Application.Current.Resources;
        foreach (var text in PaletteColors)
        {
            var original = (Color)ColorConverter.ConvertFromString("#" + text);
            var lum = (original.R + original.G + original.B) / 3;
            var target = spotify
                ? lum <= 100 ? (byte)242 : lum <= 153 ? (byte)179 : lum <= 190 ? (byte)119 : lum >= 245 ? (byte)24 : (byte)40
                : dark ? (byte)Math.Clamp((int)(lum < 160 ? 235 - lum * 0.45 : 28 + (255 - lum) * 0.60), 28, 235) : original.R;
            var shade = spotify && lum >= 191 ? (byte)(text == "FFFFFF" ? 24 : lum >= 245 ? 24 : 40) : target;
            resources["Tone" + text] = new SolidColorBrush(spotify || dark ? Color.FromRgb(shade, shade, shade) : original);
        }
        resources["Accent"] = new SolidColorBrush(spotify ? Color.FromRgb(190, 190, 190) : Color.FromRgb(51, 51, 51));
        resources["AccentText"] = new SolidColorBrush(spotify ? Color.FromRgb(18, 18, 18) : Colors.White);
        // Sidebar rows need hover and selection shades that stay distinct from the sidebar background in both themes.
        resources["SidebarHover"] = new SolidColorBrush(spotify ? Color.FromRgb(52, 52, 52) : Color.FromRgb(228, 228, 228));
        resources["SidebarSelected"] = new SolidColorBrush(spotify ? Color.FromRgb(66, 66, 66) : Color.FromRgb(217, 217, 217));
        var windowBrush = new SolidColorBrush(spotify ? Color.FromRgb(18, 18, 18) : dark ? Color.FromRgb(32, 32, 32) : Colors.White);
        var textBrush = new SolidColorBrush(spotify || dark ? Color.FromRgb(242, 242, 242) : Colors.Black);
        resources[SystemColors.WindowBrushKey] = windowBrush;
        resources[SystemColors.ControlBrushKey] = new SolidColorBrush(spotify ? Color.FromRgb(24, 24, 24) : dark ? Color.FromRgb(48, 48, 48) : Color.FromRgb(240, 240, 240));
        resources[SystemColors.MenuBrushKey] = new SolidColorBrush(spotify ? Color.FromRgb(40, 40, 40) : Color.FromRgb(250, 250, 250));
        resources[SystemColors.MenuTextBrushKey] = textBrush;
        resources[SystemColors.WindowTextBrushKey] = textBrush;
        resources[SystemColors.ControlTextBrushKey] = textBrush;
        resources[SystemColors.HighlightBrushKey] = new SolidColorBrush(spotify ? Color.FromRgb(190, 190, 190) : dark ? Color.FromRgb(80, 80, 80) : Color.FromRgb(214, 214, 214));
        resources[SystemColors.HighlightTextBrushKey] = new SolidColorBrush(spotify ? Color.FromRgb(18, 18, 18) : dark ? Colors.White : Color.FromRgb(34, 34, 34));
        resources[SystemColors.InactiveSelectionHighlightBrushKey] = new SolidColorBrush(spotify ? Color.FromRgb(40, 40, 40) : dark ? Color.FromRgb(65, 65, 65) : Color.FromRgb(228, 228, 228));
        resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = new SolidColorBrush(spotify || dark ? Colors.White : Color.FromRgb(34, 34, 34));
    }
}

