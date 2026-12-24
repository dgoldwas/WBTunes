using System.IO;
using System.Windows;

namespace WBTunes.Desktop;

/// <summary>What a drag of songs carries: WBTunes' own payload for its playlists, and the songs' audio files for Explorer and other programs.
/// The files are looked up only once another program asks for them, so a drag inside WBTunes never waits for a disk.</summary>
internal sealed class TrackFileDrag : IDataObject
{
    readonly DataObject payload;
    readonly Func<IEnumerable<string>> locations;
    string[]? files;
    TrackFileDrag(DataObject payload, Func<IEnumerable<string>> locations) { this.payload = payload; this.locations = locations; }
    /// <summary>Adds the songs' files to <paramref name="payload"/>. Drag the result with <see cref="DragDropEffects.Copy"/> only:
    /// Explorer moves files dropped on the same drive when it may, which would take them out from under the library.</summary>
    public static DataObject Create(DataObject payload, Func<IEnumerable<string>> locations) => new(new TrackFileDrag(payload, locations));
    /// <summary>Whether a drag brings files from another program. Songs dragged within WBTunes carry files too, but are not to be imported.</summary>
    public static bool HasOutsideFiles(IDataObject data) => data.GetDataPresent(DataFormats.FileDrop) && !data.GetDataPresent("WBTunesTracks") && !data.GetDataPresent("WBTunesBrowserSelection");

    static bool IsFiles(string format) => format == DataFormats.FileDrop;
    string[] Files()
    {
        // Explorer asks again and again as the pointer moves.
        if (files != null) return files;
        // Another program is waiting on this call, so a library that can't be read offers no files rather than failing the drag.
        try { files = locations().Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToArray(); }
        catch (Exception) { files = Array.Empty<string>(); }
        return files;
    }
    public object? GetData(string format, bool autoConvert) => IsFiles(format) ? Files() : payload.GetData(format, autoConvert);
    public object? GetData(string format) => GetData(format, true);
    public object? GetData(Type format) => payload.GetData(format);
    public bool GetDataPresent(string format, bool autoConvert) => IsFiles(format) || payload.GetDataPresent(format, autoConvert);
    public bool GetDataPresent(string format) => GetDataPresent(format, true);
    public bool GetDataPresent(Type format) => payload.GetDataPresent(format);
    public string[] GetFormats(bool autoConvert) => payload.GetFormats(autoConvert).Append(DataFormats.FileDrop).ToArray();
    public string[] GetFormats() => GetFormats(true);
    public void SetData(object data) => payload.SetData(data);
    public void SetData(string format, object data) => payload.SetData(format, data);
    public void SetData(Type format, object data) => payload.SetData(format, data);
    public void SetData(string format, object data, bool autoConvert) => payload.SetData(format, data, autoConvert);
}
