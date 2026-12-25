using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WBTunes.Desktop;

/// <summary>What the Now Playing stage takes from a cover: a soft backdrop and one colour that stays readable on it.</summary>
public sealed record ArtworkAmbienceResult(BitmapSource? Backdrop, Color Accent);

public static class ArtworkAmbience
{
    public static readonly Color NeutralAccent = Color.FromRgb(0xE6, 0xE6, 0xE6);
    static readonly Color NeutralLightAccent = Color.FromRgb(0x3A, 0x3A, 0x40);
    const int SampleWidth = 64, BlurPasses = 3, BlurRadius = 5, HueBins = 36;
    const double BackdropMaxLuma = .3, LightBackdropMinLuma = .8;
    public static Color Neutral(bool light) => light ? NeutralLightAccent : NeutralAccent;
    /// <summary>Whether dark text reads best on this colour.</summary>
    public static bool IsLight(Color c) => (.2126 * c.R + .7152 * c.G + .0722 * c.B) / 255 > .55;

    public static ArtworkAmbienceResult Analyze(byte[]? artwork) => Analyze(artwork, light: false);

    /// <summary>Safe to call off the UI thread. Unreadable or missing artwork gives no backdrop and a neutral accent. The cover gives
    /// only the hue: the light stage gets a pale backdrop and a deep accent, the dark one a dim backdrop and a bright accent.</summary>
    public static ArtworkAmbienceResult Analyze(byte[]? artwork, bool light)
    {
        if (artwork == null || artwork.Length == 0) return new(null, Neutral(light));
        try
        {
            var bitmap = new BitmapImage();
            using (var stream = new MemoryStream(artwork)) { bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.DecodePixelWidth = SampleWidth; bitmap.StreamSource = stream; bitmap.EndInit(); }
            bitmap.Freeze();
            var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            int width = converted.PixelWidth, height = converted.PixelHeight, stride = width * 4;
            var pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);
            var accent = ChooseAccent(pixels, light);
            var backdrop = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, BuildBackdrop(pixels, width, height, light), stride);
            backdrop.Freeze();
            return new(backdrop, accent);
        }
        catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException or InvalidOperationException) { return new(null, Neutral(light)); }
    }

    /// <summary>The most prominent vivid hue, at a lightness that reads on the stage. Greyscale covers stay neutral.</summary>
    static Color ChooseAccent(byte[] bgra, bool light)
    {
        var (hue, saturation, _) = CoverColor(bgra);
        return hue == null ? Neutral(light) : FromHsl(hue.Value, Math.Clamp(saturation, .5, light ? .65 : .7), light ? .32 : .76);
    }

    internal static (double? Hue, double Saturation, double Brightness) CoverColor(byte[] bgra)
    {
        double brightness = 0;
        var weights = new double[HueBins]; var hueX = new double[HueBins]; var hueY = new double[HueBins]; var saturations = new double[HueBins];
        var total = 0d;
        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            var (hue, saturation, value) = ToHsv(bgra[i + 2], bgra[i + 1], bgra[i]);
            brightness += value;
            // Near-black and near-grey pixels have no colour worth naming, however many of them there are.
            if (value < .25 || saturation < .2) continue;
            var weight = saturation * saturation * value * value;
            var bin = Math.Min(HueBins - 1, (int)(hue / 360 * HueBins));
            weights[bin] += weight; saturations[bin] += saturation * weight; total += weight;
            hueX[bin] += Math.Cos(hue * Math.PI / 180) * weight; hueY[bin] += Math.Sin(hue * Math.PI / 180) * weight;
        }
        brightness /= bgra.Length / 4d;
        if (total / (bgra.Length / 4d) < .003) return (null, 0, brightness);
        var best = 0;
        for (var bin = 1; bin < HueBins; bin++) if (weights[bin] > weights[best]) best = bin;
        var chosenHue = Math.Atan2(hueY[best], hueX[best]) * 180 / Math.PI;
        return ((chosenHue + 360) % 360, saturations[best] / weights[best], brightness);
    }

    static byte[] BuildBackdrop(byte[] source, int width, int height, bool light)
    {
        var channels = new double[3][];
        for (var channel = 0; channel < 3; channel++)
        {
            var plane = new double[width * height];
            for (var i = 0; i < plane.Length; i++) plane[i] = source[i * 4 + channel];
            for (var pass = 0; pass < BlurPasses; pass++) plane = BoxBlur(BoxBlur(plane, width, height, 1, width), height, width, width, 1);
            channels[channel] = plane;
        }
        var output = new byte[source.Length];
        for (var i = 0; i < width * height; i++)
        {
            double b = channels[0][i], g = channels[1][i], r = channels[2][i];
            var luma = (.2126 * r + .7152 * g + .0722 * b) / 255;
            // Push colour further from grey, then cap brightness so a pale cover still gives a dark stage.
            r = luma * 255 + (r - luma * 255) * 1.35; g = luma * 255 + (g - luma * 255) * 1.35; b = luma * 255 + (b - luma * 255) * 1.35;
            if (light)
            {
                // A pale wash of the cover's colours: mixed toward white until it is at least as light as the stage needs.
                const double mix = LightBackdropMinLuma - .02;
                r += (255 - r) * mix; g += (255 - g) * mix; b += (255 - b) * mix;
                output[i * 4] = (byte)Math.Clamp(b, 0, 255); output[i * 4 + 1] = (byte)Math.Clamp(g, 0, 255); output[i * 4 + 2] = (byte)Math.Clamp(r, 0, 255); output[i * 4 + 3] = 255;
                continue;
            }
            var scale = luma > BackdropMaxLuma ? BackdropMaxLuma / luma : 1;
            output[i * 4] = (byte)Math.Clamp(b * scale, 0, 255); output[i * 4 + 1] = (byte)Math.Clamp(g * scale, 0, 255); output[i * 4 + 2] = (byte)Math.Clamp(r * scale, 0, 255); output[i * 4 + 3] = 255;
        }
        return output;
    }

    /// <summary>One blur pass along lines of <paramref name="length"/> values, repeated across <paramref name="lines"/> lines.</summary>
    static double[] BoxBlur(double[] plane, int length, int lines, int step, int lineStep)
    {
        var result = new double[plane.Length];
        for (var line = 0; line < lines; line++)
            for (var position = 0; position < length; position++)
            {
                var sum = 0d;
                for (var offset = -BlurRadius; offset <= BlurRadius; offset++) sum += plane[line * lineStep + Math.Clamp(position + offset, 0, length - 1) * step];
                result[line * lineStep + position * step] = sum / (BlurRadius * 2 + 1);
            }
        return result;
    }

    static (double Hue, double Saturation, double Value) ToHsv(byte red, byte green, byte blue)
    {
        double r = red / 255d, g = green / 255d, b = blue / 255d, max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min;
        if (delta <= 0 || max <= 0) return (0, 0, max);
        var hue = max == r ? (g - b) / delta % 6 : max == g ? (b - r) / delta + 2 : (r - g) / delta + 4;
        return ((hue * 60 + 360) % 360, delta / max, max);
    }

    static Color FromHsl(double hue, double saturation, double lightness)
    {
        var chroma = (1 - Math.Abs(2 * lightness - 1)) * saturation; var section = hue / 60; var x = chroma * (1 - Math.Abs(section % 2 - 1)); var m = lightness - chroma / 2;
        var (r, g, b) = section switch { < 1 => (chroma, x, 0d), < 2 => (x, chroma, 0d), < 3 => (0d, chroma, x), < 4 => (0d, x, chroma), < 5 => (x, 0d, chroma), _ => (chroma, 0d, x) };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}
