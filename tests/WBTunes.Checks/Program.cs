using WBTunes.Core;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Text.Json;
using System.Xml;

var folder = Path.Combine(Path.GetTempPath(), "WBTunes-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var failures = new List<string>();
int checks = 0;
void Check(bool value, string name) { checks++; Console.WriteLine($"{(value ? "PASS" : "FAIL")} {name}"); if (!value) failures.Add(name); }
string Xml(string title = "The Song", int plays = 7) => $$"""
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple Computer//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict><key>Library Persistent ID</key><string>LIB-A</string><key>Tracks</key><dict>
<key>10</key><dict><key>Persistent ID</key><string>A</string><key>Name</key><string>{{title}}</string><key>Artist</key><string>Artist</string><key>Album Artist</key><string>Album Artist</string><key>Album</key><string>Album</string><key>Genre</key><string>Soundtrack</string><key>Composer</key><string>Composer</string><key>Grouping</key><string>Group</string><key>Sort Name</key><string>Song</string><key>Rating</key><integer>80</integer><key>Play Count</key><integer>{{plays}}</integer><key>Total Time</key><integer>123456</integer><key>Date Added</key><date>2020-01-01T00:00:00Z</date><key>Play Date UTC</key><date>2021-01-01T00:00:00Z</date><key>Location</key><string>file://localhost/M:/Music/A%20B/100%25%20%23%20%C3%A9.m4a</string><key>Unknown Apple Field</key><data>AQID</data></dict>
<key>11</key><dict><key>Persistent ID</key><string>B</string><key>Name</key><string>100% real</string><key>Artist</key><string>Other</string><key>Album</key><string>Other Album</string><key>Location</key><string>file://localhost/M:/Music/other.wav</string></dict>
<key>12</key><dict><key>Persistent ID</key><string>C</string><key>Name</key><string>Podcast</string><key>Podcast</key><true/></dict>
<key>13</key><dict><key>Persistent ID</key><string>D</string><key>Name</key><string>Video</string><key>Has Video</key><true/></dict>
</dict><key>Playlists</key><array>
<dict><key>Name</key><string>Folder</string><key>Playlist Persistent ID</key><string>F</string><key>Folder</key><true/></dict>
<dict><key>Name</key><string>Ordered</string><key>Playlist Persistent ID</key><string>P</string><key>Parent Persistent ID</key><string>F</string><key>Playlist Items</key><array><dict><key>Track ID</key><integer>11</integer></dict><dict><key>Track ID</key><integer>10</integer></dict><dict><key>Track ID</key><integer>11</integer></dict><dict><key>Track ID</key><integer>12</integer></dict></array></dict>
<dict><key>Name</key><string>Apple Smart</string><key>Playlist Persistent ID</key><string>S</string><key>Smart Info</key><data>AQID</data><key>Smart Criteria</key><data>BAUG</data><key>Playlist Items</key><array><dict><key>Track ID</key><integer>10</integer></dict></array></dict>
</array></dict></plist>
""".Replace("<key>Sort Name</key>", "<key>Sort Album Artist</key><string>Artist, Album</string><key>Sort Composer</key><string>Composer, The</string><key>Sort Name</key>");
try
{
    var path = Path.Combine(folder, "test.xml");
    File.WriteAllText(path, Xml());
    var db = Path.Combine(folder, "library.db");
    var store = new LibraryStore(db);
    var imported = store.ImportXml(path);
    Check(imported.Tracks == 2 && imported.Skipped == 2 && imported.Playlists == 3, "Audio-only XML migration excludes podcasts and video");
    var importLog = File.ReadAllText(imported.LogPath);
    Check(importLog.Contains("Skipped non-audio track 12") && importLog.Contains("track ID 12 was not imported") && importLog.Contains("Smart playlist rules not imported"), "Import log explains skipped tracks, playlist items and unavailable smart rules");
    var removalStore = new LibraryStore(Path.Combine(folder, "removal.db")); removalStore.ImportXml(path);
    var removedTrack = removalStore.QueryTracks(new() { SearchField = "Title", Search = "The Song" }).Single();
    var removedId = removedTrack.Id;
    removalStore.RemoveTracks(new[] { removedId });
    Check(removalStore.CountTracks() == 1 && removalStore.GetPlaylists().Single(x => x.PersistentId == "P").Count == 2, "Removing a track removes its playlist occurrences without deleting other tracks");
    var rerunRemoval = removalStore.ImportXml(path);
    Check(removalStore.CountTracks() == 1 && File.ReadAllText(rerunRemoval.LogPath).Contains("Skipped previously removed track 10"), "XML reimport does not resurrect a removed track and logs the omission");
    var keptFile = Path.Combine(folder, "keep-audio.mp3"); File.WriteAllText(keptFile, "audio placeholder");
    var keptId = removalStore.AddTrack(new Track { Title = "Keep file", Location = keptFile });
    removalStore.RemoveTracks(new[] { keptId });
    Check(File.Exists(keptFile), "Removing from the library alone keeps the audio file");
    var track = store.QueryTracks(new()
    {
        Search = "The Song"
    }).Single();
    Check(track.Location == @"M:\Music\A B\100% # é.m4a", "iTunes localhost URL decoding preserves Unicode and literal percent/hash");
    Check(track.Rating == 80 && track.PlayCount == 7 && track.DurationMs == 123456 && track.Grouping == "Group" && track.SortTitle == "Song" && track.LastPlayed?.Year == 2021, "Library metadata, rating, counters, sort and dates preserved");
    Check(track.SortAlbumArtist == "Artist, Album" && track.SortComposer == "Composer, The", "Explicit Apple album-artist and composer sort values imported");
    Check(store.CountTracks(new()
    {
        AlbumArtist = "album artist"
    }) == 1 && store.GetFacets("AlbumArtist", new()
    {
        Artist = "Artist"
    }).SequenceEqual(new[] { "Album Artist" }), "Album-artist filtering and facets use display metadata");
    Check(store.QueryTracks(new()
    {
        Search = "%", SearchField = "Title"
    }).Count == 1, "Literal percent is not a search wildcard");
    Check(store.CountTracks(new()
    {
        Artist = "artist",
        Album = "Album",
        Genre = "Soundtrack",
        Grouping = "Group",
        Composer = "Composer"
    }) == 1, "Combined browser filtering is case insensitive");
    Check(store.GetFacets("Album", new()
    {
        Artist = "Other"
    }).SequenceEqual(new[] { "Other Album" }), "Cascading browser facets respect filters");
    Check(store.HasMatchingTracks(new() { Artist = "Other", Offset = 500 })
        && !store.HasMatchingTracks(new() { Artist = "Unknown Artist" }),
        "Track existence respects filters and ignores pagination");
    using (var cancelled = new CancellationTokenSource())
    {
        cancelled.Cancel();
        try { store.HasMatchingTracks(new(), cancelled.Token); throw new Exception("The existence query ignored cancellation."); }
        catch (OperationCanceledException) { }
    }
    var visualArtistPage = store.QueryVisualArtists(new(), 0, 1);
    var visualArtistNextPage = store.QueryVisualArtists(new(), 1, 1);
    Check(visualArtistPage.SequenceEqual(new[] { "Album Artist" }) && visualArtistNextPage.SequenceEqual(new[] { "Other" }), "Visual artist paging uses album artist with track artist fallback");
    var fallbackArtistAlbum = store.QueryVisualAlbums(new() { AlbumArtists = new() { "Other" } }, 0, 10, false);
    Check(fallbackArtistAlbum.Count == 1 && fallbackArtistAlbum[0].Album == "Other Album" && fallbackArtistAlbum[0].Artist == "Other" && fallbackArtistAlbum[0].TrackCount == 1, "Visual album queries preserve effective artist identity and filtered track counts");
    var playlists = store.GetPlaylists();
    var p = playlists.Single(x => x.PersistentId == "P");
    var smartSnapshot = playlists.Single(x => x.PersistentId == "S");
    Check(store.HasMatchingTracks(new() { PlaylistId = p.Id, Artist = "Other" })
        && !store.HasMatchingTracks(new() { PlaylistId = smartSnapshot.Id, Artist = "Other" }),
        "Track existence honors playlist membership");
    var items = store.QueryTracks(new()
    {
        PlaylistId = p.Id,
        SortBy = "PlaylistOrder"
    });
    Check(items.Select(x => x.PersistentId).SequenceEqual(new[] { "B", "A", "B" }) && p.ParentPersistentId == "F", "Playlist hierarchy, original order and duplicate occurrences retained");
    Check(smartSnapshot.IsSmart && store.CountTracks(new()
    {
        PlaylistId = smartSnapshot.Id
    }) == 1, "Imported Apple smart playlist retains snapshot");
    using (var c = new SqliteConnection($"Data Source={db}"))
    {
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT raw_metadata FROM track_raw_metadata JOIN tracks ON id=track_id WHERE persistent_id='A'";
        Check(((string)cmd.ExecuteScalar()!).Contains("Unknown Apple Field"), "Unknown Apple metadata retained");
        cmd.CommandText = "SELECT raw_metadata FROM playlists WHERE persistent_id='S'";
        Check(((string)cmd.ExecuteScalar()!).Contains("BAUG"), "Apple smart criteria bytes retained unchanged");
    }
    // Album order: the song list shows each album as one block, so an album's songs must stay together, in disc and track order.
    var albumDb = Path.Combine(folder, "album-blocks.db");
    var albumStore = new LibraryStore(albumDb);
    long AddAlbumTrack(string title, string artist, string album, int number, string albumArtist = "", bool compilation = false, int year = 0) =>
        albumStore.AddTrack(new Track { Title = title, Artist = artist, AlbumArtist = albumArtist, Album = album, TrackNumber = number, Compilation = compilation, Year = year, DurationMs = 60000, Location = Path.Combine(folder, $"{album} {artist} {number}.mp3") });
    var queen2 = AddAlbumTrack("Queen two", "Queen", "Greatest Hits", 2, year: 1981); var abba1 = AddAlbumTrack("ABBA one", "ABBA", "Greatest Hits", 1, year: 1975);
    var queen1 = AddAlbumTrack("Queen one", "Queen", "Greatest Hits", 1, year: 1981); var abba2 = AddAlbumTrack("ABBA two", "ABBA", "Greatest Hits", 2, year: 1976);
    var hits3 = AddAlbumTrack("Hits three", "Moby", "Hits 2000", 3, compilation: true); var hits1 = AddAlbumTrack("Hits one", "Zeds", "Hits 2000", 1, compilation: true); var hits2 = AddAlbumTrack("Hits two", "Abel", "Hits 2000", 2, compilation: true);
    var jazz1 = AddAlbumTrack("Jazz one", "Queen", "Jazz", 1, "Queen"); var night2 = AddAlbumTrack("Night two", "Queen", "Bohemian Days", 2, "Queen"); var jazz2 = AddAlbumTrack("Jazz two", "Queen", "Jazz", 2, "Queen"); var night1 = AddAlbumTrack("Night one", "Queen", "Bohemian Days", 1, "Queen");
    TrackQuery SortedBy(string field) => new() { SortBy = field, Sorts = new() { new SortTerm(field) }, Limit = 100 };
    var byAlbum = albumStore.QueryTracks(SortedBy("Album")).Select(t => t.Id).ToArray();
    Check(byAlbum.SequenceEqual(new[] { night1, night2, abba1, abba2, queen1, queen2, hits1, hits2, hits3, jazz1, jazz2 }), "Sorting by album keeps two albums with the same name apart, and a compilation together in track order");
    Check(albumStore.QueryQueue(SortedBy("Album")).Select(e => e.TrackId).SequenceEqual(byAlbum), "Playing a list sorted by album plays each album through in order");
    var byAlbumArtist = albumStore.QueryTracks(SortedBy("AlbumArtist")).Where(t => t.AlbumArtist == "Queen").Select(t => t.Id).ToArray();
    Check(byAlbumArtist.SequenceEqual(new[] { night1, night2, jazz1, jazz2 }), "Sorting by album artist lists each album in turn instead of interleaving their tracks");
    var totals = albumStore.GetAlbumBlockStats(new TrackQuery(), true, new[] { "Greatest Hits", "hits 2000" });
    Check(totals.Count == 3 && totals.Any(a => a is { Album: "Greatest Hits", Owner: "ABBA", Tracks: 2, DurationMs: 120000, Year: 1976, Compilation: false })
        && totals.Any(a => a is { Owner: "Queen", Tracks: 2, Year: 1981 }) && totals.Any(a => a is { Album: "Hits 2000", Owner: "Compilations", Compilation: true, Tracks: 3 }), "Album headings count each album's songs, length and year, with a compilation as one album");
    var filteredTotals = albumStore.GetAlbumBlockStats(new TrackQuery { Artists = new() { "Queen" } }, true, new[] { "Greatest Hits" });
    Check(filteredTotals.Count == 1 && filteredTotals[0].Tracks == 2 && filteredTotals[0].Owner == "Queen", "Album heading totals follow the song list's filters");
    Check(albumStore.GetAlbumBlockStats(new TrackQuery(), false, new[] { "Hits 2000" }).Count == 3, "Without grouping compilations, a compilation's artists are separate albums, as in the Albums view");
    using (var c = new SqliteConnection($"Data Source={albumDb}"))
    {
        c.Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT group_concat(name) FROM sqlite_master WHERE type='index' AND name IN ('tracks_sort_album','tracks_sort_album_owner','tracks_sort_album_artist_album')";
        Check((string)cmd.ExecuteScalar()! is var names && names.Contains("tracks_sort_album_owner") && names.Contains("tracks_sort_album_artist_album") && !names.Split(',').Contains("tracks_sort_album"), "Album and album artist sorts have indexes in their new order, replacing the old album index");
    }
    // Discover: album summaries from the store, and the picks made from them.
    albumStore.RecordPlay(night1); albumStore.RecordPlay(night2);
    var summaries = albumStore.ReadAlbumSummaries(true);
    Check(summaries.Count == 5 && summaries.Single(a => a.Album == "Hits 2000") is { Compilation: true, Artist: "Various artists", Tracks: 3, PlayedTracks: 0 }
        && summaries.Single(a => a.Album == "Bohemian Days") is { PlayedTracks: 2, Tracks: 2, LastPlayed.Length: > 0 } && summaries.Count(a => a.Album == "Greatest Hits") == 2, "Discover summarizes each album: songs, songs heard, last play, and a compilation as one album");
    var today = new DateTime(2026, 11, 7, 12, 0, 0, DateTimeKind.Local);
    string Iso(DateTime local) => new DateTimeOffset(local).ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture);
    AlbumSummary Summary(string name, long tracks, long heard, DateTime? played, DateTime added) => new(name, "Owner", false, "Owner", tracks, heard, played is { } p ? Iso(p) : "", Iso(added), 0, 0);
    var library = new List<AlbumSummary>
    {
        Summary("Last night", 10, 10, today.AddHours(-14), today.AddYears(-1).AddDays(-20)), Summary("Last week", 10, 4, today.AddDays(-6), today.AddYears(-2).AddDays(-40)),
        Summary("Old favourite", 12, 8, today.AddYears(-5), today.AddYears(-9).AddDays(-5)), Summary("Barely tried", 12, 1, today.AddYears(-5), today.AddYears(-9).AddDays(3)),
        Summary("Anniversary", 9, 0, null, today.AddYears(-6)), Summary("Added today", 9, 0, null, today.AddHours(-1)),
    };
    for (var i = 0; i < 40; i++) library.Add(Summary($"Unheard {i:D2}", 8, 0, null, today.AddYears(-4).AddDays(-i - 10)));
    var picks = DiscoverPicks.Choose(library, today);
    Check(picks.LastPlayed?.Album == "Last night" && picks.RecentlyPlayed.Select(a => a.Album).SequenceEqual(new[] { "Last week", "Old favourite", "Barely tried" }), "Discover picks up the album played last and lists the others by most recent play");
    Check(picks.NotHeardInYears.Select(a => a.Album).SequenceEqual(new[] { "Old favourite" }) && picks.NotHeardInYearsAlbums == 1, "Haven't heard in years needs an album mostly heard and not played for three years");
    Check(picks.OnThisDay.Select(a => a.Album).SequenceEqual(new[] { "Anniversary" }), "On this day lists albums added on today's date in earlier years, not today");
    Check(picks.NeverPlayedAlbums == 42 && picks.NeverPlayed.Count == 12 && picks.NeverPlayed.All(a => a.PlayedTracks == 0) && picks.NeverPlayedSongs == library.Sum(a => a.Tracks - a.PlayedTracks), "Never played deals twelve albums with no plays and counts every unplayed song");
    Check(picks.RecentlyAdded.First().Album == "Added today" && picks.RecentlyAdded.Count == 12, "Recently added lists the newest albums first");
    var again = DiscoverPicks.Choose(library, today.AddHours(6)); var redealt = DiscoverPicks.Choose(library, today, neverPlayedDeal: 1); var tomorrow = DiscoverPicks.Choose(library, today.AddDays(1));
    Check(again.NeverPlayed.SequenceEqual(picks.NeverPlayed) && !redealt.NeverPlayed.SequenceEqual(picks.NeverPlayed) && !tomorrow.NeverPlayed.SequenceEqual(picks.NeverPlayed) && redealt.NotHeardInYears.SequenceEqual(picks.NotHeardInYears),
        "Discover's random picks stay put all day, change with a new deal or a new day, and dealing one shelf leaves the others alone");
    var duplicateStore = new LibraryStore(Path.Combine(folder, "duplicate.db"));
    duplicateStore.ImportXml(path);
    var changedXml = Xml().Replace("<key>Track ID</key><integer>11</integer></dict><dict><key>Track ID</key><integer>10</integer>", "<key>Track ID</key><integer>10</integer></dict><dict><key>Track ID</key><integer>11</integer>");
    File.WriteAllText(path, changedXml);
    var duplicateImport = duplicateStore.ImportXml(path);
    duplicateStore.ImportXml(path);
    var duplicatePlaylists = duplicateStore.GetPlaylists().Where(x => x.Name.StartsWith("Ordered")).ToList();
    Check(duplicatePlaylists.Count == 2 && duplicatePlaylists.Any(x => x.Name == "Ordered (Imported duplicate)") && File.ReadAllText(duplicateImport.LogPath).Contains("differing playlist as duplicate"), "Changed playlist imports as a labeled, repeatable duplicate");
    Check(duplicateStore.QueryTracks(new() { PlaylistId = duplicatePlaylists.Single(x => x.Name == "Ordered").Id, SortBy = "PlaylistOrder" }).Select(x => x.PersistentId).SequenceEqual(new[] { "B", "A", "B" }), "Changed reimport preserves original playlist order");
    File.WriteAllText(path, Xml());
    var otherLibraryPath = Path.Combine(folder, "other-library.xml");
    File.WriteAllText(otherLibraryPath, Xml().Replace("LIB-A", "LIB-B").Replace("<string>A</string>", "<string>OTHER-A</string>"));
    store.ImportXml(otherLibraryPath);
    Check(store.CountTracks() == 2, "Importing another library with the same file locations reuses existing tracks");
    store.ImportXml(otherLibraryPath);
    Check(store.CountTracks() == 2, "Reimporting a second library keeps stable track aliases");
    var newFolder = store.CreateFolder("Moved playlists");
    store.MovePlaylistToFolder(p.Id, newFolder);
    var movedFolder = store.GetPlaylists().Single(x => x.Id == newFolder);
    Check(store.GetPlaylists().Single(x => x.Id == p.Id).ParentPersistentId == movedFolder.PersistentId, "Imported playlist moves into a local folder");
    store.ImportXml(path);
    Check(store.GetPlaylists().Single(x => x.Id == p.Id).ParentPersistentId == movedFolder.PersistentId, "Playlist folder move survives XML reimport");
    var innerFolder = store.CreateFolder("Inner", movedFolder.PersistentId);
    try { store.MovePlaylistToFolder(newFolder, innerFolder); throw new Exception("Cyclic folder move was accepted"); }
    catch (InvalidOperationException) { Check(true, "Playlist folders cannot move into descendants"); }
    store.MovePlaylistToFolder(p.Id, null);
    Check(store.GetPlaylists().Single(x => x.Id == p.Id).ParentPersistentId == "", "Playlist can be moved back to the root");
    store.RecordPlay(track.Id);
    track.Title = "Local edit";
    track.SortAlbumArtist = "Local album artist";
    track.SortComposer = "Local composer";
    store.SaveTrack(track);
    File.WriteAllText(path, Xml("Changed remotely", 2));
    store.ImportXml(path);
    var reimport = store.QueryTracks(new()
    {
        Search = "Local edit"
    }).Single();
    Check(store.CountTracks() == 2 && reimport.Id == track.Id && reimport.PlayCount == 8 && reimport.LastPlayed > DateTime.UtcNow.AddMinutes(-1), "Reimport preserves stable identity, local edits and local play increments");
    Check(reimport.SortAlbumArtist == "Local album artist" && reimport.SortComposer == "Local composer", "Local album-artist and composer sorting survives reimport");
    store.AddToPlaylist(p.Id, new[] { track.Id });
    store.ImportXml(path);
    Check(store.CountTracks(new()
    {
        PlaylistId = p.Id
    }) == 4, "Local playlist changes survive reimport");
    var smart = store.CreateSmartPlaylist("Highly rated and played", new()
    {
        MinimumRating = 80,
        MaximumPlayCount = 10
    });
    Check(store.CountTracks(new()
    {
        PlaylistId = smart
    }) == 1 && store.QueryTracks(new()
    {
        PlaylistId = smart
    }).Single().Id == track.Id, "Native smart playlist evaluates persisted rules dynamically");
    Check(store.CountTracks(new()
    {
        PlaylistId = smart,
        Artist = "missing"
    }) == 0, "Smart playlist rules combine with current browser filters");
    var smartInfo = new byte[112]; smartInfo[0] = 1; smartInfo[1] = 1;
    var smartCriteria = new byte[263]; System.Text.Encoding.ASCII.GetBytes("SLst").CopyTo(smartCriteria, 0);
    smartCriteria[11] = 1; smartCriteria[139] = 0x19; smartCriteria[143] = 0x10;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(smartCriteria.AsSpan(196, 4), 60);
    Check(ITunesSmartRules.TryDecode(Convert.ToBase64String(smartInfo), Convert.ToBase64String(smartCriteria), out var decoded, out _) &&
          decoded?.RuleGroup?.Rules.Single() is { Field: "Rating", Operator: "greaterThan", Value: "60" },
          "iTunes SLst numeric rule is decoded without changing rating scale");
    var liveImportPath = Path.Combine(folder, "live-smart.xml");
    File.WriteAllText(liveImportPath, Xml().Replace("<data>AQID</data><key>Smart Criteria</key><data>BAUG</data>",
        "<data>" + Convert.ToBase64String(smartInfo) + "</data><key>Smart Criteria</key><data>" + Convert.ToBase64String(smartCriteria) + "</data>"));
    var upgradeStore = new LibraryStore(Path.Combine(folder, "upgrade-smart.db"));
    upgradeStore.ImportXml(path);
    var oldSmart = upgradeStore.GetPlaylists().Single(x => x.PersistentId == "S");
    upgradeStore.ImportXml(liveImportPath);
    Check(upgradeStore.GetPlaylists().Single(x => x.Id == oldSmart.Id).SmartRulesJson.Length > 0, "Reimport upgrades an old read-only smart snapshot in place");
    var liveStore = new LibraryStore(Path.Combine(folder, "live-smart.db")); liveStore.ImportXml(liveImportPath);
    var importedSmart = liveStore.GetPlaylists().Single(x => x.PersistentId == "S");
    Check(!string.IsNullOrWhiteSpace(importedSmart.SmartRulesJson) && liveStore.CountTracks(new() { PlaylistId = importedSmart.Id }) == 1,
          "Supported iTunes smart rules import as live filters");
    var liveTrack = liveStore.QueryTracks(new() { Search = "The Song", SearchField = "Title" }).Single();
    liveTrack.Rating = 20; liveStore.SaveTrack(liveTrack);
    Check(liveStore.CountTracks(new() { PlaylistId = importedSmart.Id }) == 0, "Imported smart playlist updates after metadata changes");
    var editedSmart = JsonSerializer.Deserialize<TrackQuery>(importedSmart.SmartRulesJson)!;
    liveStore.UpdateSmartPlaylist(importedSmart.Id, "Edited imported smart", editedSmart);
    liveStore.ImportXml(liveImportPath);
    Check(liveStore.GetPlaylists().Single(x => x.Id == importedSmart.Id).Name == "Edited imported smart", "Edits to imported smart rules survive reimport");
    var playlistCriteria = new byte[263]; System.Text.Encoding.ASCII.GetBytes("SLst").CopyTo(playlistCriteria, 0);
    playlistCriteria[11] = 1; playlistCriteria[139] = 0x28; playlistCriteria[143] = 1;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(playlistCriteria.AsSpan(192, 8), 0xAB);
    var referencePath = Path.Combine(folder, "smart-reference.xml");
    var referenceXml = Xml().Replace("<key>Playlist Persistent ID</key><string>P</string>", "<key>Playlist Persistent ID</key><string>00000000000000AB</string>")
        .Replace("<data>AQID</data><key>Smart Criteria</key><data>BAUG</data>", "<data>" + Convert.ToBase64String(smartInfo) + "</data><key>Smart Criteria</key><data>" + Convert.ToBase64String(playlistCriteria) + "</data>");
    File.WriteAllText(referencePath, referenceXml);
    var refStore = new LibraryStore(Path.Combine(folder, "smart-reference.db")); refStore.ImportXml(referencePath);
    var refSmart = refStore.GetPlaylists().Single(x => x.PersistentId == "S");
    Check(!string.IsNullOrWhiteSpace(refSmart.SmartRulesJson) && refStore.CountTracks(new() { PlaylistId = refSmart.Id }) == 2, "Imported smart rule references a regular playlist dynamically");
    var refPlaylist = refStore.GetPlaylists().Single(x => x.PersistentId == "00000000000000AB");
    refStore.RemoveFromPlaylist(refPlaylist.Id, new[] { refStore.QueryTracks(new() { Search = "The Song", SearchField = "Title" }).Single().Id });
    Check(refStore.CountTracks(new() { PlaylistId = refSmart.Id }) == 1, "Playlist membership changes update imported smart rules");
    var dateCriteria = new byte[263]; System.Text.Encoding.ASCII.GetBytes("SLst").CopyTo(dateCriteria, 0);
    dateCriteria[11] = 1; dateCriteria[139] = 0x10; dateCriteria[143] = 0x10;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(dateCriteria.AsSpan(196, 4), 2082844800U + 1577836800U);
    Check(ITunesSmartRules.TryDecode(Convert.ToBase64String(smartInfo), Convert.ToBase64String(dateCriteria), out var dateQuery, out _) &&
          dateQuery?.RuleGroup?.Rules.Single() is { Field: "DateAdded", Operator: "isAfter" } dateRule && dateRule.Value.StartsWith("2020-01-01"),
          "iTunes absolute date rules convert from the Apple epoch");
    dateCriteria[143] = 0; dateCriteria[142] = 2;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(dateCriteria.AsSpan(204, 4), unchecked((uint)-7));
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(dateCriteria.AsSpan(212, 4), 86400);
    Check(ITunesSmartRules.TryDecode(Convert.ToBase64String(smartInfo), Convert.ToBase64String(dateCriteria), out var relativeQuery, out _) &&
          relativeQuery?.RuleGroup?.Rules.Single() is { Operator: "withinLast", Value: "604800" }, "iTunes relative date rules retain their time window");
    var nestedReferencePath = Path.Combine(folder, "smart-reference-to-smart.xml");
    var nestedReferenceXml = referenceXml.Replace("<key>Parent Persistent ID</key><string>F</string><key>Playlist Items</key>",
        "<key>Parent Persistent ID</key><string>F</string><key>Smart Info</key><data>" + Convert.ToBase64String(smartInfo) + "</data><key>Smart Criteria</key><data>" + Convert.ToBase64String(smartCriteria) + "</data><key>Playlist Items</key>");
    File.WriteAllText(nestedReferencePath, nestedReferenceXml);
    var nestedReferenceStore = new LibraryStore(Path.Combine(folder, "nested-reference.db")); nestedReferenceStore.ImportXml(nestedReferencePath);
    var smartReference = nestedReferenceStore.GetPlaylists().Single(x => x.PersistentId == "S");
    Check(!string.IsNullOrWhiteSpace(smartReference.SmartRulesJson) && nestedReferenceStore.CountTracks(new() { PlaylistId = smartReference.Id }) == 1, "Imported smart playlist can depend on another live smart playlist");
    var nestedTrack = nestedReferenceStore.QueryTracks(new() { SearchField = "Title", Search = "The Song" }).Single();
    nestedTrack.Rating = 10; nestedReferenceStore.SaveTrack(nestedTrack);
    Check(nestedReferenceStore.CountTracks(new() { PlaylistId = smartReference.Id }) == 0, "Referenced smart playlist membership updates dynamically");
    var mediaCriteria = new byte[260]; System.Text.Encoding.ASCII.GetBytes("SLst").CopyTo(mediaCriteria, 0);
    mediaCriteria[11] = 1; mediaCriteria[139] = 0x3c; mediaCriteria[143] = 1;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mediaCriteria.AsSpan(196, 4), 1);
    var categoryPlaylists = "<dict><key>Name</key><string>Music category</string><key>Playlist Persistent ID</key><string>MUSIC</string><key>Music</key><true/><key>Playlist Items</key><array><dict><key>Track ID</key><integer>10</integer></dict></array></dict>" +
        "<dict><key>Name</key><string>Books category</string><key>Playlist Persistent ID</key><string>BOOKS</string><key>Audiobooks</key><true/><key>Playlist Items</key><array><dict><key>Track ID</key><integer>11</integer></dict></array></dict>";
    var mediaXml = Xml().Replace("<data>AQID</data><key>Smart Criteria</key><data>BAUG</data>", "<data>" + Convert.ToBase64String(smartInfo) + "</data><key>Smart Criteria</key><data>" + Convert.ToBase64String(mediaCriteria) + "</data>").Replace("</array></dict></plist>", categoryPlaylists + "</array></dict></plist>");
    var mediaPath = Path.Combine(folder, "media-categories.xml"); File.WriteAllText(mediaPath, mediaXml);
    var mediaStore = new LibraryStore(Path.Combine(folder, "media-categories.db")); mediaStore.ImportXml(mediaPath);
    var mediaSmart = mediaStore.GetPlaylists().Single(p => p.PersistentId == "S");
    Check(!string.IsNullOrWhiteSpace(mediaSmart.SmartRulesJson) && mediaStore.CountTracks(new() { PlaylistId = mediaSmart.Id }) == 1 && mediaStore.QueryTracks(new() { PlaylistId = mediaSmart.Id }).Single().PersistentId == "A", "Imported media-kind rule uses iTunes category membership");
    mediaStore.AddTrack(new Track { Title = "New local music", Location = Path.Combine(folder, "new-local.mp3") });
    Check(mediaStore.CountTracks(new() { PlaylistId = mediaSmart.Id }) == 2, "New local music joins imported Music smart filters");
    var notMusic = (byte[])mediaCriteria.Clone(); notMusic[140] = 2;
    var notMusicXml = mediaXml.Replace(Convert.ToBase64String(mediaCriteria), Convert.ToBase64String(notMusic));
    var notMusicPath = Path.Combine(folder, "not-music.xml"); File.WriteAllText(notMusicPath, notMusicXml);
    var notMusicStore = new LibraryStore(Path.Combine(folder, "not-music.db")); notMusicStore.ImportXml(notMusicPath);
    var notMusicSmart = notMusicStore.GetPlaylists().Single(p => p.PersistentId == "S");
    Check(notMusicStore.QueryTracks(new() { PlaylistId = notMusicSmart.Id }).Single().PersistentId == "B", "Negative media-kind rule retains known audiobook membership");
    var videoCriteria = (byte[])mediaCriteria.Clone();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(videoCriteria.AsSpan(196, 4), 0x20);
    Check(ITunesSmartRules.TryDecode(Convert.ToBase64String(smartInfo), Convert.ToBase64String(videoCriteria), out var videoQuery, out _, "LIB-A") &&
          videoQuery?.RuleGroup?.Rules.Single() is { Field: "MediaKind", Value: "ExcludedVideo" }, "iTunes video-kind filters are recognized as outside the audio-only catalog");
    static byte[] BuiltInCriteria(params (byte Field, byte Sign, uint Value)[] rules)
    {
        var criteria = new byte[136 + 124 * rules.Length]; System.Text.Encoding.ASCII.GetBytes("SLst").CopyTo(criteria, 0); criteria[11] = (byte)rules.Length;
        for (var n = 0; n < rules.Length; n++)
        {
            var offset = 139 + 124 * n; criteria[offset] = rules[n].Field; criteria[offset + 1] = rules[n].Sign; criteria[offset + 3] = 4;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(criteria.AsSpan(offset + 57, 4), rules[n].Value);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(criteria.AsSpan(offset + 81, 4), rules[n].Value);
        }
        return criteria;
    }
    var downloadedCriteria = BuiltInCriteria((0x3c, 0, 0x1021B1), (0x3c, 2, 0x208004), (0x85, 0, 1));
    Check(ITunesSmartRules.TryDecode(Convert.ToBase64String(smartInfo), Convert.ToBase64String(downloadedCriteria), out var downloadedQuery, out _, "LIB-A") &&
          downloadedQuery?.RuleGroup?.Rules is [{ Field: "MediaKind", Operator: "is", Value: "Music" }, { Field: "MediaKind", Operator: "isNot", Value: "ExcludedPodcast" }, { Field: "Location", Operator: "is", Value: "Computer" }],
          "iTunes built-in category and location rules decode into visible rules");
    Check(!ITunesSmartRules.TryDecode(Convert.ToBase64String(smartInfo), Convert.ToBase64String(BuiltInCriteria((0x3c, 0, 0x2000))), out _, out var unknownMask, "LIB-A") && unknownMask.Contains("0x2000") &&
          !ITunesSmartRules.TryDecode(Convert.ToBase64String(smartInfo), Convert.ToBase64String(BuiltInCriteria((0x3c, 2, 0x1021B1))), out _, out _, "LIB-A") &&
          !ITunesSmartRules.TryDecode(Convert.ToBase64String(smartInfo), Convert.ToBase64String(BuiltInCriteria((0x85, 0, 0x10))), out _, out var iCloud, "LIB-A") && iCloud.Contains("0x10"),
          "Unverified iTunes category masks and locations stay unsupported and are named");
    var downloadedXml = mediaXml.Replace(Convert.ToBase64String(mediaCriteria), Convert.ToBase64String(downloadedCriteria));
    var downloadedPath = Path.Combine(folder, "downloaded.xml"); File.WriteAllText(downloadedPath, downloadedXml);
    var downloadedStore = new LibraryStore(Path.Combine(folder, "downloaded.db")); downloadedStore.ImportXml(downloadedPath);
    var downloadedSmart = downloadedStore.GetPlaylists().Single(p => p.PersistentId == "S");
    Check(downloadedStore.QueryTracks(new() { PlaylistId = downloadedSmart.Id }).Single().PersistentId == "A", "Category and location rules select music stored on this computer");
    var remotePath = Path.Combine(folder, "downloaded-remote.xml");
    File.WriteAllText(remotePath, System.Text.RegularExpressions.Regex.Replace(downloadedXml, "<key>Persistent ID</key><string>A</string>(.*?)<key>Location</key><string>[^<]*</string>", "<key>Persistent ID</key><string>A</string><key>Track Type</key><string>Remote</string>$1"));
    var remoteStore = new LibraryStore(Path.Combine(folder, "downloaded-remote.db")); remoteStore.ImportXml(remotePath);
    var remoteSmart = remoteStore.GetPlaylists().Single(p => p.PersistentId == "S");
    Check(remoteStore.CountTracks(new() { PlaylistId = remoteSmart.Id }) == 0, "A remote iTunes purchase is not on this computer");
    remoteStore.AddTrack(new Track { Title = "New local", Location = Path.Combine(folder, "new-local-remote.mp3") });
    Check(remoteStore.CountTracks(new() { PlaylistId = remoteSmart.Id }) == 1, "New local audio counts as on this computer");
    var yearStore = new LibraryStore(Path.Combine(folder, "year-rule.db"));
    yearStore.AddTrack(new Track { Title = "This year", Year = 2025, Location = Path.Combine(folder, "year-2025.mp3") }); yearStore.AddTrack(new Track { Title = "Other year", Year = 2024, Location = Path.Combine(folder, "year-2024.mp3") });
    int YearMatches(string op) { var id = yearStore.CreateSmartPlaylist("Year " + op, new TrackQuery { RuleGroup = new SmartRuleGroup { Rules = { new SmartRule { Field = "Year", Operator = op, Value = "2025" } } } }); return (int)yearStore.CountTracks(new() { PlaylistId = id }); }
    Check(YearMatches("is") == 1 && YearMatches("isNot") == 1 && YearMatches("greaterThan") == 0 && YearMatches("lessThan") == 1 && YearMatches("atLeast") == 1 && YearMatches("atMost") == 2, "A year such as 2025 works with every numeric operator");
    var missingReferencePath = Path.Combine(folder, "smart-missing-reference.xml");
    File.WriteAllText(missingReferencePath, referenceXml.Replace("<string>00000000000000AB</string>", "<string>00000000000000AC</string>"));
    var missingReferenceStore = new LibraryStore(Path.Combine(folder, "missing-reference.db")); missingReferenceStore.ImportXml(missingReferencePath);
    var missingReference = missingReferenceStore.GetPlaylists().Single(p => p.PersistentId == "S");
    Check(string.IsNullOrEmpty(missingReference.SmartRulesJson) && missingReferenceStore.CountTracks(new() { PlaylistId = missingReference.Id }) == 1 && missingReference.RawMetadata.Contains("Smart Criteria"),
          "A reference to a missing playlist keeps the saved membership and original rules");
    smartCriteria[139] = 0xff;
    Check(!ITunesSmartRules.TryDecode(Convert.ToBase64String(smartInfo), Convert.ToBase64String(smartCriteria), out _, out var unsupportedReason) && unsupportedReason.Contains("0xFF"),
          "Unsupported iTunes rules fail closed with a specific reason");
    var limitInfo = (byte[])smartInfo.Clone(); limitInfo[2] = 1; limitInfo[3] = 4;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(limitInfo.AsSpan(4, 4), 2); System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(limitInfo.AsSpan(8, 4), 10);
    Check(ITunesSmartRules.TryDecode(Convert.ToBase64String(limitInfo), Convert.ToBase64String(dateCriteria), out var limitQuery, out _) &&
          limitQuery?.SelectionLimit is { Unit: "hours", Value: 10, Selection: "random" }, "iTunes random limits decode with their unit and amount");
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(limitInfo.AsSpan(4, 4), 5);
    Check(!ITunesSmartRules.TryDecode(Convert.ToBase64String(limitInfo), Convert.ToBase64String(dateCriteria), out _, out var limitReason) && limitReason.Contains("random"),
          "Limits selected by anything other than random stay snapshots");
    var builtInPath = Path.Combine(folder, "built-in.xml");
    File.WriteAllText(builtInPath, File.ReadAllText(liveImportPath).Replace("<string>S</string><key>Smart Info</key>", "<string>S</string><key>Distinguished Kind</key><integer>4</integer><key>Smart Info</key>"));
    var builtInStore = new LibraryStore(Path.Combine(folder, "built-in.db")); builtInStore.ImportXml(builtInPath);
    var builtIn = builtInStore.GetPlaylists().Single(x => x.PersistentId == "S");
    Check(builtIn.IsSmart && builtIn.SmartRulesJson == "" && builtInStore.CountTracks(new() { PlaylistId = builtIn.Id }) == 1, "Built-in iTunes playlists keep their saved membership");
    var limitStore = new LibraryStore(Path.Combine(folder, "limits.db"));
    for (var i = 0; i < 10; i++) limitStore.AddTrack(new Track { Title = $"Limit {i}", Location = Path.Combine(folder, $"limit-{i}.mp3"), DurationMs = 60_000 });
    var orderStore = new LibraryStore(Path.Combine(folder, "limit-order.db"));
    foreach (var (title, album, genre, rating, plays, addedYear) in new[] { ("Beta", "Second", "Jazz", 20, 5, 2001), ("Alpha", "Third", "Rock", 100, 1, 2003), ("Gamma", "First", "Blues", 60, 9, 2002) })
        orderStore.AddTrack(new Track { Title = title, Album = album, Genre = genre, Rating = rating, PlayCount = plays, DateAdded = new DateTime(addedYear, 1, 1, 0, 0, 0, DateTimeKind.Utc), Location = Path.Combine(folder, "order-" + title + ".mp3") });
    string PickedBy(string selection) => orderStore.QueryTracks(new() { PlaylistId = orderStore.CreateSmartPlaylist("By " + selection, new TrackQuery { SelectionLimit = new SmartLimit { Unit = "items", Value = 1, Selection = selection } }) }).Single().Title;
    Check(PickedBy("name") == "Alpha" && PickedBy("album") == "Gamma" && PickedBy("genre") == "Gamma" && PickedBy("highestRated") == "Alpha" && PickedBy("lowestRated") == "Beta" && PickedBy("mostOftenPlayed") == "Gamma" && PickedBy("leastOftenPlayed") == "Alpha" && PickedBy("mostRecentlyAdded") == "Alpha" && PickedBy("leastRecentlyAdded") == "Beta",
          "Limits pick tracks in the selected order");
    var byNameList = orderStore.CreateSmartPlaylist("All by name", new TrackQuery { SelectionLimit = new SmartLimit { Unit = "items", Value = 3, Selection = "name" } });
    var generated = orderStore.QueryTracks(new() { PlaylistId = byNameList, SortBy = "PlaylistOrder" });
    Check(generated.Select(t => t.Title).SequenceEqual(new[] { "Alpha", "Beta", "Gamma" }) && generated.Select(t => t.SmartPlaylistOrder).SequenceEqual(new long?[] { 0, 1, 2 }) && generated.All(t => t.PlaylistPosition == null), "Playlist Order shows the order a smart playlist generates");
    Check(orderStore.QueryQueue(new() { PlaylistId = byNameList, SortBy = "PlaylistOrder" }).Select(e => e.TrackId).SequenceEqual(generated.Select(t => t.Id)), "Playing a smart playlist follows its generated order");

    // Recently Added: iTunes-style date-range sections, and the range limit on the album query.
    var raToday = new DateTime(2026, 11, 8);
    string RaSection(DateTime localDay) => RecentlyAdded.Section(DateTime.SpecifyKind(localDay.AddHours(12), DateTimeKind.Local).ToUniversalTime().ToString("O"), raToday);
    Check(RaSection(raToday) == "This Week" && RaSection(raToday.AddDays(-6)) == "This Week" && RaSection(raToday.AddDays(-7)) == "This Month" && RaSection(raToday.AddDays(-29)) == "This Month"
          && RaSection(raToday.AddDays(-30)) == "Last 3 Months" && RaSection(raToday.AddMonths(-3)) == "Last 3 Months" && RaSection(raToday.AddMonths(-3).AddDays(-1)) == "Last 6 Months"
          && RaSection(raToday.AddMonths(-6).AddDays(-1)) == "Last Year" && RaSection(raToday.AddYears(-1)) == "Last Year" && RaSection(raToday.AddYears(-1).AddDays(-1)) == "2025"
          && RaSection(new DateTime(2019, 3, 1)) == "2019" && RecentlyAdded.Section("", raToday) == "Date unknown",
          "Recently Added groups albums into This Week, This Month, Last 3 and 6 Months, Last Year, then calendar years");
    Check(RecentlyAdded.AddedSince("All", raToday) == null && RecentlyAdded.AddedSince("bogus", raToday) == null && RecentlyAdded.Normalize("bogus") == "All"
          && RecentlyAdded.FirstDay("Month", raToday) == raToday.AddDays(-29) && RecentlyAdded.FirstDay("Year", raToday) == raToday.AddYears(-1), "Recently Added ranges start on the expected day, and an unknown range means no limit");
    var recentStore = new LibraryStore(Path.Combine(folder, "recent.db"));
    var recentNow = DateTime.UtcNow;
    foreach (var (title, album, daysAgo) in new[] { ("New 1", "Fresh", 2), ("Old 1", "Grown", 200), ("Old 2", "Grown", 1), ("Older", "Ancient", 900) })
        recentStore.AddTrack(new Track { Title = title, Album = album, Artist = "A", DateAdded = recentNow.AddDays(-daysAgo), Location = Path.Combine(folder, "recent-" + title + ".mp3") });
    var allRecent = recentStore.QueryVisualAlbums(new(), 0, 10, false, sortBy: "RecentlyAdded").Select(a => a.Album).ToArray();
    var lastMonth = recentStore.QueryVisualAlbums(new(), 0, 10, false, sortBy: "RecentlyAdded", addedSince: RecentlyAdded.AddedSince("Month", DateTime.Today)).Select(a => a.Album).ToArray();
    var lastYear = recentStore.QueryVisualAlbums(new(), 0, 10, false, sortBy: "RecentlyAdded", addedSince: RecentlyAdded.AddedSince("Year", DateTime.Today)).Select(a => a.Album).ToArray();
    Check(allRecent.SequenceEqual(new[] { "Fresh", "Grown", "Ancient" }) && lastMonth.SequenceEqual(new[] { "Fresh" }) && lastYear.SequenceEqual(new[] { "Fresh", "Grown" }),
          "Recently Added dates an album by its first song, newest first, and the range limit drops albums first added before it");
    Check(orderStore.QueryTracks(new() { PlaylistId = byNameList, SortBy = "PlaylistOrder", Desc = true, Search = "Gamma", SearchField = "Title" }).Single().SmartPlaylistOrder == 2, "Filtering a smart playlist keeps its generated numbers");
    var playedId = orderStore.QueryTracks(new() { Search = "Beta", SearchField = "Title" }).Single().Id; orderStore.RecordPlay(playedId);
    Check(PickedBy("mostRecentlyPlayed") == "Beta" && PickedBy("leastRecentlyPlayed") != "Beta", "Limits can pick by most or least recently played, with never-played tracks counting as least recent");
    Check(SmartLimit.Selections.All(x => { try { PickedBy(x.Value); return true; } catch (InvalidDataException) { return false; } }), "Every offered limit selection can be evaluated");
    var byItems = limitStore.CreateSmartPlaylist("Three at random", new TrackQuery { SelectionLimit = new SmartLimit { Unit = "items", Value = 3 } });
    var byTime = limitStore.CreateSmartPlaylist("Five minutes at random", new TrackQuery { SelectionLimit = new SmartLimit { Unit = "minutes", Value = 5 }, RuleGroup = new SmartRuleGroup { Rules = { new SmartRule { Field = "Title", Operator = "startsWith", Value = "Limit" } } } });
    var picked = limitStore.QueryTracks(new() { PlaylistId = byItems }).Select(t => t.Id).OrderBy(x => x).ToArray();
    Check(picked.Length == 3 && limitStore.CountTracks(new() { PlaylistId = byItems }) == 3 && limitStore.QueryTracks(new() { PlaylistId = byItems }).Select(t => t.Id).OrderBy(x => x).SequenceEqual(picked),
          "Item limits pick a consistent random selection until refreshed");
    Check(limitStore.GetSummary(new() { PlaylistId = byTime }).DurationMs == 300_000, "Time limits fill the playlist up to the limit");
    Check(limitStore.CountTracks(new() { PlaylistId = byItems, Search = "Limit 1", SearchField = "Title" }) <= 1, "Browser filters narrow a limited selection rather than refilling it");
    var reshuffled = false;
    for (var attempt = 0; attempt < 20 && !reshuffled; attempt++)
    {
        limitStore.RefreshSmartSelection(byItems);
        reshuffled = !limitStore.QueryTracks(new() { PlaylistId = byItems }).Select(t => t.Id).OrderBy(x => x).SequenceEqual(picked);
    }
    Check(reshuffled, "Refreshing picks a new random selection");
    var selectionPath = Path.Combine(folder, "limit-selection.db"); var selectionStore = new LibraryStore(selectionPath);
    for (var i = 0; i < 20; i++) selectionStore.AddTrack(new Track { Title = $"Pick {i}", Location = Path.Combine(folder, $"pick-{i}.mp3") });
    var selectionPlaylist = selectionStore.CreateSmartPlaylist("Kept picks", new TrackQuery { SelectionLimit = new SmartLimit { Unit = "items", Value = 5 }, RuleGroup = new SmartRuleGroup { Rules = { new SmartRule { Field = "Title", Operator = "startsWith", Value = "Pick" } } } });
    long[] Picks(LibraryStore source) => source.QueryTracks(new() { PlaylistId = selectionPlaylist }).Select(t => t.Id).OrderBy(x => x).ToArray();
    var keptPicks = Picks(selectionStore); selectionStore = new LibraryStore(selectionPath);
    Check(Picks(selectionStore).SequenceEqual(keptPicks), "A random selection survives restarting the app");
    selectionStore.UpdateSmartPlaylist(selectionPlaylist, "Renamed picks", JsonSerializer.Deserialize<TrackQuery>(selectionStore.GetPlaylists().Single(p => p.Id == selectionPlaylist).SmartRulesJson)!);
    Check(Picks(selectionStore).SequenceEqual(keptPicks), "Renaming a limited playlist keeps its selection");
    for (var i = 0; i < 30; i++) selectionStore.AddTrack(new Track { Title = $"Pick new {i}", Location = Path.Combine(folder, $"pick-new-{i}.mp3") });
    Check(Picks(selectionStore).SequenceEqual(keptPicks), "New matching songs do not displace a full selection");
    var droppedPick = selectionStore.GetTrack(keptPicks[0])!; droppedPick.Title = "No longer matching"; selectionStore.SaveTrack(droppedPick);
    var afterDrop = Picks(selectionStore);
    Check(afterDrop.Length == 5 && !afterDrop.Contains(keptPicks[0]) && keptPicks.Skip(1).All(afterDrop.Contains), "A song that stops matching is replaced and the other picks stay");
    var filled = afterDrop; selectionStore = new LibraryStore(selectionPath);
    Check(Picks(selectionStore).SequenceEqual(filled), "The replacement song also survives a restart");
    var editedLimit = JsonSerializer.Deserialize<TrackQuery>(selectionStore.GetPlaylists().Single(p => p.Id == selectionPlaylist).SmartRulesJson)!; editedLimit.SelectionLimit!.Value = 2; selectionStore.UpdateSmartPlaylist(selectionPlaylist, "Renamed picks", editedLimit);
    Check(Picks(selectionStore).Length == 2, "Changing the rules makes a new selection");
    var limitedOnly = new byte[smartInfo.Length]; smartInfo.CopyTo(limitedOnly, 0); limitedOnly[2] = 1; limitedOnly[3] = 3;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(limitedOnly.AsSpan(4, 4), 2); System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(limitedOnly.AsSpan(8, 4), 1);
    var importedLimitPath = Path.Combine(folder, "imported-limit.xml"); File.WriteAllText(importedLimitPath, mediaXml.Replace(Convert.ToBase64String(smartInfo), Convert.ToBase64String(limitedOnly)));
    var importedLimitStore = new LibraryStore(Path.Combine(folder, "imported-limit.db")); importedLimitStore.ImportXml(importedLimitPath);
    var importedLimit = importedLimitStore.GetPlaylists().Single(p => p.PersistentId == "S");
    for (var i = 0; i < 40; i++) importedLimitStore.AddTrack(new Track { Title = $"Local {i}", Location = Path.Combine(folder, $"imported-limit-{i}.mp3") });
    Check(importedLimit.HasRandomLimit && importedLimitStore.QueryTracks(new() { PlaylistId = importedLimit.Id }).Single().PersistentId == "A", "An imported random limit keeps the songs iTunes had selected");
    var snapshotStore = new LibraryStore(Path.Combine(folder, "limit-conversion.db")); snapshotStore.ImportXml(builtInPath);
    var snapshotList = snapshotStore.GetPlaylists().Single(p => p.PersistentId == "S"); var savedIds = snapshotStore.QueryTracks(new() { PlaylistId = snapshotList.Id }).Select(t => t.Id).ToArray();
    for (var i = 0; i < 40; i++) snapshotStore.AddTrack(new Track { Title = $"Other {i}", Location = Path.Combine(folder, $"limit-conversion-{i}.mp3") });
    snapshotStore.UpdateSmartPlaylist(snapshotList.Id, snapshotList.Name, new TrackQuery { SelectionLimit = new SmartLimit { Unit = "items", Value = 1 } });
    Check(savedIds.Contains(snapshotStore.QueryTracks(new() { PlaylistId = snapshotList.Id }).Single().Id), "Saving rules on a snapshot starts from its saved songs");
    var nestedCriteria = new byte[331 + 53 + 6]; System.Text.Encoding.ASCII.GetBytes("SLst").CopyTo(nestedCriteria, 0);
    nestedCriteria[11] = 1; nestedCriteria[139] = 0; nestedCriteria[139 + 64] = 1; nestedCriteria[139 + 68] = 1;
    nestedCriteria[331] = 0x04; nestedCriteria[332] = 1; nestedCriteria[335] = 2;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(nestedCriteria.AsSpan(380, 4), 6);
    System.Text.Encoding.BigEndianUnicode.GetBytes("Été").CopyTo(nestedCriteria, 384);
    Check(ITunesSmartRules.TryDecode(Convert.ToBase64String(smartInfo), Convert.ToBase64String(nestedCriteria), out var decodedNested, out _) &&
          decodedNested?.RuleGroup?.Groups.Single() is { Match: "any" } nested && nested.Rules.Single() is { Field: "Artist", Operator: "contains", Value: "Été" },
          "iTunes nested string rules retain group logic and Unicode");
    var nestedSmart = store.CreateSmartPlaylist("Nested rules", new TrackQuery
    {
        RuleGroup = new SmartRuleGroup
        {
            Match = "all",
            Rules = { new SmartRule { Field = "Rating", Operator = "atLeast", Value = "80" } },
            Groups = { new SmartRuleGroup { Match = "any", Rules = {
                new SmartRule { Field = "Artist", Operator = "is", Value = "Artist" },
                new SmartRule { Field = "Title", Operator = "contains", Value = "no match" }
            } } }
        }
    });
    Check(store.CountTracks(new() { PlaylistId = nestedSmart }) == 1 &&
          store.CountTracks(new() { PlaylistId = nestedSmart, Artist = "Other" }) == 0,
          "Nested all/any smart rules combine with browser filters");
    var artistSmart = store.CreateSmartPlaylist("Artist rule", new()
    {
        Artist = "Artist",
        Search = "Local edit"
    });
    Check(store.CountTracks(new()
    {
        PlaylistId = artistSmart,
        Artist = "Other"
    }) == 0 && store.CountTracks(new()
    {
        PlaylistId = artistSmart,
        Search = "100%", SearchField = "Title"
    }) == 0, "Conflicting browser/search cannot broaden mandatory smart playlist rules");
    var dragOrder = store.CreatePlaylist("Drag order");
    var otherTrack = store.QueryTracks(new() { SearchField = "Title", Search = "100%" }).Single();
    store.AddToPlaylist(dragOrder, new[] { track.Id, otherTrack.Id, track.Id, otherTrack.Id });
    Check(store.ReorderPlaylistItems(dragOrder, new long[] { 0, 2 }, 3, true).SequenceEqual(new long[] { 2, 3 }), "Drag reordering reports where the moved occurrences landed");
    Check(store.QueryTracks(new() { PlaylistId = dragOrder, SortBy = "PlaylistOrder" }).Select(x => x.Id).SequenceEqual(new[] { otherTrack.Id, otherTrack.Id, track.Id, track.Id }), "Drag reordering preserves selected duplicate occurrences and relative order");
    Check(store.ReorderPlaylistItems(dragOrder, new long[] { 2 }, 0, false).SequenceEqual(new long[] { 0 }), "Dropping before an occurrence reports the new position");
    Check(store.QueryTracks(new() { PlaylistId = dragOrder, SortBy = "PlaylistOrder" }).Select(x => x.Id).SequenceEqual(new[] { track.Id, otherTrack.Id, otherTrack.Id, track.Id }), "Playlist occurrences can be dropped before another occurrence");
    var reorder = store.CreatePlaylist("Reorder");
    store.AddToPlaylist(reorder, new[] { track.Id, items[0].Id, track.Id });
    Check(store.MovePlaylistItem(reorder, 2, -1) == 1, "Moving a playlist occurrence reports its new position");
    Check(store.QueryTracks(new()
    {
        PlaylistId = reorder,
        SortBy = "PlaylistOrder"
    }).Select(x => x.Id).SequenceEqual(new[] { track.Id, track.Id, items[0].Id }), "Reorder targets one duplicate occurrence");
    store.RemovePlaylistPositions(reorder, new[] { 1L });
    Check(store.CountTracks(new()
    {
        PlaylistId = reorder
    }) == 2 && store.QueryTracks(new()
    {
        PlaylistId = reorder,
        SortBy = "PlaylistOrder"
    }).First().PlaylistPosition == 0, "Removing one occurrence preserves its duplicate");
    Check(store.QueryTracks(new() { PlaylistId = reorder, SortBy = "PlaylistOrder" }).Select(t => t.PlaylistPosition).SequenceEqual(new long?[] { 0, 1 }), "Removing an occurrence closes playlist position gaps");
    var pasteSource = store.CreatePlaylist("Cut source"); var pasteTarget = store.CreatePlaylist("Paste target");
    var uniqueTarget = store.CreatePlaylist("Unique copy target");
    store.AddToPlaylist(uniqueTarget, new[] { track.Id });
    var uniqueResult = store.AddNewTracksToPlaylist(uniqueTarget, new[] { track.Id, otherTrack.Id, otherTrack.Id });
    Check(uniqueResult.Added == 1 && uniqueResult.Skipped == 2 && store.QueryTracks(new() { PlaylistId = uniqueTarget, SortBy = "PlaylistOrder" }).Select(t => t.Id).SequenceEqual(new[] { track.Id, otherTrack.Id }), "Copying skips tracks already in the playlist and repeated selections");
    var moveSource = store.CreatePlaylist("Move source"); var moveTarget = store.CreatePlaylist("Move target");
    store.AddToPlaylist(moveSource, new[] { track.Id, otherTrack.Id }); store.AddToPlaylist(moveTarget, new[] { track.Id });
    var moveResult = store.MoveNewTracksToPlaylist(moveTarget, new[] { track.Id, otherTrack.Id }, moveSource, new long[] { 0, 1 });
    Check(moveResult.Added == 1 && moveResult.Skipped == 1 && store.QueryTracks(new() { PlaylistId = moveSource }).Single().Id == track.Id && store.CountTracks(new() { PlaylistId = moveTarget }) == 2, "Moving skips duplicates and retains skipped tracks in the source");
    store.AddToPlaylist(pasteSource, new[] { track.Id, otherTrack.Id, track.Id });
    store.PastePlaylistTracks(pasteTarget, new[] { track.Id, track.Id });
    Check(store.CountTracks(new() { PlaylistId = pasteSource }) == 3 && store.CountTracks(new() { PlaylistId = pasteTarget }) == 2, "Copy paste keeps source and duplicate occurrences");
    store.PastePlaylistTracks(pasteTarget, new[] { track.Id, track.Id }, pasteSource, new long[] { 0, 2 });
    Check(store.QueryTracks(new() { PlaylistId = pasteSource }).Single().Id == otherTrack.Id && store.CountTracks(new() { PlaylistId = pasteTarget }) == 4, "Cut paste moves selected occurrences and preserves duplicates");
    var staleCut = false;
    try { store.PastePlaylistTracks(pasteTarget, new[] { track.Id }, pasteSource, new long[] { 0 }); } catch (InvalidOperationException) { staleCut = true; }
    Check(staleCut && store.CountTracks(new() { PlaylistId = pasteSource }) == 1 && store.CountTracks(new() { PlaylistId = pasteTarget }) == 4, "A stale cut changes neither playlist");
    store.PastePlaylistTracks(pasteSource, new[] { otherTrack.Id }, pasteSource, new long[] { 0 });
    Check(store.QueryTracks(new() { PlaylistId = pasteSource }).Single().Id == otherTrack.Id, "Cut and paste within one playlist preserves its track");
    var folderId = store.CreateFolder("New folder");
    Check(store.GetPlaylists().Single(x => x.Id == folderId).IsFolder, "Native playlist folders persist");
    var added = store.AddTrack(new()
    {
        Title = "Local",
        Location = Path.Combine(folder, "local.flac")
    });
    var addedAgain = store.UpsertLocalTrack(new()
    {
        Title = "Again",
        Location = Path.Combine(folder, "local.flac")
    });
    Check(added == addedAgain, "Repeated local file imports deduplicate by location");
    File.WriteAllText(path, Xml().Replace("</plist>", ""));
    bool invalid = false;
    try
    {
        store.ImportXml(path);
    }
    catch (XmlException) { invalid = true; }
    Check(invalid && store.CountTracks() == 3 && store.QueryTracks(new()
    {
        Search = "Local edit"
    }).Single().PlayCount == 8, "Malformed XML rolls back entire migration");
    File.WriteAllText(path, Xml());
    using (var cts = new CancellationTokenSource())
    {
        cts.Cancel();
        bool canceled = false;
        try
        {
            store.ImportXml(path, null, cts.Token);
        }
        catch (OperationCanceledException) { canceled = true; }
        Check(canceled && store.CountTracks() == 3, "Canceled migration leaves prior database intact");
    }
    var backup = Path.Combine(folder, "backup.db");
    store.Backup(backup);
    Check(new LibraryStore(backup).CountTracks() == 3, "SQLite backup captures committed records consistently");
    store.DeletePlaylist(p.Id);
    Check(!store.GetPlaylists().Any(x => x.Id == p.Id) && store.CountTracks() == 3, "Deleting a playlist leaves audio tracks intact");
    var legacy = Path.Combine(folder, "legacy.db");
    store.Backup(legacy);
    using (var c = new SqliteConnection($"Data Source={legacy}"))
    {
        c.Open();
        c.CreateCollation("WBTUNES_NOCASE", (a, b) => System.Globalization.CultureInfo.InvariantCulture.CompareInfo.Compare(a, b, System.Globalization.CompareOptions.IgnoreCase));
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            ALTER TABLE tracks ADD COLUMN raw_metadata TEXT NOT NULL DEFAULT '{}';
            UPDATE tracks SET raw_metadata=(SELECT raw_metadata FROM track_raw_metadata WHERE track_id=id);
            DROP TABLE track_raw_metadata;
            DROP TRIGGER catalog_track_update;
            DROP TRIGGER rs_track_catalog_update;
            ALTER TABLE tracks DROP COLUMN is_protected;
            ALTER TABLE tracks DROP COLUMN is_remote;
            ALTER TABLE tracks DROP COLUMN bpm;
            UPDATE tracks SET raw_metadata=json_set(raw_metadata,'$.Protected',json('true'),'$."Track Type"','Remote','$.BPM','108') WHERE persistent_id='A';
            UPDATE tracks SET raw_metadata='invalid legacy JSON' WHERE persistent_id='B';
            """;
        cmd.ExecuteNonQuery();
        cmd.CommandText = "DROP TRIGGER tracks_search_insert; DROP TRIGGER tracks_search_update; DROP TRIGGER tracks_search_delete; DROP TABLE tracks_search; DROP INDEX tracks_sort_album_artist_album; ALTER TABLE tracks DROP COLUMN sort_album_artist; ALTER TABLE tracks DROP COLUMN sort_composer;";
        cmd.ExecuteNonQuery();
    }
    // Abort the bulk update after the side table has been filled. Both DDL and data must roll back.
    var retryFolder = Directory.CreateDirectory(Path.Combine(folder, "interrupted-upgrade")).FullName;
    var retryDb = Path.Combine(retryFolder, "library.db");
    using (var old = new SqliteConnection($"Data Source={legacy}"))
    using (var copy = new SqliteConnection($"Data Source={retryDb}"))
    {
        old.Open(); copy.Open(); old.BackupDatabase(copy);
        using var cmd = copy.CreateCommand();
        cmd.CommandText = "CREATE TRIGGER interrupt_copy BEFORE UPDATE OF bpm ON tracks BEGIN SELECT raise(ABORT,'interrupted copy'); END";
        cmd.ExecuteNonQuery();
        try { _ = new LibraryStore(retryDb); throw new Exception("Interrupted migration succeeded"); }
        catch (SqliteException ex) when (ex.Message.Contains("interrupted copy")) { }
        cmd.CommandText = "SELECT raw_metadata FROM tracks WHERE persistent_id='B' AND NOT EXISTS(SELECT 1 FROM sqlite_schema WHERE name='track_raw_metadata')";
        Check((string)cmd.ExecuteScalar()! == "invalid legacy JSON", "Interrupted metadata migration restores the old table and its data");
        cmd.CommandText = "DROP TRIGGER interrupt_copy"; cmd.ExecuteNonQuery();
    }
    Check(new LibraryStore(retryDb).CountTracks() == 3, "An interrupted metadata migration can be retried");
    var migrated = new LibraryStore(legacy);
    using (var c = new SqliteConnection($"Data Source={legacy}"))
    {
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM pragma_table_info('tracks') WHERE name='raw_metadata'";
        Check((long)cmd.ExecuteScalar()! == 0, "Upgraded tracks no longer contain the JSON column");
        cmd.CommandText = "SELECT count(*) FROM tracks JOIN track_raw_metadata ON id=track_id WHERE (persistent_id='A' AND is_protected=1 AND is_remote=1 AND bpm=108) OR (persistent_id='B' AND is_protected=0 AND is_remote=0 AND bpm=0 AND raw_metadata='invalid legacy JSON')";
        Check((long)cmd.ExecuteScalar()! == 2, "Upgrade retains malformed metadata and materializes protected, remote and BPM using the original coercions");
        long Generation(string table) { cmd.CommandText = $"SELECT value FROM {table}"; return (long)cmd.ExecuteScalar()!; }
        var catalog = Generation("catalog_generation"); var radio = Generation("radiostudio_generation");
        cmd.CommandText = """UPDATE track_raw_metadata SET raw_metadata=json_set(raw_metadata,'$.BPM',109) WHERE track_id=(SELECT id FROM tracks WHERE persistent_id='A')""";
        cmd.ExecuteNonQuery();
        Check(Generation("catalog_generation") > catalog && Generation("radiostudio_generation") > radio, "A metadata-only edit advances both generations");
        cmd.CommandText = "SELECT bpm FROM tracks WHERE persistent_id='A'";
        Check((long)cmd.ExecuteScalar()! == 109, "A metadata-only edit refreshes the projected BPM");
    }
    var metadataBackup = Directory.GetFiles(folder, "before-track-metadata-*.db").Single();
    using (var c = new SqliteConnection($"Data Source={metadataBackup};Mode=ReadOnly"))
    {
        c.Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT raw_metadata FROM tracks WHERE persistent_id='B'";
        Check((string)cmd.ExecuteScalar()! == "invalid legacy JSON", "Upgrade kept a readable backup with the original track schema");
    }
    var migratedTrack = migrated.GetTrack(track.Id)!;
    Check(migratedTrack.SortAlbumArtist == "Artist, Album" && migratedTrack.SortComposer == "Composer, The", "Legacy schema backfills preserved Apple sort values without XML reimport");
    Check(migratedTrack.Title == "Local edit" && migratedTrack.PlayCount == 8 && migrated.CountTracks() == 3 && migrated.GetPlaylists().Count == store.GetPlaylists().Count, "Schema upgrade preserves local edits, history and playlist membership");
    Check(new LibraryStore(legacy).GetTrack(track.Id)!.SortComposer == "Composer, The", "Schema migration is idempotent");
    Check(Directory.GetFiles(folder, "before-track-metadata-*.db").Length == 1, "Reopening an upgraded database skips the metadata migration");
    // Libraries from before bit and sample rates had columns, and before plays stopped advancing the library XML's generation.
    var ratesPath = Path.Combine(folder, "legacy-rates.db"); var ratesStore = new LibraryStore(ratesPath);
    var rated = ratesStore.AddTrack(new Track { Title = "Rated", Location = Path.Combine(folder, "rated.mp3"), BitRateKbps = 256, SampleRate = 44100 });
    var unrated = ratesStore.AddTrack(new Track { Title = "Unrated", Location = Path.Combine(folder, "unrated.mp3") });
    using (var c = new SqliteConnection($"Data Source={ratesPath};Pooling=False"))
    {
        c.Open();
        c.CreateCollation("WBTUNES_NOCASE", (a, b) => System.Globalization.CultureInfo.InvariantCulture.CompareInfo.Compare(a, b, System.Globalization.CompareOptions.IgnoreCase));
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DROP TRIGGER rs_track_catalog_update; CREATE TRIGGER rs_track_update AFTER UPDATE ON tracks BEGIN UPDATE radiostudio_generation SET value=value+1 WHERE id=1; END; ALTER TABLE tracks DROP COLUMN bit_rate; ALTER TABLE tracks DROP COLUMN sample_rate;";
        cmd.ExecuteNonQuery();
    }
    ratesStore = new LibraryStore(ratesPath);
    Check(ratesStore.GetTrack(rated) is { BitRateKbps: 256, SampleRate: 44100 } && ratesStore.GetTrack(unrated) is { BitRateKbps: 0, SampleRate: 0 }, "Upgrading copies bit and sample rates from the raw metadata into their columns");
    SmartRuleGroup Rule(string field, string value) => new() { Rules = new() { new SmartRule { Field = field, Operator = "greaterThan", Value = value } } };
    Check(ratesStore.CountTracks(new TrackQuery { RuleGroup = Rule("BitRate", "200") }) == 1 && ratesStore.CountTracks(new TrackQuery { RuleGroup = Rule("SampleRate", "0") }) == 1, "Bit and sample rate smart rules read the columns");
    long ExportGeneration() { using var c = new SqliteConnection($"Data Source={ratesPath};Mode=ReadOnly;Pooling=False"); c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "SELECT value FROM radiostudio_generation WHERE id=1"; return (long)cmd.ExecuteScalar()!; }
    var exportGeneration = ExportGeneration();
    ratesStore.RecordPlay(rated); ratesStore.IncreasePlayCounts(new[] { rated }, 2); ratesStore.ReducePlayCounts(new[] { rated }, 1);
    Check(ExportGeneration() == exportGeneration && ratesStore.GetTrack(rated)!.PlayCount == 2, "Plays leave the library XML's generation unchanged, so playing doesn't rewrite the XML");
    var stampedXml = Path.Combine(folder, "stamped.xml"); var beforeStamp = DateTime.UtcNow.AddSeconds(-1);
    Check(ratesStore.ReadXmlExportStamp(stampedXml) == null, "Library XML stamp: a missing file has none");
    ratesStore.ExportXml(stampedXml);
    Check(ratesStore.ReadXmlExportStamp(stampedXml) is { } stamp && stamp.Generation == ExportGeneration() && stamp.SnapshotStartedUtc >= beforeStamp && stamp.SnapshotStartedUtc <= DateTime.UtcNow,
        "Library XML stamp: the file records the generation and snapshot time it was made from, so a relaunch can keep it");
    var otherStore = new LibraryStore(Path.Combine(folder, "stamp-other.db"));
    File.WriteAllText(Path.Combine(folder, "not-an-export.xml"), "<plist version=\"1.0\"><dict><key>Tracks</key><dict/></dict></plist>");
    Check(otherStore.ReadXmlExportStamp(stampedXml) == null && ratesStore.ReadXmlExportStamp(Path.Combine(folder, "not-an-export.xml")) == null, "Library XML stamp: another library's export or a foreign file isn't taken as current");
    var regenred = ratesStore.GetTrack(rated)!; regenred.Genre = "Changed"; ratesStore.SaveTrack(regenred);
    Check(ExportGeneration() > exportGeneration, "Editing a track advances the library XML's generation");
    Check(ratesStore.ReadXmlExportStamp(stampedXml)!.Generation < ExportGeneration(), "Library XML stamp: after an edit the file's generation is behind, so it is rewritten");
    var randomPick = ratesStore.CreateSmartPlaylist("Random pick", new TrackQuery { SelectionLimit = new SmartLimit { Unit = "items", Value = 1, Selection = "random" } });
    exportGeneration = ExportGeneration(); ratesStore.RefreshSmartSelection(randomPick);
    Check(ExportGeneration() > exportGeneration, "A new random selection advances the library XML's generation");
    var searchStore = new LibraryStore(Path.Combine(folder, "search-index.db"));
    var searchTrack = new Track { Title = "Midnight Express", Artist = "The Example", Location = Path.Combine(folder, "search.mp3") };
    searchTrack.Id = searchStore.AddTrack(searchTrack);
    Check(searchStore.QueryTracks(new TrackQuery { Search = "night", SearchField = "Title" }).Count == 1 && searchStore.QueryTracks(new TrackQuery { Search = "example" }).Count == 1, "Trigram index finds field and all-field substrings");
    searchTrack.Title = "Changed Song"; searchStore.SaveTrack(searchTrack);
    Check(searchStore.QueryTracks(new TrackQuery { Search = "night", SearchField = "Title" }).Count == 0 && searchStore.QueryTracks(new TrackQuery { Search = "anged", SearchField = "Title" }).Count == 1, "Search index follows track edits");
    var pirates = new Track { Title = "Pirates of the Caribbean", Artist = "Hans Zimmer", Location = Path.Combine(folder, "pirates.mp3") };
    pirates.Id = searchStore.AddTrack(pirates);
    Check(searchStore.QueryTracks(new TrackQuery { Search = "pirates carib", SearchField = "Title" }).Single().Id == pirates.Id, "Multiple search words match substrings in any order");
    Check(searchStore.QueryTracks(new TrackQuery { Search = "carib   PIRATES", SearchField = "Title" }).Single().Id == pirates.Id, "Search words ignore order, repeated whitespace and ASCII case");
    Check(searchStore.QueryTracks(new TrackQuery { Search = "pirates zimmer" }).Single().Id == pirates.Id, "All-fields search permits words in different fields");
    Check(searchStore.QueryTracks(new TrackQuery { Search = "pirates zimmer", SearchField = "Title" }).Count == 0, "Field search requires every word in the selected field");
    Check(searchStore.QueryTracks(new TrackQuery { Search = "pirates missing" }).Count == 0, "A missing search word excludes the track");
    Check(searchStore.QueryTracks(new TrackQuery { Search = "true" }).Count == 2, "All-field search retains boolean matching");
    using (var cancelled = new CancellationTokenSource()) { cancelled.Cancel(); try { searchStore.QueryTracks(new TrackQuery(), cancelled.Token); throw new Exception("Cancelled search succeeded"); } catch (OperationCanceledException) { Check(true, "Cancelled search stops before executing"); } }
    var sorting = new LibraryStore(Path.Combine(folder, "sorting.db"));
    long AddSorted(string title, string display, string sort, int year) => sorting.AddTrack(new()
    {
        Title = title,
        AlbumArtist = display,
        SortAlbumArtist = sort,
        Composer = display,
        SortComposer = sort,
        Year = year,
        Location = Path.Combine(folder, title + ".wav")
    });
    var sortA = AddSorted("Zulu", "Z display", "A sorted", 2000);
    var sortB = AddSorted("Alpha", "A display", "Z sorted", 2000);
    var sortC = AddSorted("Charlie", "Z display", "A sorted", 2020);
    var sortD = AddSorted("Bravo", "Z display", "A sorted", 2020);
    var compound = new TrackQuery { Sorts = new() { new("AlbumArtist"), new("Year", true), new("Title", true) } };
    Check(sorting.QueryTracks(compound).Select(x => x.Id).SequenceEqual(new[] { sortC, sortD, sortA, sortB }), "Compound ordering honors explicit album-artist override and per-column directions");
    Check(sorting.QueryQueue(compound).Select(x => x.TrackId).SequenceEqual(sorting.QueryTracks(compound).Select(x => x.Id)), "Compound playback queue follows displayed ordering");
    Check(sorting.QueryTracks(new()
    {
        SortBy = "Composer"
    }).First().SortComposer == "A sorted" && sorting.QueryTracks(new()).Select(x => x.Id).SequenceEqual(new[] { sortB, sortD, sortC, sortA }), "Composer override applies while empty compound sort retains defaults");
    var albumArtistSmart = sorting.CreateSmartPlaylist("Album artist", new()
    {
        AlbumArtist = "Z display"
    });
    Check(sorting.CountTracks(new()
    {
        PlaylistId = albumArtistSmart,
        AlbumArtist = "A display"
    }) == 0, "Album-artist browser filter cannot broaden mandatory smart rule");
    bool badSort = false;
    try
    {
        sorting.QueryQueue(new()
        {
            Sorts = new() { new("title; DROP TABLE tracks;") }
        });
    }
    catch (ArgumentException) { badSort = true; }
    Check(badSort && sorting.CountTracks() == 4, "Compound sort rejects fields outside the allowlist");
    if (args.Length >= 2 && args[0] == "--real")
    {
        var realDb = Path.Combine(folder, "real.db");
        var real = new LibraryStore(realDb);
        var timer = Stopwatch.StartNew();
        var result = real.ImportXml(args[1], new Progress<ImportProgress>(x => { if (x.Tracks % 25000 == 0 && x.Playlists == 0) Console.WriteLine(x.Message); }));
        timer.Stop();
        var uniqueTracks = real.CountTracks();
        Check(uniqueTracks > 0 && uniqueTracks <= result.Tracks, "Full existing XML imports with duplicate source locations consolidated");
        var queryTimer = Stopwatch.StartNew();
        real.QueryTracks(new()
        {
            Limit = 500
        });
        queryTimer.Stop();
        var report = new
        {
            Result = result,
            UniqueTracks = uniqueTracks,
            MatchedExistingEntries = result.Tracks - uniqueTracks,
            ImportSeconds = timer.Elapsed.TotalSeconds,
            FirstPageMs = queryTimer.Elapsed.TotalMilliseconds,
            DatabaseBytes = new FileInfo(realDb).Length,
            Playlists = real.GetPlaylists().Count,
            AppleSmartPlaylists = real.GetPlaylists().Count(x => x.IsSmart),
            LiveSmartPlaylists = real.GetPlaylists().Count(x => x.IsSmart && !string.IsNullOrEmpty(x.SmartRulesJson)),
            Folders = real.GetPlaylists().Count(x => x.IsFolder)
        };
        Console.WriteLine("REAL_LIBRARY_REPORT " + JsonSerializer.Serialize(report));
    }
}
catch (Exception e) { Console.Error.WriteLine(e); failures.Add(e.Message); }
try
{
    var searchRows = new[]
    {
        new SearchRow(1, "Come Together", "The Beatles", "", "Abbey Road", false, 40, 259000),
        new SearchRow(2, "Something", "The Beatles", "", "Abbey Road", false, 2, 182000),
        new SearchRow(3, "Halo", "Beyoncé", "", "I Am... Sasha Fierce", false, 9, 261000),
        new SearchRow(4, "Hit One", "Someone", "Someone", "Summer Hits", true, 0, 1000),
        new SearchRow(5, "Hit Two", "Another", "Another", "Summer Hits", true, 0, 1000),
        new SearchRow(6, "Together Again", "Buck Owens", "", "", false, 0, 1000),
        new SearchRow(7, "Together", "Nobody", "", "Other", false, 0, 1000),
    };
    var searchIndex = new LibrarySearchIndex(searchRows, groupCompilations: true);
    try
    {
        searchIndex.Search("beatles", cancellationToken: new CancellationToken(true));
        throw new Exception("Canceled search returned results");
    }
    catch (OperationCanceledException) { Check(true, "Jump: canceled searches stop before scanning"); }
    Check(searchIndex.Search("beatles").Artists.Single().Albums == 1 && searchIndex.Search("buck").Artists.Single().Albums == 0, "Jump: artist album counts group songs and exclude missing albums");
    Check(searchIndex.Search("  ").Songs.Count == 0, "Jump: a blank search finds nothing");
    Check(searchIndex.Search("beyonce").Artists.Single().Name == "Beyoncé", "Jump: accents are optional");
    Check(searchIndex.Search("BEYONCÉ").Songs.Single().Title == "Halo", "Jump: typed accents and case still match");
    Check(searchIndex.Search("beatles abbey").Albums.Single().Album == "Abbey Road", "Jump: words can span album and artist");
    Check(searchIndex.Search("beatles something").Songs.Single().Id == 2, "Jump: words can span song and artist");
    Check(searchIndex.Search("together").Songs[0].Id == 7, "Jump: an exact title outranks a popular partial match");
    Check(searchIndex.Search("together").Songs.Select(x => x.Id).SequenceEqual(new long[] { 7, 6, 1 }), "Jump: titles rank by starts-with, then word match");
    var groupedAlbum = searchIndex.Search("summer hits").Albums.Single();
    Check(groupedAlbum.Songs == 2 && groupedAlbum.Owner == "Compilations" && groupedAlbum.Compilation, "Jump: compilations group into one album");
    Check(new LibrarySearchIndex(searchRows, groupCompilations: false).Search("summer hits").Albums.Count == 2, "Jump: compilation grouping follows the setting");
    Check(searchIndex.Search("buck").Albums.Count == 0 && searchIndex.Search("buck").Songs.Single().Album == "", "Jump: a song with no album is not an album");
    var limited = searchIndex.Search("t", songLimit: 2);
    Check(limited.Songs.Count == 2 && limited.SongTotal > 2, "Jump: results stop at the limit but count every match");
    var manyAlbums = new LibrarySearchIndex(Enumerable.Range(1, 30).Select(i => new SearchRow(i, "Song", "Prolific", "", $"Album {i}", false, 0, 1000)), true).Search("prolific");
    Check(manyAlbums.Artists.Single().Albums == 30, "Jump: artist album counts include every album beyond the result limit");
    Check(manyAlbums.Albums.Count == 8 && manyAlbums.AlbumTotal == 30, "Jump: an artist's albums beyond the first few are counted");
    Check(new LibrarySearchIndex(Enumerable.Range(1, 30).Select(i => new SearchRow(i, "Song", "Prolific", "", $"Album {i}", false, 0, 1000)), true).Search("prolific", albumLimit: 100).Albums.Count == 30, "Jump: every album can be listed");
    Check(new LibrarySearchIndex(Array.Empty<SearchRow>(), true).Search("x").Songs.Count == 0, "Jump: an empty library is searchable");
    var searchStore = new LibraryStore(Path.Combine(folder, "jump-search.db"));
    var searchId = searchStore.AddTrack(new Track { Title = "Indexed", Artist = "Index Artist", Album = "Index Album", Location = Path.Combine(folder, "indexed.mp3"), DurationMs = 1234 });
    var searchRow = searchStore.ReadSearchRows().Single();
    Check(searchRow.Id == searchId && searchRow.Title == "Indexed" && searchRow.Album == "Index Album" && searchRow.DurationMs == 1234, "Jump: the store supplies rows for the index");

    // Library sections: audiobooks come from the iTunes Audiobooks list, voice memos from their genre. A stale built-in Voice Memos list doesn't make its songs memos.
    string SectionTrack(int id, string pid, string name, string genre, string file) => $"<key>{id}</key><dict><key>Track ID</key><integer>{id}</integer><key>Persistent ID</key><string>{pid}</string><key>Name</key><string>{name}</string><key>Genre</key><string>{genre}</string><key>Kind</key><string>AAC audio file</string><key>Location</key><string>file://localhost/M:/Sections/{file}</string></dict>";
    string SectionList(string name, string pid, string flag, params int[] ids) => $"<dict><key>Name</key><string>{name}</string><key>Playlist Persistent ID</key><string>{pid}</string><key>Distinguished Kind</key><integer>{(flag == "Audiobooks" ? 5 : 17)}</integer>{(flag == "" ? "" : $"<key>{flag}</key><true/>")}<key>All Items</key><true/><key>Playlist Items</key><array>{string.Concat(ids.Select(i => $"<dict><key>Track ID</key><integer>{i}</integer></dict>"))}</array></dict>";
    var sectionXml = Path.Combine(folder, "sections.xml");
    File.WriteAllText(sectionXml, $"""
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict><key>Library Persistent ID</key><string>LIB-SECTIONS</string><key>Tracks</key><dict>
{SectionTrack(1, "BOOK", "Chapter 1", "Books &amp; Spoken", "book.m4a")}{SectionTrack(2, "MEMO", "3/17/2011 2:57 PM", "Voice Memo", "memo.m4a")}{SectionTrack(3, "SCORE", "Molotov", "Television", "score.m4a")}{SectionTrack(4, "TALK", "Interview", "Books &amp; Spoken", "talk.m4a")}
</dict><key>Playlists</key><array>{SectionList("Audiobooks", "AB", "Audiobooks", 1)}{SectionList("Voice Memos", "VM", "", 2, 3)}</array></dict></plist>
""");
    var sectionStore = new LibraryStore(Path.Combine(folder, "sections.db"));
    sectionStore.ImportXml(sectionXml);
    string SectionOf(string title) => sectionStore.QueryTracks(new TrackQuery { Search = title, SearchField = "Title" }).Single().MediaCategory;
    Check(SectionOf("Chapter 1") == MediaCategories.Audiobook && SectionOf("3/17/2011 2:57 PM") == MediaCategories.VoiceMemo, "Sections: iTunes audiobooks and voice memos are recognized on import");
    Check(SectionOf("Molotov") == MediaCategories.Music && SectionOf("Interview") == MediaCategories.Music, "Sections: songs in a stale Voice Memos list and spoken word outside the Audiobooks list stay music");
    Check(sectionStore.CountTracks(new TrackQuery { MediaCategory = MediaCategories.Music }) == 2 && sectionStore.CountTracks(new TrackQuery { MediaCategory = MediaCategories.Audiobook }) == 1
        && sectionStore.CountTracks(new TrackQuery { MediaCategory = MediaCategories.VoiceMemo }) == 1 && sectionStore.CountTracks() == 4, "Sections: each view counts only its own tracks; no filter counts all");
    var interview = sectionStore.QueryTracks(new TrackQuery { Search = "Interview", SearchField = "Title" }).Single();
    interview.MediaCategory = MediaCategories.Audiobook; sectionStore.SaveTrack(interview);
    sectionStore.ImportXml(sectionXml);
    Check(SectionOf("Interview") == MediaCategories.Audiobook, "Sections: a section chosen in Get Info survives an iTunes reimport");
    var localBook = sectionStore.AddTrack(new Track { Title = "Local book", Location = Path.Combine(folder, "local.m4b") });
    var localSong = sectionStore.AddTrack(new Track { Title = "Local song", Location = Path.Combine(folder, "local.m4a") });
    Check(sectionStore.GetTrack(localBook)!.MediaCategory == MediaCategories.Audiobook && sectionStore.GetTrack(localSong)!.MediaCategory == MediaCategories.Music, "Sections: an added .m4b file is an audiobook, other files are music");
    var sectionExport = Path.Combine(folder, "sections-export.xml"); var exportReports = new List<XmlExportProgress>();
    sectionStore.ExportXml(sectionExport, progress: new CollectProgress<XmlExportProgress>(exportReports.Add));
    var finalReport = exportReports.Last();
    Check(exportReports.First().Stage == XmlExportStage.Starting && finalReport.Stage == XmlExportStage.Finished && finalReport.TracksWritten == finalReport.TrackCount && finalReport.TrackCount == sectionStore.CountTracks(new TrackQuery())
        && finalReport.PlaylistsWritten == finalReport.PlaylistCount && exportReports.Zip(exportReports.Skip(1)).All(pair => pair.First.Stage <= pair.Second.Stage && pair.First.TracksWritten <= pair.Second.TracksWritten && pair.First.PlaylistsWritten <= pair.Second.PlaylistsWritten),
        "XML export: progress moves forward through its stages and ends with every track and playlist written");
    var exportEstimate = new XmlExportEstimate(null); var fractions = new List<double>();
    foreach (var report in exportReports) { exportEstimate.Update(report); if (exportEstimate.Fraction is { } f) fractions.Add(f); }
    Check(fractions.Count > 0 && fractions.Last() == 1 && fractions.Zip(fractions.Skip(1)).All(pair => pair.First <= pair.Second) && exportEstimate.Remaining == TimeSpan.Zero && exportEstimate.Rates.Length == 3,
        "XML export: the estimated progress never goes backward and reaches 100%");
    var guessed = new XmlExportEstimate(new[] { 0.001, 2.0, 0.01 });
    guessed.Update(new XmlExportProgress(XmlExportStage.Tracks, 0, 10_000, 0, 5, 0, 20, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero));
    var fresh = new XmlExportEstimate(null); fresh.Update(new XmlExportProgress(XmlExportStage.Tracks, 0, 10, 0, 1, 0, 0, default, default, default));
    Check(guessed.Remaining is { } guessedLeft && Math.Abs(guessedLeft.TotalSeconds - 20.2) < 0.01 && guessed.Describe().Contains("Songs 0 of 10,000") && fresh.Remaining == null,
        "XML export: the last export's rates estimate the time left before any work is done, and with none the time left is unknown");
    var exportedSections = System.Xml.Linq.XDocument.Load(sectionExport).Descendants("dict").Where(d => d.Elements("key").Any(k => k.Value == "Persistent ID"))
        .ToDictionary(d => (string)d.Elements("key").First(k => k.Value == "Name").ElementsAfterSelf().First(), d => (string?)d.Elements("key").FirstOrDefault(k => k.Value == "WBTunes Section")?.ElementsAfterSelf().First());
    Check(exportedSections["Chapter 1"] == MediaCategories.Audiobook && exportedSections["3/17/2011 2:57 PM"] == MediaCategories.VoiceMemo && exportedSections["Molotov"] == null, "Sections: the library XML marks audiobooks and voice memos, and leaves music unmarked");
    var copyStore = new LibraryStore(Path.Combine(folder, "sections-copy.db")); copyStore.ImportXml(sectionExport);
    Check(copyStore.CountTracks(new TrackQuery { MediaCategory = MediaCategories.Audiobook }) == 3 && copyStore.CountTracks(new TrackQuery { MediaCategory = MediaCategories.VoiceMemo }) == 1, "Sections: another WBTunes library importing the XML keeps its sections");
    long SectionRuleCount(string op, string value) => sectionStore.CountTracks(new TrackQuery { PlaylistId = sectionStore.CreateSmartPlaylist($"Section {op} {value}", new TrackQuery { RuleGroup = new SmartRuleGroup { Rules = { new SmartRule { Field = "Section", Operator = op, Value = value } } } }) });
    Check(SectionRuleCount("is", MediaCategories.Audiobook) == 3 && SectionRuleCount("isNot", MediaCategories.Music) == 4 && SectionRuleCount("is", MediaCategories.VoiceMemo) == 1, "Sections: smart playlist rules can choose songs by section");
    var badSectionId = sectionStore.CreateSmartPlaylist("Bad section", new TrackQuery { RuleGroup = new SmartRuleGroup { Rules = { new SmartRule { Field = "Section", Operator = "is", Value = "podcast' OR 1=1 --" } } } });
    var badSection = false; try { sectionStore.CountTracks(new TrackQuery { PlaylistId = badSectionId }); } catch (InvalidDataException) { badSection = true; }
    Check(badSection, "Sections: a smart rule with an unknown section is refused");
    Check(sectionStore.QueryTracks(new TrackQuery { MediaCategory = MediaCategories.Music }).All(track => track.MediaCategory == MediaCategories.Music), "Sections: music queries return only music");
    SqliteConnection.ClearAllPools();
}
catch (Exception e) { Console.Error.WriteLine(e); failures.Add(e.Message); }
finally
{
    SqliteConnection.ClearAllPools();
    try
    {
        Directory.Delete(folder, true);
    }
    catch (Exception e) { Console.Error.WriteLine("Temporary test cleanup: " + e.Message); }
}
Console.WriteLine($"{checks - failures.Count}/{checks} checks passed.");
return failures.Count == 0 ? 0 : 1;

sealed class CollectProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
