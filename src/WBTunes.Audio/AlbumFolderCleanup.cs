using WBTunes.Core;

namespace WBTunes.Audio;

/// <param name="Moves">In the order they have to run: a file that gives up its name comes before the one that takes it.</param>
public sealed record AlbumFolderPlan(IReadOnlyList<OrganizeItem> Moves, int InPlace);

/// <summary>Gives albums that share a folder one each. iTunes cut long folder names short, which put albums whose names start alike in the same folder.
/// Works only inside the managed folder and reads the folders as a whole, because the files in the wrong place usually belong to the other albums there.</summary>
public sealed class AlbumFolderCleanup
{
    sealed record Entry(Track Track, string Source, string Directory, string Name)
    {
        public string Extension { get; } = Path.GetExtension(Source);
        public string Preferred => Path.Combine(Directory, Name + Extension);
        public string Numbered(int number) => Path.Combine(Directory, $"{Name} ({number}){Extension}");
    }

    readonly List<Entry> chosen = [], others = [];
    AlbumFolderCleanup(string root) => Root = root;

    public string Root { get; }
    /// <summary>Files the library lists in these folders that aren't on disk.</summary>
    public IReadOnlyList<string> Missing { get; private set; } = [];
    /// <summary>How many of the chosen songs are kept outside the managed folder. They are never touched.</summary>
    public int Outside { get; private set; }
    public IReadOnlyDictionary<long, Track> Tracks { get; private set; } = new Dictionary<long, Track>();

    public static AlbumFolderCleanup Read(LibraryStore store, string root, IReadOnlyCollection<long> chosenIds, CancellationToken token = default)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var cleanup = new AlbumFolderCleanup(root);
        bool Managed(Track track) => !string.IsNullOrWhiteSpace(track.Location) && ManagedImportMove.IsInside(root, Path.GetFullPath(track.Location));
        var selected = store.GetTracks(chosenIds.Distinct().ToArray());
        var inside = selected.Where(Managed).ToArray();
        cleanup.Outside = selected.Count - inside.Length;
        var folders = inside.Select(track => Path.GetDirectoryName(Path.GetFullPath(track.Location))!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var tracks = inside.Concat(store.GetTracksInFolders(folders).Where(Managed)).DistinctBy(track => track.Id).ToArray();
        cleanup.Tracks = tracks.ToDictionary(track => track.Id);

        var ids = inside.Select(track => track.Id).ToHashSet();
        var missing = new List<string>();
        var entries = new List<Entry>();
        foreach (var track in tracks)
        {
            token.ThrowIfCancellationRequested();
            var source = Path.GetFullPath(track.Location);
            if (!File.Exists(source)) { missing.Add(source); continue; }
            entries.Add(EntryFor(track, source, root));
        }
        cleanup.Missing = missing;
        // Choosing a few songs of an album means the whole album.
        var albums = entries.Where(entry => ids.Contains(entry.Track.Id)).Select(entry => entry.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries.OrderBy(entry => entry.Preferred, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Source, StringComparer.OrdinalIgnoreCase))
            (albums.Contains(entry.Directory) ? cleanup.chosen : cleanup.others).Add(entry);
        return cleanup;
    }

    static Entry EntryFor(Track track, string source, string root)
    {
        // iTunes files compilations under Compilations, and an album already there stays there.
        var compilations = source.StartsWith(Path.Combine(root, "Compilations") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? "Compilations" : "Various Artists";
        var (directory, name) = FileOrganizer.Place(new(track.Id, source, track.Title, track.Artist, track.Album, track.AlbumArtist, track.TrackNumber, track.DiscNumber, track.Compilation), root, compilations);
        // Leaves room for a " (2)" suffix.
        var room = FileOrganizer.MaxPathLength - directory.Length - 1 - Path.GetExtension(source).Length - 4;
        if (room >= 12 && name.Length > room) name = FileOrganizer.Shorten(name, room);
        return new(track, source, directory, name);
    }

    /// <param name="includeOthers">Also moves the other albums found in the same folders.</param>
    public AlbumFolderPlan Plan(bool includeOthers)
    {
        var ignoreCase = StringComparer.OrdinalIgnoreCase;
        // An original is only removed once no entry uses it, so its name comes free with the last of them.
        var users = chosen.Concat(others).GroupBy(entry => entry.Source, ignoreCase).ToDictionary(same => same.Key, same => same.Count(), ignoreCase);
        var reserved = new HashSet<string>(ignoreCase);
        var vacated = new HashSet<string>(ignoreCase);
        var moves = new List<OrganizeItem>();
        var inPlace = 0;
        bool Free(string path) => !reserved.Contains(path) && (vacated.Contains(path) || !File.Exists(path));
        void Move(Entry entry, string destination)
        {
            reserved.Add(destination);
            moves.Add(new(entry.Track.Id, entry.Source, destination, Root, false));
            if (--users[entry.Source] == 0) vacated.Add(entry.Source);
        }

        var waiting = new List<Entry>();
        foreach (var entry in includeOthers ? chosen.Concat(others) : chosen)
            if (ignoreCase.Equals(entry.Source, entry.Preferred)) { reserved.Add(entry.Source); inPlace++; }
            else waiting.Add(entry);
        while (waiting.Count > 0)
        {
            var before = waiting.Count;
            waiting.RemoveAll(entry =>
            {
                if (!Free(entry.Preferred)) return false;
                Move(entry, entry.Preferred);
                return true;
            });
            if (waiting.Count < before) continue;
            // Every name still wanted is in use for good, so one song takes a number and the rest try again.
            var next = waiting[0]; waiting.RemoveAt(0);
            for (var number = 2; ; number++)
            {
                var path = next.Numbered(number);
                if (ignoreCase.Equals(path, next.Source)) { reserved.Add(path); inPlace++; break; }
                if (Free(path)) { Move(next, path); break; }
            }
        }
        return new(moves, inPlace);
    }

    /// <summary>Moves one file. Returns a problem to report, or null; after a problem the library still points at a file that exists.</summary>
    /// <param name="change">Runs the change to the track's file, so a caller can let go of a song it is playing.</param>
    public static string? Apply(LibraryStore store, OrganizeItem item, string journalDirectory, Action<Track, Action> change, CancellationToken token = default)
    {
        var name = Path.GetFileName(item.Source);
        try
        {
            // Read again: ratings and details may have changed while the preview was open.
            var track = store.GetTrack(item.TrackId);
            if (track == null || !string.Equals(Path.GetFullPath(track.Location), item.Source, StringComparison.OrdinalIgnoreCase))
                return $"{name} changed after the preview and was left alone.";
            string? problem = null;
            change(track, () => problem = ManagedOrganize.ApplyAsync(store, [track], [item], item.Root, journalDirectory, token).GetAwaiter().GetResult().FirstOrDefault());
            return problem;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        {
            return $"{name} was left where it is: {ex.Message}";
        }
    }
}
