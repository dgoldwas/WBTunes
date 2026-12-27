using Microsoft.Data.Sqlite;

namespace WBTunes.Core;

public sealed partial class LibraryStore
{
    /// <summary>The tracks whose files are directly in these folders, not in folders below them.</summary>
    public IReadOnlyList<Track> GetTracksInFolders(IEnumerable<string> folders)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        // ']' is the character after '\', so this range is every path below the folder and can use the location index.
        cmd.CommandText = $"SELECT {TrackColumns} FROM tracks t WHERE t.location>$from COLLATE NOCASE AND t.location<$to COLLATE NOCASE";
        var from = cmd.Parameters.Add("$from", SqliteType.Text);
        var to = cmd.Parameters.Add("$to", SqliteType.Text);
        var tracks = new List<Track>();
        foreach (var folder in folders.Select(folder => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            from.Value = folder + "\\";
            to.Value = folder + "]";
            using var reader = cmd.ExecuteReader();
            var read = TrackReader(reader);
            while (reader.Read())
            {
                var track = read(reader);
                if (string.Equals(Path.GetDirectoryName(track.Location), folder, StringComparison.OrdinalIgnoreCase)) tracks.Add(track);
            }
        }
        return tracks;
    }
}
