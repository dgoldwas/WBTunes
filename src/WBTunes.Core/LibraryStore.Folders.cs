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

    /// <summary>The folders at any depth below <paramref name="root"/> that directly hold songs from more than one album.</summary>
    /// <param name="alsoInclude">Given a folder and an album in it, whether to return the folder even if it holds nothing else.</param>
    public IReadOnlyList<string> GetFoldersSharedByAlbums(string root, Func<string, string, bool>? alsoInclude = null, CancellationToken token = default)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT location,album FROM tracks WHERE location>$from COLLATE NOCASE AND location<$to COLLATE NOCASE";
        cmd.Parameters.AddWithValue("$from", root + "\\");
        cmd.Parameters.AddWithValue("$to", root + "]");
        var albums = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (Path.GetDirectoryName(reader.GetString(0)) is not { } folder) continue;
            var album = reader.GetString(1).Trim();
            if (albums.TryAdd(folder, album) ? alsoInclude?.Invoke(folder, album) == true : !string.Equals(albums[folder], album, StringComparison.OrdinalIgnoreCase)) shared.Add(folder);
        }
        return shared.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
