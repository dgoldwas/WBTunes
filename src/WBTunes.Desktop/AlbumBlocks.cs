using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WBTunes.Audio;
using WBTunes.Core;

namespace WBTunes.Desktop;

/// <summary>One album in the song list while it is sorted by album: the heading, the cover beside its songs, and whether it is playing.</summary>
public sealed class AlbumBlock : INotifyPropertyChanged
{
    readonly AlbumArtLoader loader;
    bool coverRequested, isPlaying;
    BitmapSource? cover;
    string meta;

    internal AlbumBlock(string key, string album, string owner, bool compilation, string artist, int year, long tracks, long durationMs, string artworkPath, AlbumArtLoader loader, int rowsShown)
    {
        Key = key; Album = album; Owner = owner; Compilation = compilation; Artist = artist; ArtworkPath = artworkPath; this.loader = loader;
        meta = Describe(artist, year, tracks, durationMs);
        CoverSize = CoverSizeFor(rowsShown);
    }
    // Heading height, row height, and the cover's gaps above and below, matching the album block template.
    const double HeadingHeight = 42, RowHeight = 30, CoverTop = 12, CoverBottom = 8, BlockBottom = 6;
    /// <summary>Many albums in a library are singles, so a cover shrinks to the height of a short album instead of padding it out.</summary>
    internal static double CoverSizeFor(int rows) => Math.Clamp(HeadingHeight + rows * RowHeight + BlockBottom - CoverTop - CoverBottom, 44, AlbumArtLoader.CoverSize);
    public double CoverSize { get; }
    public double BlockMinHeight => CoverTop + CoverSize + CoverBottom;
    public Thickness CoverMargin => new(128 - CoverSize, CoverTop, 0, 0);
    public Rect CoverClip => new(0, 0, CoverSize, CoverSize);
    /// <summary>Shuffling one song does nothing, so short albums offer only Play.</summary>
    public bool CanShuffle => CoverSize >= 70;
    public event PropertyChangedEventHandler? PropertyChanged;
    internal string Key { get; }
    /// <summary>The album, owner and compilation flag that pick out this album's songs, as the Albums view and floating search name it.</summary>
    public string Album { get; }
    public string Owner { get; }
    public bool Compilation { get; }
    public string Artist { get; }
    internal string ArtworkPath { get; }
    public string Title => string.IsNullOrWhiteSpace(Album) ? "Unknown album" : Album;
    public string Meta => meta;
    /// <summary>Read from the album's first song the first time the heading shows, so only albums scrolled into view load a cover.</summary>
    public BitmapSource? Cover
    {
        get
        {
            if (!coverRequested) { coverRequested = true; loader.Request(Key, ArtworkPath, AlbumArtLoader.CoverSize, SetCover); }
            return cover;
        }
    }
    public bool IsPlaying { get => isPlaying; set { if (isPlaying == value) return; isPlaying = value; Changed(nameof(IsPlaying)); } }
    internal void SetCover(BitmapSource? value) { cover = value; Changed(nameof(Cover)); }
    /// <summary>The page shows only part of a long list, so the heading's totals are replaced by the album's totals across the whole view.</summary>
    internal void SetTotals(int year, long tracks, long durationMs) { var text = Describe(Artist, year, tracks, durationMs); if (text == meta) return; meta = text; Changed(nameof(Meta)); }
    void Changed(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

    internal static string Describe(string artist, int year, long tracks, long durationMs)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(artist)) parts.Add(artist);
        if (year > 0) parts.Add(year.ToString(CultureInfo.InvariantCulture));
        parts.Add(tracks == 1 ? "1 song" : $"{tracks:N0} songs");
        if (durationMs > 0) parts.Add(Length(durationMs));
        return string.Join(" · ", parts);
    }
    internal static string Length(long durationMs)
    {
        var minutes = (long)Math.Round(TimeSpan.FromMilliseconds(durationMs).TotalMinutes, MidpointRounding.AwayFromZero);
        if (minutes < 1) return "under a minute";
        if (minutes < 60) return $"{minutes} min";
        return minutes % 60 == 0 ? $"{minutes / 60} hr" : $"{minutes / 60} hr {minutes % 60} min";
    }
    /// <summary>The album a song belongs to, keyed the way the store groups albums: name and owner, ignoring case.</summary>
    internal static (string Key, string Owner, bool Compilation) Identify(Track track, bool groupCompilations)
    {
        var compilation = groupCompilations && track.Compilation;
        var owner = compilation ? "Compilations" : string.IsNullOrWhiteSpace(track.AlbumArtist) ? track.Artist : track.AlbumArtist.Trim();
        return (KeyOf(track.Album, owner, compilation), owner, compilation);
    }
    internal static string KeyOf(string album, string owner, bool compilation) => $"{album.ToUpperInvariant()}\u0001{owner.ToUpperInvariant()}\u0001{(compilation ? 1 : 0)}";
    /// <summary>Who the heading names: a compilation's album artist, or "Various artists" when it has none.</summary>
    internal static string ArtistFor(Track track, bool compilation) => compilation ? (string.IsNullOrWhiteSpace(track.AlbumArtist) ? "Various artists" : track.AlbumArtist.Trim()) : string.IsNullOrWhiteSpace(track.AlbumArtist) ? track.Artist : track.AlbumArtist.Trim();
}

/// <summary>Album blocks get the cover layout and any other grouping gets collapsible headings. WPF asks for each group's container,
/// including recycled ones, so the choice follows the group itself.</summary>
public sealed class TrackGroupStyleSelector : System.Windows.Controls.StyleSelector
{
    public Style? AlbumStyle { get; set; }
    public Style? HeadingStyle { get; set; }
    public override Style? SelectStyle(object item, DependencyObject container) => item is System.Windows.Data.CollectionViewGroup { Name: AlbumBlock } ? AlbumStyle : HeadingStyle;
}

/// <summary>Reads album covers a few at a time and keeps recent ones, so scrolling back and refreshing the list don't read the files again.</summary>
internal sealed class AlbumArtLoader
{
    const int Capacity = 400;
    // Estimate four bytes per displayed pixel. At high DPI the pixel budget wins.
    const long MaxPixels = 8 * 1024 * 1024;
    long cachedPixels;
    static long Pixels(BitmapSource? cover) => cover == null ? 0 : (long)cover.PixelWidth * cover.PixelHeight;
    readonly Dispatcher dispatcher;
    readonly Func<double> displayScale;
    readonly CancellationToken lifetime;
    readonly SemaphoreSlim gate = new(4);
    readonly Dictionary<string, (BitmapSource? Cover, int Pixels)> cache = new(StringComparer.Ordinal);
    readonly LinkedList<string> recent = new();
    int generation;

    public AlbumArtLoader(Dispatcher dispatcher, Func<double> displayScale, CancellationToken lifetime)
    {
        this.dispatcher = dispatcher; this.displayScale = displayScale; this.lifetime = lifetime;
    }
    /// <summary>The size covers are shown at in the song list, in device-independent pixels.</summary>
    public const double CoverSize = 112;
    /// <summary>Forgets every cover, for when artwork has been edited.</summary>
    public void Clear() { cache.Clear(); recent.Clear(); cachedPixels = 0; generation++; }

    /// <summary>Hands <paramref name="apply"/> the album's cover, decoded for <paramref name="size"/> device-independent pixels, or null when it has none.</summary>
    public void Request(string key, string path, double size, Action<BitmapSource?> apply)
    {
        var pixels = VisualAlbumsWindow.ArtworkPixelWidth(size, displayScale());
        if (cache.TryGetValue(key, out var cached) && (cached.Pixels >= pixels || cached.Cover == null)) { Touch(key); apply(cached.Cover); return; }
        _ = LoadAsync(key, path, pixels, apply, generation);
    }
    async Task LoadAsync(string key, string path, int pixels, Action<BitmapSource?> apply, int requestGeneration)
    {
        BitmapSource? cover = null;
        try
        {
            await gate.WaitAsync(lifetime);
            try { cover = await Task.Run(() => Decode(path, pixels), lifetime); }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) { /* A missing or unreadable file keeps the placeholder. */ }
        await dispatcher.InvokeAsync(() =>
        {
            if (lifetime.IsCancellationRequested) return;
            if (requestGeneration == generation)
            {
                if (cache.TryGetValue(key, out var previous)) cachedPixels -= Pixels(previous.Cover);
                cache[key] = (cover, pixels); Touch(key);
                cachedPixels += Pixels(cover);
                while ((cache.Count > Capacity || cachedPixels > MaxPixels) && recent.Last is { } oldest)
                {
                    cachedPixels -= Pixels(cache[oldest.Value].Cover);
                    cache.Remove(oldest.Value);
                    recent.RemoveLast();
                }
            }
            apply(cover);
        });
    }
    void Touch(string key) { recent.Remove(key); recent.AddFirst(key); }
    static BitmapSource? Decode(string path, int pixels)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        var bytes = AudioTagWriter.ReadArtwork(path);
        return bytes == null ? null : DecodeImage(bytes, pixels);
    }
    /// <summary>Decodes a cover, <paramref name="pixels"/> wide or at its own size when zero, frozen so any thread can decode it for the window to show.</summary>
    internal static BitmapImage DecodeImage(byte[] bytes, int pixels)
    {
        try { return DecodeOnce(bytes, pixels); }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            // WIC can reject a valid picture when its EXIF directory is truncated.
            // Retry in memory only, leaving the embedded artwork and its color profile intact.
            var stripped = ImageHeader.WithoutJpegMetadata(bytes);
            if (stripped == null || stripped.Length == bytes.Length) throw;
            return DecodeOnce(stripped, pixels);
        }
    }

    static BitmapImage DecodeOnce(byte[] bytes, int pixels)
    {
        // BitmapImage keeps its StreamSource even with OnLoad. A disposed MemoryStream
        // retains its byte array, while disposing BufferedStream detaches the inner stream.
        using var stream = new BufferedStream(new MemoryStream(bytes, writable: false));
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = pixels; image.StreamSource = stream; image.EndInit(); image.Freeze();
        return image;
    }
}
