using WBTunes.Core;

/// <summary>Find Duplicate Entries: two entries for one file become one, with nothing about the song lost.</summary>
static class DuplicateEntryChecks
{
    public static void Run(string temporary, Action<bool, string> check)
    {
        var folder = Directory.CreateDirectory(Path.Combine(temporary, "duplicates")).FullName;
        var audio = Path.Combine(folder, "04 Twice.mp3"); File.WriteAllText(audio, "audio");
        static string Song(int id, string persistent, string title, string file, string extra) => $"<key>{id}</key><dict><key>Track ID</key><integer>{id}</integer><key>Name</key><string>{title}</string><key>Artist</key><string>Band</string><key>Album</key><string>Album</string><key>Kind</key><string>MPEG audio file</string><key>Persistent ID</key><string>{persistent}</string><key>Track Type</key><string>File</string>{extra}<key>Location</key><string>{new Uri(file).AbsoluteUri.Replace("file:///", "file://localhost/")}</string></dict>";
        static string Item(int id) => $"<dict><key>Track ID</key><integer>{id}</integer></dict>";
        string Export(string name, string secondFile)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict><key>Library Persistent ID</key><string>LIB</string><key>Tracks</key><dict>"
            + Song(1, "AAAA", "Twice", audio, "<key>Play Count</key><integer>5</integer><key>Play Date UTC</key><date>2007-08-14T22:12:41Z</date><key>Date Added</key><date>2007-08-03T20:42:19Z</date>")
            + Song(2, "BBBB", "Twice", secondFile, "<key>Play Count</key><integer>2</integer><key>Skip Count</key><integer>3</integer><key>Rating</key><integer>80</integer><key>Play Date UTC</key><date>2011-02-02T05:19:32Z</date><key>Date Added</key><date>2006-01-01T00:00:00Z</date>")
            + Song(3, "CCCC", "Other", Path.Combine(folder, "other.mp3"), "")
            + "</dict><key>Playlists</key><array><dict><key>Name</key><string>Mix</string><key>Playlist ID</key><integer>9</integer><key>Playlist Persistent ID</key><string>PPPP</string><key>Playlist Items</key><array>" + Item(2) + Item(3) + Item(1) + "</array></dict></array></dict></plist>");
            return path;
        }
        var database = Path.Combine(temporary, "duplicates.db"); var store = new LibraryStore(database);
        // Imports now match entries by file, so the second starts out elsewhere and is pointed at the same file, as older libraries have it.
        store.ImportXml(Export("before.xml", Path.Combine(folder, "elsewhere.mp3")));
        foreach (var track in store.QueryTracks(new TrackQuery()).Where(track => track.Title == "Twice")) { track.Location = audio.ToUpperInvariant() == track.Location.ToUpperInvariant() ? audio.Replace("04 Twice", "04 TWICE") : audio; store.SaveTrack(track); }
        var xml = Export("library.xml", audio);
        var duplicate = store.GetDuplicateEntries().Single();
        check(duplicate.Others.Count == 1 && duplicate.Keep.PlayCount == 5 && duplicate.Differences.SequenceEqual(["rating"]), "Two entries for one file are found, the most played is kept, and different details are named");
        var playlist = store.GetPlaylists().Single(p => p.Name == "Mix").Id;
        var replaced = store.MergeDuplicateEntries([duplicate]);
        var merged = store.GetTrack(duplicate.Keep.Id)!;
        check(replaced.Count == 1 && replaced[duplicate.Others[0].Id] == merged.Id && store.GetTrack(duplicate.Others[0].Id) == null && store.GetDuplicateEntries().Count == 0 && File.Exists(audio), "Merging leaves one entry and the audio file");
        check(merged.PlayCount == 7 && merged.SkipCount == 3 && merged.Rating == 80 && merged.LastPlayed?.Year == 2011 && merged.DateAdded?.Year == 2006, "The merged entry has the combined plays and skips, the rating, the first date added and the last play");
        string Titles() => string.Join(",", store.QueryTracks(new TrackQuery { PlaylistId = playlist, SortBy = "PlaylistOrder" }).Select(track => track.Title));
        check(Titles() == "Twice,Other,Twice", "Playlists keep their songs and order after a merge");
        store.ImportXml(xml);
        merged = store.GetTrack(merged.Id)!;
        check(store.CountTracks() == 2 && store.GetDuplicateEntries().Count == 0 && merged.PlayCount == 7 && merged.Rating == 80 && store.GetPlaylists().Count(p => p.Name.StartsWith("Mix")) == 1 && Titles() == "Twice,Other,Twice", "Importing the iTunes library again doesn't bring the extra entry back or count its plays twice");
        check(store.MergeDuplicateEntries([duplicate]).Count == 0 && store.GetTrack(merged.Id)!.PlayCount == 7, "Merging an outdated list changes nothing");
    }
}
