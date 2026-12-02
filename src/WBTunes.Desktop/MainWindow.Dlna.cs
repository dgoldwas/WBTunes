using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WBTunes.Audio.Dlna;
using WBTunes.Core;

namespace WBTunes.Desktop;

/// <summary>The DLNA media server: off unless chosen in Preferences → Sharing, and running only while WBTunes is open (docs/adr/0001).</summary>
public partial class MainWindow
{
    DlnaServer? dlnaServer;
    /// <summary>The name and grouping the running server was started with, so Preferences restarts it only when one changes.</summary>
    string? dlnaRunningName;
    static readonly object DlnaLogGate = new();
    static string DlnaLogPath => Path.Combine(App.DataDirectory, "dlna.log");

    internal DlnaStatus? DlnaStatus => dlnaServer?.Status;

    /// <summary>The name players list WBTunes under: the one chosen in Preferences, or "WBTunes: " and the library name.</summary>
    internal static string DlnaDefaultName(Settings settings) => $"WBTunes: {(string.IsNullOrWhiteSpace(settings.LibraryName) ? Settings.DefaultLibraryName : settings.LibraryName.Trim())}";
    string DlnaName => string.IsNullOrWhiteSpace(settings.DlnaName) ? DlnaDefaultName(settings) : settings.DlnaName.Trim();
    DlnaCatalogOptions DlnaCatalogOptions => new(settings.UseAlbumArtists, settings.GroupCompilations);

    /// <summary>Starts, stops or restarts the server to match the settings. A port or socket problem is shown in Preferences, never thrown.</summary>
    void ApplyDlnaSettings()
    {
        if (!settings.DlnaEnabled || closing) { StopDlnaServer(); return; }
        if (dlnaServer != null && dlnaRunningName == DlnaName) { dlnaServer.SetCatalogOptions(DlnaCatalogOptions); return; }
        StopDlnaServer();
        if (!Guid.TryParse(settings.DlnaDeviceId, out var deviceId)) { deviceId = Guid.NewGuid(); settings.DlnaDeviceId = deviceId.ToString("D"); SaveSettings(); }
        try
        {
            dlnaServer = new DlnaServer(store, new DlnaServerOptions
            {
                FriendlyName = DlnaName, DeviceId = deviceId, Catalog = DlnaCatalogOptions,
                Version = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(MainWindow).Assembly)?.InformationalVersion ?? "",
                ArtworkFolder = Path.Combine(App.DataDirectory, "DLNA Artwork"), ResizeArtwork = ResizeDlnaArtwork, Icons = DlnaIcons(), Log = WriteDlnaLog
            });
            dlnaRunningName = DlnaName;
            dlnaServer.Start();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
        {
            WriteDlnaLog("Couldn't start: " + ex.Message);
            StopDlnaServer();
            ShowNotice($"The DLNA media server couldn't start: {ex.Message}", warning: true);
        }
    }

    void StopDlnaServer()
    {
        dlnaServer?.Dispose(); dlnaServer = null; dlnaRunningName = null;
    }

    /// <summary>A request log for checking what a player asks for; it starts again once it reaches 10 MB, keeping one older copy.</summary>
    static void WriteDlnaLog(string line)
    {
        try
        {
            lock (DlnaLogGate)
            {
                var file = new FileInfo(DlnaLogPath);
                if (file.Exists && file.Length > 10 * 1024 * 1024) File.Move(DlnaLogPath, Path.Combine(App.DataDirectory, "dlna.old.log"), overwrite: true);
                File.AppendAllText(DlnaLogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Fits a cover within size × size pixels, keeping its shape, as a JPEG. Runs on the server's threads, so everything made is frozen.</summary>
    static byte[]? ResizeDlnaArtwork(byte[] data, int size)
    {
        try
        {
            using var input = new MemoryStream(data);
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            BitmapSource frame = decoder.Frames[0];
            var scale = Math.Min(1.0, (double)size / Math.Max(frame.PixelWidth, frame.PixelHeight));
            if (scale < 1) frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
            // JPEG has no transparency; a cover with some is put on black, as players show it.
            if (frame.Format != PixelFormats.Bgr24 && frame.Format != PixelFormats.Bgr32) frame = new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0);
            frame.Freeze();
            var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or IOException or System.Runtime.InteropServices.COMException) { return null; }
    }

    /// <summary>The app icon at the sizes DLNA clients look for, as PNG and JPEG.</summary>
    static IReadOnlyList<DlnaIcon> DlnaIcons()
    {
        var icons = new List<DlnaIcon>();
        try
        {
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/WBTunes;component/Assets/WBTunes.png"));
            if (resource == null) return icons;
            using var stream = resource.Stream;
            var source = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            foreach (var size in new[] { 48, 120 })
            {
                BitmapSource scaled = new TransformedBitmap(source, new ScaleTransform((double)size / source.PixelWidth, (double)size / source.PixelHeight));
                foreach (var (mime, encoder) in new (string, BitmapEncoder)[] { ("image/png", new PngBitmapEncoder()), ("image/jpeg", new JpegBitmapEncoder { QualityLevel = 90 }) })
                {
                    var frame = mime == "image/jpeg" ? new FormatConvertedBitmap(scaled, PixelFormats.Bgr24, null, 0) : scaled;
                    encoder.Frames.Add(BitmapFrame.Create(frame));
                    using var output = new MemoryStream();
                    encoder.Save(output);
                    icons.Add(new DlnaIcon(size, mime, output.ToArray()));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or InvalidOperationException) { }
        return icons;
    }
}
