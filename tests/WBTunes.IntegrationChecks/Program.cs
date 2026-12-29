using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using WBTunes.Audio;
using WBTunes.Core;

if (args.Contains("--playback") && !args.Contains("--use-sound-device"))
{
    Console.Error.WriteLine("Nothing was checked: --playback opens this computer's real sound device, though at volume 0. Add --use-sound-device if the person at this computer agrees.");
    Environment.ExitCode = 3; return;
}
WBTunes.Audio.Dlna.LocalNetwork.ListenOn = System.Net.IPAddress.Loopback; // no firewall question on the screen
var root = Path.Combine(Path.GetTempPath(), "WBTunes-integration-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var count = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); count++; Console.WriteLine("PASS " + message); }
async Task Generate(string file, double seconds)
{
    var info = new ProcessStartInfo(MediaTools.Resolve("ffmpeg")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
    foreach (var argument in new[] { "-v", "error", "-f", "lavfi", "-i", $"sine=frequency=220:duration={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}", "-metadata", "title=Integration Title", "-metadata", "artist=Integration Artist", "-metadata", "album=Integration Album", "-metadata", "album_artist=Integration Album Artist", "-metadata", "track=2", file })
        info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var error = await process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    if (process.ExitCode != 0)
        throw new IOException(error);
}
try
{
    var store = new LibraryStore(Path.Combine(root, "library.db"));
    var adjustmentStore = new LibraryStore(Path.Combine(root, "play-adjustment.db"));
    var adjustmentId = adjustmentStore.AddTrack(new Track { Title = "Adjustment", PlayCount = 7, Location = Path.Combine(root,"adjustment.mp3") });
    var initialViews = adjustmentStore.GetViewVersions();
    adjustmentStore.CreatePlaylist("Unrelated");
    adjustmentStore.SetSetting("sample", "value");
    Check(adjustmentStore.GetViewVersions() == initialViews, "Playlist and settings writes preserve search and Discover");
    using (var db = new SqliteConnection($"Data Source={adjustmentStore.DatabasePath}"))
    {
        db.Open();
        db.CreateCollation("WBTUNES_NOCASE", StringComparer.InvariantCultureIgnoreCase.Compare);
        using var change = db.CreateCommand();
        change.CommandText = "UPDATE tracks SET title='New title', album=album";
        change.ExecuteNonQuery();
        var renamed = adjustmentStore.GetViewVersions();
        Check(renamed.Search > initialViews.Search && renamed.Discover == initialViews.Discover, "A title edit refreshes only search");
        change.CommandText = "UPDATE tracks SET year=1998, title=title";
        change.ExecuteNonQuery();
        var dated = adjustmentStore.GetViewVersions();
        Check(dated.Search == renamed.Search && dated.Discover > renamed.Discover, "A year edit refreshes only Discover");
        initialViews = dated;
    }
    adjustmentStore.RecordPlay(adjustmentId);
    var playedViews = adjustmentStore.GetViewVersions();
    Check(playedViews.Search > initialViews.Search && playedViews.Discover > initialViews.Discover, "Plays refresh ranking and Discover");

    Check(adjustmentStore.ReducePlayCounts(new[] { adjustmentId, adjustmentId }, 3) == 1 && adjustmentStore.GetTrack(adjustmentId)!.PlayCount == 5, "Play-count reduction applies once per track and includes local plays");
    adjustmentStore.ReducePlayCounts(new[] { adjustmentId }, 100);
    Check(adjustmentStore.GetTrack(adjustmentId)!.PlayCount == 0, "Play-count reduction stops at zero");
    adjustmentStore.RecordPlay(adjustmentId);
    Check(adjustmentStore.GetTrack(adjustmentId)!.PlayCount == 1, "New plays increment a reduced count");
    Check(adjustmentStore.IncreasePlayCounts(new[] { adjustmentId, adjustmentId }, 4) == 1 && adjustmentStore.GetTrack(adjustmentId)!.PlayCount == 5, "Play-count increase applies once per track");
    var cleanupRoot = Path.Combine(root, "cleanup-managed"); var cleanupAlbum = Path.Combine(cleanupRoot, "Artist", "Album"); Directory.CreateDirectory(cleanupAlbum);
    var deletedPath = Path.Combine(cleanupAlbum, "track.flac"); File.WriteAllText(deletedPath, "x"); File.Delete(deletedPath);
    EmptyManagedFolders.RemoveForDeletedFile(cleanupRoot, deletedPath);
    Check(Directory.Exists(cleanupRoot) && !Directory.Exists(Path.Combine(cleanupRoot, "Artist")), "Empty artist and album folders are removed without removing the managed root");
    var keptFolder = Path.Combine(cleanupRoot, "Keep", "Album"); Directory.CreateDirectory(keptFolder); File.WriteAllText(Path.Combine(keptFolder, "cover.jpg"), "keep");
    EmptyManagedFolders.RemoveForDeletedFile(cleanupRoot, Path.Combine(keptFolder, "gone.flac"));
    Check(File.Exists(Path.Combine(keptFolder, "cover.jpg")), "Folders containing other files are retained");
    var outsideFolder = Path.Combine(root, "outside", "album"); Directory.CreateDirectory(outsideFolder);
    EmptyManagedFolders.RemoveForDeletedFile(cleanupRoot, Path.Combine(outsideFolder, "gone.flac"));
    Check(Directory.Exists(outsideFolder), "Empty folders outside the managed root are never removed");
    var source = Path.Combine(root, "original.flac");
    await Generate(source, 1.2);
    var conversionCover = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/aWQAAAAASUVORK5CYII=");
    AudioTagWriter.WriteArtwork(source, conversionCover);
    var sourceHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source)));
    var output = await new ConversionService().ConvertAsync(source, Path.Combine(root, "converted"), "alac");
    Check(AudioTagWriter.ReadArtwork(output)!.SequenceEqual(conversionCover), "FLAC to ALAC conversion preserves embedded artwork");
    var metadata = await AudioMetadata.ReadAsync(output);
    var track = new Track { Title = metadata.Title, Artist = metadata.Artist, Album = metadata.Album, AlbumArtist = metadata.AlbumArtist, TrackNumber = metadata.TrackNumber, Location = output, DurationMs = metadata.DurationMs };
    track.Id = store.AddTrack(track);
    var imported = store.QueryTracks(new()).Single();
    Check(imported.Title == "Integration Title" && imported.Artist == "Integration Artist" && imported.TrackNumber == 2, "Converted audio imports into database with metadata");
    Check(imported.DurationMs == metadata.DurationMs && imported.Location == output, "Converted duration and file location persist");
    Check(store.AddTrack(track) == imported.Id && store.CountTracks() == 1, "Re-adding the same converted file preserves track identity");
    var visualAlbums = store.QueryVisualAlbums(new TrackQuery { Search = "Integration" }, 0, 10, true);
    Check(visualAlbums.Count == 1 && visualAlbums[0].Album == "Integration Album" && visualAlbums[0].Artist == "Integration Album Artist" && visualAlbums[0].ArtworkPath == output, "Album gallery groups filtered tracks and selects a local cover source");
    Check(store.QueryVisualAlbums(new TrackQuery { Search = "no-such-album" }, 0, 10, true).Count == 0, "Album gallery honors search filters");
    var visualStore = new LibraryStore(Path.Combine(root, "visual.db"));
    visualStore.AddTrack(new Track { Album = "Shared", Artist = "Singer A", AlbumArtist = "", Location = Path.Combine(root, "a.mp3") });
    visualStore.AddTrack(new Track { Album = "Shared", Artist = "Singer B", AlbumArtist = "", Location = Path.Combine(root, "b.mp3") });
    visualStore.AddTrack(new Track { Album = "Collection", Artist = "Singer A", Compilation = true, Location = Path.Combine(root, "c.mp3") });
    visualStore.AddTrack(new Track { Album = "Collection", Artist = "Singer B", Compilation = true, Location = Path.Combine(root, "d.mp3") });
    var visualGroups = visualStore.QueryVisualAlbums(new TrackQuery(), 0, 10, true);
    Check(visualGroups.Count == 3 && visualGroups.Single(x => x.Compilation).TrackCount == 2, "Album gallery separates album artists and groups compilation tracks");
    Check(visualStore.QueryVisualAlbums(new TrackQuery(), 1, 1, true).Single() == visualGroups[1], "Album gallery pages through the complete result");
    visualStore.AddTrack(new Track { Album = "Été", Artist = "Björk", AlbumArtist = "Álbum", Location = Path.Combine(root, "unicode-a.mp3") });
    visualStore.AddTrack(new Track { Album = "été", Artist = "Björk", AlbumArtist = "álbum", Location = Path.Combine(root, "unicode-b.mp3") });
    var unicodeAlbums = visualStore.QueryVisualAlbums(new TrackQuery { Search = "Björk" }, 0, 10, false);
    Check(unicodeAlbums.Count == 1 && unicodeAlbums[0].TrackCount == 2, "Album gallery groups Unicode case variants by effective artist");
    var trackSortedAlbums = visualStore.QueryVisualAlbums(new TrackQuery(), 0, 10, true, sortBy: "Tracks");
    Check(trackSortedAlbums.Zip(trackSortedAlbums.Skip(1), (left, right) => left.TrackCount >= right.TrackCount).All(ordered => ordered), "Album gallery track-count sorting is descending");
    var visualSmart = visualStore.CreateSmartPlaylist("Visual artist rule", new TrackQuery { Artist = "Singer A" });
    var smartAlbums = visualStore.QueryVisualAlbums(new TrackQuery { PlaylistId = visualSmart }, 0, 10, false);
    Check(smartAlbums.Count == 2 && smartAlbums.All(album => album.TrackCount == 1), "Album gallery preserves mandatory live smart-playlist rules");
    var largeVisualPath = Path.Combine(root, "large-visual.db"); var largeVisualStore = new LibraryStore(largeVisualPath);
    using (var largeDb = new SqliteConnection($"Data Source={largeVisualPath}"))
    {
        largeDb.Open(); var compareInfo = System.Globalization.CultureInfo.InvariantCulture.CompareInfo; largeDb.CreateCollation("WBTUNES_NOCASE", (left, right) => compareInfo.Compare(left, right, System.Globalization.CompareOptions.IgnoreCase));
        using var transaction = largeDb.BeginTransaction(); using var insert = largeDb.CreateCommand(); insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO tracks(library_id,persistent_id,title,artist,album_artist,album,location) VALUES('VISUAL-BENCH',$id,'Track '||$id,'Artist '||($id%500),'','Album '||($id%5000),'visual-bench/'||$id)";
        var idParameter = insert.Parameters.Add("$id", SqliteType.Integer);
        for (var id = 1; id <= 100000; id++) { idParameter.Value = id; insert.ExecuteNonQuery(); }
        transaction.Commit();
    }
    // More choices in the column browser than SQLite takes alternatives in one condition.
    var chosenAlbums = Enumerable.Range(0, 3000).Select(i => (i % 2 == 0 ? "ALBUM " : "Album ") + i).ToList();
    var chosenArtists = Enumerable.Range(0, 250).Select(i => $"Artist {i}").Concat(Enumerable.Range(0, 1000).Select(i => $"Nobody {i}")).ToList();
    Check(largeVisualStore.CountTracks(new TrackQuery { Albums = chosenAlbums }) == 60000 && largeVisualStore.CountTracks(new TrackQuery { Albums = chosenAlbums.Append("Björk").ToList() }) == 60000
        && largeVisualStore.QueryQueue(new TrackQuery { Albums = chosenAlbums, Artists = chosenArtists }).Count == 30000 && largeVisualStore.CountTracks(new TrackQuery { AlbumArtists = chosenArtists }) == 50000,
        "Thousands of albums or artists chosen in the column browser filter the list");
    var visualBenchTimer = Stopwatch.StartNew();
    var largeArtistPage = largeVisualStore.QueryVisualArtists(new TrackQuery(), 420, 61);
    var largeAlbumPage = largeVisualStore.QueryVisualAlbums(new TrackQuery(), 4900, 61, false, sortBy: "Album");
    visualBenchTimer.Stop();
    var albumTimer = Stopwatch.StartNew();
    var cachedAlbums = largeVisualStore.GroupVisualAlbums(new TrackQuery(), false);
    var groupedMs = albumTimer.Elapsed.TotalMilliseconds;
    albumTimer.Restart();
    var sorted = cachedAlbums.Order("Album", offset: 4900, limit: 61);
    var sortedMs = albumTimer.Elapsed.TotalMilliseconds;
    Check(sorted.SequenceEqual(largeAlbumPage) && cachedAlbums.Order("RecentlyAdded", "2099-01-01").Count == 0,
        "Reused album groups preserve late pages and apply date cutoffs");
    Console.WriteLine($"INFO 100k tracks: grouping {groupedMs:F1} ms, sorting cached groups {sortedMs:F1} ms");

    Check(largeArtistPage.Count == 61 && largeAlbumPage.Count == 61, "Album and artist visual paging reaches late pages in a synthetic 100k-track catalog");
    Console.WriteLine($"INFO Synthetic 100k visual artist/album page queries: {visualBenchTimer.ElapsedMilliseconds} ms; not a benchmark of the user's full library.");
    using (var share = new HomeShareServer(store))
    {
        var ticket = share.Ticket("127.0.0.1");
        var connectionCode = Convert.ToBase64String(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(ticket));
        Check(HomeShareCode.Parse("  " + connectionCode + "\n") == ticket, "Home Sharing accepts a complete pasted connection code");
        foreach (var badCode in new[] { "", "not a connection code", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{}")) })
        {
            try { HomeShareCode.Parse(badCode); throw new Exception("Invalid connection code accepted"); }
            catch (InvalidDataException ex) { Check(ex.Message.Contains("connection code", StringComparison.OrdinalIgnoreCase), "Invalid Home Sharing codes give a clear message"); }
        }
        var remote = new HomeShareClient(ticket);
        var shared = await remote.ListAsync();
        Check(shared.Count == 1 && shared[0].Metadata.Location == "" && shared[0].Metadata.Title == track.Title, "Home Sharing lists metadata without exposing source paths");
        var browsed = await remote.BrowseAsync(new TrackQuery { Search = "Integration", SortBy = "Album", Limit = 500 });
        Check(browsed.Summary.Tracks == 1 && browsed.Tracks.Count == 1 && browsed.Tracks[0].Metadata.Location == "", "Read-only shared browsing returns matching metadata without exposing paths");
        var genres = await remote.GetFacetsAsync("Artist", new TrackQuery());
        var groups = await remote.GetGroupsAsync("Album", new TrackQuery());
        Check(genres.Contains("Integration Artist") && groups.ContainsKey("Integration Album"), "Shared library exposes browser facets and group counts");
        var received = Path.Combine(root, "received.m4a");
        await remote.DownloadAsync(shared[0], received);
        Check(SHA256.HashData(await File.ReadAllBytesAsync(received)).SequenceEqual(SHA256.HashData(await File.ReadAllBytesAsync(output))), "Home Sharing transfers and verifies audio over pinned TLS");
        try { await remote.DownloadAsync(shared[0], received); throw new Exception("Existing destination overwritten"); }
        catch (IOException) { Check(File.Exists(received) && SHA256.HashData(await File.ReadAllBytesAsync(received)).SequenceEqual(SHA256.HashData(await File.ReadAllBytesAsync(output))), "Home Sharing never overwrites or deletes an existing destination"); }
        var receiver = new LibraryStore(Path.Combine(root, "receiver.db"));
        var receivedTrack = shared[0].Metadata; receivedTrack.Location = received;
        receiver.AddSharedTrack(ticket.LibraryId, shared[0].Id, receivedTrack);
        Check(receiver.HasSharedTrack(ticket.LibraryId, shared[0].Id) && receiver.CountTracks() == 1, "Home Sharing remembers copied track identity");
        var localPlaylist = receiver.CreatePlaylist("Shared imports");
        var shareImport = new HomeShareImportService(receiver, remote, ticket, Path.Combine(root, "share-managed"), Path.Combine(root, "share-staging"), Path.Combine(root, "share-journals"));
        var reusedShare = await shareImport.ImportAsync(shared[0], localPlaylist);
        Check(reusedShare.AlreadyImported && reusedShare.LocalTrackId == receiver.FindSharedTrackId(ticket.LibraryId, shared[0].Id) && receiver.CountTracks(new() { PlaylistId = localPlaylist }) == 1, "Shared imports reuse the existing local track and add it to a playlist");
        var newReceiver = new LibraryStore(Path.Combine(root, "receiver-new.db")); var newPlaylist = newReceiver.CreatePlaylist("Incoming");
        var newImport = new HomeShareImportService(newReceiver, remote, ticket, Path.Combine(root, "share-managed-new"), Path.Combine(root, "share-staging-new"), Path.Combine(root, "share-journals-new"));
        var beforeShareCopy = DateTime.UtcNow.AddSeconds(-1); var remoteDateAdded = shared[0].Metadata.DateAdded;
        var copiedShare = await newImport.ImportAsync(shared[0], newPlaylist);
        Check(newReceiver.GetTrack(copiedShare.LocalTrackId)!.DateAdded >= beforeShareCopy && shared[0].Metadata.DateAdded == remoteDateAdded, "A copied shared track is dated when it was copied, leaving the remote metadata alone");
        Check(!copiedShare.AlreadyImported && newReceiver.CountTracks() == 1 && newReceiver.CountTracks(new() { PlaylistId = newPlaylist }) == 1 && File.Exists(newReceiver.GetTrack(copiedShare.LocalTrackId)!.Location) && File.Exists(output), "Shared audio imports into a local playlist without altering the remote file");
        Check(newReceiver.FindExistingSharedTracks(ticket.LibraryId, new[] { (shared[0].Id, shared[0].Metadata) })[shared[0].Id] == copiedShare.LocalTrackId, "A previously copied shared track is reported as already in the library");
        var sameSongStore = new LibraryStore(Path.Combine(root, "receiver-same.db")); var sameSongPath = Path.Combine(root, "same-song.m4a"); await File.WriteAllBytesAsync(sameSongPath, new byte[] { 1, 2, 3 });
        var m = shared[0].Metadata; var sameSongId = sameSongStore.AddTrack(new Track { Title = m.Title.ToUpperInvariant(), Artist = m.Artist, Album = m.Album, TrackNumber = m.TrackNumber, DiscNumber = m.DiscNumber, DurationMs = m.DurationMs + 1000, Location = sameSongPath });
        Check(sameSongStore.FindExistingSharedTracks(ticket.LibraryId, new[] { (shared[0].Id, m) }).GetValueOrDefault(shared[0].Id) == sameSongId, "A local track with the same details counts as already in the library");
        var otherLength = new Track { Title = m.Title, Artist = m.Artist, Album = m.Album, TrackNumber = m.TrackNumber, DiscNumber = m.DiscNumber, DurationMs = m.DurationMs + 60000 };
        Check(sameSongStore.FindExistingSharedTracks(ticket.LibraryId, new[] { (shared[0].Id, otherLength) }).Count == 0, "A different length is not treated as the same track");
        var reusedIdStore = new LibraryStore(Path.Combine(root, "receiver-reused-id.db")); var reusedIdPath = Path.Combine(root, "reused-id-old-song.m4a"); await File.WriteAllBytesAsync(reusedIdPath, new byte[] { 4, 5, 6 });
        var oldSongId = reusedIdStore.AddSharedTrack(ticket.LibraryId, shared[0].Id, new Track { Title = "Old Song", Artist = "Old Artist", Album = "Old Album", TrackNumber = m.TrackNumber, DurationMs = m.DurationMs, Location = reusedIdPath });
        Check(reusedIdStore.FindExistingSharedTracks(ticket.LibraryId, new[] { (shared[0].Id, m) }).Count == 0, "A remote ID reused for a different song is not treated as already in the library");
        var reusedIdImport = await new HomeShareImportService(reusedIdStore, remote, ticket, Path.Combine(root, "share-managed-reused"), Path.Combine(root, "share-staging-reused"), Path.Combine(root, "share-journals-reused")).ImportAsync(shared[0]);
        Check(!reusedIdImport.AlreadyImported && reusedIdImport.LocalTrackId != oldSongId && reusedIdStore.CountTracks() == 2 && reusedIdStore.GetTrack(oldSongId)!.Title == "Old Song" && reusedIdStore.GetTrack(oldSongId)!.Location == Path.GetFullPath(reusedIdPath) && reusedIdStore.FindSharedTrackId(ticket.LibraryId, shared[0].Id) == reusedIdImport.LocalTrackId, "A song arriving on a reused remote ID is copied and leaves the older song alone");
        var firstCopy = newReceiver.GetTrack(copiedShare.LocalTrackId)!; var firstBytes = await File.ReadAllBytesAsync(firstCopy.Location);
        var addedCopy = await newImport.ImportAsync(shared[0], null, default, SharedDuplicateAction.AddCopy);
        var secondCopy = newReceiver.GetTrack(addedCopy.LocalTrackId)!;
        Check(addedCopy.LocalTrackId != firstCopy.Id && !addedCopy.AlreadyImported && newReceiver.CountTracks() == 2 && secondCopy.Location != firstCopy.Location && File.Exists(secondCopy.Location) && File.Exists(firstCopy.Location) && newReceiver.FindSharedTrackId(ticket.LibraryId, shared[0].Id) == firstCopy.Id, "Add as new copy keeps the existing track and adds a second file");
        var edited = newReceiver.GetTrack(firstCopy.Id)!; edited.Title = "Edited locally"; edited.Rating = 80; newReceiver.SaveTrack(edited);
        await File.WriteAllBytesAsync(firstCopy.Location, new byte[] { 9, 9, 9 });
        var overwritten = await newImport.ImportAsync(shared[0], null, default, SharedDuplicateAction.Overwrite);
        var afterOverwrite = newReceiver.GetTrack(firstCopy.Id)!;
        Check(overwritten.Overwritten && overwritten.LocalTrackId == firstCopy.Id && newReceiver.CountTracks() == 2 && afterOverwrite.Location == firstCopy.Location && afterOverwrite.Title == m.Title && afterOverwrite.Rating == 80 && afterOverwrite.FileSizeBytes == firstBytes.Length && SHA256.HashData(await File.ReadAllBytesAsync(firstCopy.Location)).SequenceEqual(SHA256.HashData(firstBytes)) && newReceiver.CountTracks(new() { PlaylistId = newPlaylist }) == 1, "Overwrite replaces the file and details and keeps the rating and playlist entry");
        var otherType = afterOverwrite; var wavPath = Path.Combine(root, "share-managed-new", "old-type", "old.wav"); Directory.CreateDirectory(Path.GetDirectoryName(wavPath)!); await File.WriteAllBytesAsync(wavPath, new byte[] { 7 });
        otherType.Location = wavPath; newReceiver.SaveTrack(otherType);
        var retyped = await newImport.ImportAsync(shared[0], null, default, SharedDuplicateAction.Overwrite);
        var afterRetype = newReceiver.GetTrack(retyped.LocalTrackId)!;
        Check(retyped.Overwritten && !File.Exists(wavPath) && !Directory.Exists(Path.GetDirectoryName(wavPath)!) && File.Exists(afterRetype.Location) && Path.GetExtension(afterRetype.Location) == shared[0].Extension, "Overwriting with another file type stores the new file and removes the old one");
        var keptBeforeCount = newReceiver.CountTracks(); var keptBytes = await File.ReadAllBytesAsync(afterRetype.Location);
        var kept = await newImport.ImportAsync(shared[0]);
        Check(kept.AlreadyImported && newReceiver.CountTracks() == keptBeforeCount && (await File.ReadAllBytesAsync(afterRetype.Location)).SequenceEqual(keptBytes), "Keep existing copies nothing");

        try { await new HomeShareClient(ticket with { Secret = "wrong" }).ListAsync(); throw new Exception("Bad secret accepted"); }
        catch (IOException) { Check(true, "Home Sharing rejects incorrect pairing secrets"); }
        try { await new HomeShareClient(ticket with { Fingerprint = new string('0', 64) }).ListAsync(); throw new Exception("Bad certificate accepted"); }
        catch (System.Security.Authentication.AuthenticationException) { Check(true, "Home Sharing rejects untrusted certificates"); }
    }
    var persistentStore = new LibraryStore(Path.Combine(root, "persistent-sharing.db"));
    ShareTicket persistentTicket;
    using (var firstServer = new HomeShareServer(persistentStore, "Persistent test", persistent: true))
    {
        persistentTicket = firstServer.Ticket("127.0.0.1") with { HostName = "" };
        await new HomeShareClient(persistentTicket).PingAsync();
        HomeShareStorage.Write(persistentStore, "paired-test", new List<ShareTicket> { persistentTicket });
        Check(HomeShareStorage.Read<List<ShareTicket>>(persistentStore, "paired-test")?.Single() == persistentTicket && !persistentStore.GetSetting("paired-test")!.Contains(persistentTicket.Secret), "Remembered pairing survives storage without plaintext credentials");
    }
    try { using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2)); await new HomeShareClient(persistentTicket).PingAsync(deadline.Token); throw new Exception("Stopped share appeared online"); }
    catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException) { Check(true, "A stopped shared computer is detected as offline"); }
    using (var restartedServer = new HomeShareServer(persistentStore, "Persistent test", persistent: true))
    {
        var restartedTicket = restartedServer.Ticket("127.0.0.1") with { HostName = "" };
        await new HomeShareClient(persistentTicket).PingAsync();
        Check(restartedTicket == persistentTicket, "Saved pairing reconnects after sharing restarts without a new code");
    }
    var convertedLibrary = new LibraryStore(Path.Combine(root, "managed-conversion.db"));
    var conversionRoot = Path.Combine(root, "managed-conversion-media");
    var managedConversion = new ManagedConversionService(convertedLibrary, conversionRoot, Path.Combine(root, "conversion-journals"));
    var conversionSource = new Track { Title = "Test conversion", Artist = "Track Artist", AlbumArtist = "Album Artist", Album = "Test Album", TrackNumber = 2, Location = source, Rating = 80 };
    var conversionResult = await managedConversion.ConvertAsync(conversionSource, "aac", new ConversionOptions { RateMode = "vbr", BitRateKbps = 192, Channels = 2 });
    Check(AudioTagWriter.ReadArtwork(conversionResult.Location)!.SequenceEqual(conversionCover), "Managed FLAC to AAC conversion preserves embedded artwork");
    var storedConversion = convertedLibrary.GetTrack(conversionResult.TrackId)!;
    Check(storedConversion.BitRateKbps > 0 && storedConversion.SampleRate > 0, "Managed conversion stores audio bitrate and sample rate");
    Check(storedConversion.Location.StartsWith(conversionRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(storedConversion.Location) && storedConversion.Rating == 80, "Conversion is imported directly into the managed library with metadata");
    Check(storedConversion.Location.Contains(Path.Combine("Album Artist", "Test Album")) && File.Exists(source), "Managed conversion writes directly into organized media and preserves its source");
    foreach (var artworkFormat in new[] { "mp3", "flac", "wav", "aiff" })
    {
        var artworkOutput = await new ConversionService().ConvertAsync(source, Path.Combine(root, "artwork-" + artworkFormat), artworkFormat);
        Check(AudioTagWriter.ReadArtwork(artworkOutput)!.SequenceEqual(conversionCover), $"Conversion to {artworkFormat} preserves embedded artwork");
    }
    var secondConversion = await managedConversion.ConvertAsync(conversionSource, "aac", new ConversionOptions());
    Check(secondConversion.Location != conversionResult.Location && File.Exists(conversionResult.Location) && convertedLibrary.CountTracks() == 2, "Repeated conversions avoid overwriting existing managed audio");
    var dropFolder = Path.Combine(root, "drop-source"); var nestedDrop = Path.Combine(dropFolder, "nested"); Directory.CreateDirectory(nestedDrop);
    var dropOne = Path.Combine(dropFolder, "one.flac"); var dropTwo = Path.Combine(nestedDrop, "two.flac");
    File.Copy(source, dropOne); File.Copy(source, dropTwo); File.WriteAllText(Path.Combine(dropFolder, "notes.txt"), "not audio");
    var cover = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/aWQAAAAASUVORK5CYII=");
    AudioTagWriter.WriteArtwork(dropOne, cover);
    var dropStore = new LibraryStore(Path.Combine(root, "drop-library.db")); var dropPlaylist = dropStore.CreatePlaylist("Drop target");
    var dropMedia = Path.Combine(root, "drop-managed"); var dropService = new AudioDropImportService(dropStore, dropMedia, true, Path.Combine(root, "drop-journals"), Path.Combine(root, "drop-logs"));
    var sourceMetadata = await AudioMetadata.ReadAsync(source);
    Check(sourceMetadata.DescribeKind(source) == "FLAC audio file", "Kind describes the actual FLAC codec");
    var dropUpdates = new List<AudioDropProgress>();
    var dropResult = await dropService.ImportAsync(new[] { dropFolder, dropOne }, dropPlaylist, new InlineProgress<AudioDropProgress>(dropUpdates.Add));
    Check(dropResult.Imported == 2 && dropResult.Existing == 0 && dropResult.AddedToPlaylist == 2 && dropResult.Unsupported == 1 && dropStore.CountTracks() == 2, "Dropping nested folders imports supported files once and adds them to the playlist");
    Check(dropStore.QueryTracks(new() { Limit = 10 }).All(t => t.Location.StartsWith(dropMedia, StringComparison.OrdinalIgnoreCase) && File.Exists(t.Location)) && File.Exists(dropOne) && File.Exists(dropTwo), "Managed folder drops copy into organized storage and retain original files");
    Check(dropStore.QueryTracks(new() { Limit = 10 }).All(t => t.BitRateKbps > 0 && t.SampleRate > 0), "Dropped files retain their probed bitrate and sample rate");
    Check(dropStore.QueryTracks(new() { Limit = 10 }).All(t => t.Kind == "FLAC audio file"), "Dropped audio imports include format in Kind");
    var kindLegacyStore = new LibraryStore(Path.Combine(root, "legacy-kind.db"));
    var legacyId = kindLegacyStore.AddTrack(new Track { Title = "Legacy", Location = source });
    kindLegacyStore = new LibraryStore(Path.Combine(root, "legacy-kind.db"));
    Check(kindLegacyStore.GetTrack(legacyId)!.Kind == "FLAC audio file", "Existing empty Kind is filled from the filename without opening audio");
    var kindWordingIds = new[] { "AAC", "MP3", "Apple Lossless", "AAC / M4A", "Purchased AAC audio file", "MPEG audio file", "Some other kind" }.Select((kind, i) => kindLegacyStore.AddTrack(new Track { Title = kind, Kind = kind, Location = Path.Combine(root, $"kind-wording-{i}.m4a") })).ToArray();
    kindLegacyStore = new LibraryStore(Path.Combine(root, "legacy-kind.db"));
    var rewordedKinds = kindWordingIds.Select(id => kindLegacyStore.GetTrack(id)!.Kind).ToArray();
    Check(rewordedKinds.SequenceEqual(new[] { "AAC audio file", "MPEG audio file", "Apple Lossless audio file", "M4A audio file", "Purchased AAC audio file", "MPEG audio file", "Some other kind" }), "Existing short Kinds take iTunes' wording and everything else is left alone: " + string.Join(", ", rewordedKinds));
    var catalogAfterReword = kindLegacyStore.GetCatalogVersion(); kindLegacyStore = new LibraryStore(Path.Combine(root, "legacy-kind.db"));
    Check(kindLegacyStore.GetCatalogVersion() == catalogAfterReword, "Rewording Kinds does not mark the library changed on every launch");
    var catalogBeforePlay = kindLegacyStore.GetCatalogVersion(); kindLegacyStore.RecordPlay(legacyId);
    Check(kindLegacyStore.GetCatalogVersion() == catalogBeforePlay, "Recording a play leaves the browser cache version unchanged");
    var recatalogued = kindLegacyStore.GetTrack(legacyId)!; recatalogued.Genre = "Recatalogued"; kindLegacyStore.SaveTrack(recatalogued);
    Check(kindLegacyStore.GetCatalogVersion() > catalogBeforePlay, "Editing track metadata advances the browser cache version");
    var artworkTrack = dropStore.QueryTracks(new() { Limit = 10 }).Single(t => t.SourceLocation == dropOne);
    Check(AudioTagWriter.ReadArtwork(artworkTrack.Location)!.SequenceEqual(cover), "FLAC artwork survives managed import and can be read from the library copy");
    Check(dropUpdates.Any(x => x.Phase == "Scan") && dropUpdates.Last().Completed == 2 && File.ReadAllText(dropResult.LogPath).Contains("Unsupported file"), "Dropped imports report progress and log skipped files");
    var repeatedDrop = await dropService.ImportAsync(new[] { dropOne, dropTwo }, dropPlaylist);
    Check(repeatedDrop.Imported == 0 && repeatedDrop.Existing == 2 && repeatedDrop.AddedToPlaylist == 0 && repeatedDrop.SkippedPlaylist == 2 && dropStore.CountTracks() == 2 && dropStore.CountTracks(new() { PlaylistId = dropPlaylist }) == 2, "Repeated drops skip tracks already in the playlist");
    var insideFolder = Directory.CreateDirectory(Path.Combine(dropMedia, "Incoming", "Nested")).FullName; var insideSource = Path.Combine(insideFolder, "inside.flac"); File.Copy(dropOne, insideSource);
    var outsideBefore = File.Exists(dropOne); var tracksBeforeMove = dropStore.CountTracks();
    var movedDrop = await dropService.ImportAsync(new[] { Path.Combine(dropMedia, "Incoming") });
    var movedTrack = dropStore.QueryTracks(new()).Single(t => t.Id == dropStore.FindTrackIdByLocation(t.Location) && !dropStore.QueryTracks(new() { PlaylistId = dropPlaylist }).Any(p => p.Id == t.Id));
    Check(movedDrop.Imported == 1 && dropStore.CountTracks() == tracksBeforeMove + 1 && !File.Exists(insideSource) && !Directory.Exists(Path.Combine(dropMedia, "Incoming")) && File.Exists(movedTrack.Location) && movedTrack.SourceLocation == movedTrack.Location, "Importing from inside the managed folder moves the file and leaves no duplicate");
    Check(outsideBefore && File.Exists(dropOne), "Importing from outside the managed folder still leaves the original in place");
    var settledPath = movedTrack.Location; dropStore.RemoveTracks(new[] { movedTrack.Id });
    var settledDrop = await dropService.ImportAsync(new[] { settledPath });
    Check(settledDrop.Imported == 1 && File.Exists(settledPath) && dropStore.FindTrackIdByLocation(settledPath).HasValue, "A file already at its managed path stays there when imported");
    var moveRoot = Directory.CreateDirectory(Path.Combine(root, "move-managed")).FullName; var moveJournals = Path.Combine(root, "move-journals"); var moveStore = new LibraryStore(Path.Combine(root, "move.db"));
    Track MoveTrack(string path, string album, string source = "") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); if (!File.Exists(path)) File.WriteAllText(path, path); var id = moveStore.AddTrack(new Track { Title = "Song", Artist = "Artist", Album = album, TrackNumber = 1, Location = path, SourceLocation = source }); return moveStore.GetTrack(id)!; }
    async Task<IReadOnlyList<string>> OrganizeTracks(params Track[] items) => await ManagedOrganize.ApplyAsync(moveStore, items, new FileOrganizer().Preview(items.Select(t => new OrganizeTrack(t.Id, t.Location, t.Title, t.Artist, t.Album, t.AlbumArtist, t.TrackNumber, t.DiscNumber, t.Compilation)), moveRoot), moveRoot, moveJournals);
    var renamedAlbumSource = Path.Combine(moveRoot, "Artist", "Old Album", "01 Song.mp3"); var renamedAlbum = MoveTrack(renamedAlbumSource, "Old Album"); renamedAlbum.Album = "New Album"; moveStore.SaveTrack(renamedAlbum);
    var renamedAlbumProblems = await OrganizeTracks(renamedAlbum); var movedAlbum = moveStore.GetTrack(renamedAlbum.Id)!;
    Check(renamedAlbumProblems.Count == 0 && !File.Exists(renamedAlbumSource) && !Directory.Exists(Path.GetDirectoryName(renamedAlbumSource)) && movedAlbum.Location == Path.Combine(moveRoot, "Artist", "New Album", "01 Song.mp3") && File.Exists(movedAlbum.Location) && movedAlbum.SourceLocation == movedAlbum.Location, "Renaming an album moves its file and leaves no orphan or empty folder");
    var unmovedAgain = await OrganizeTracks(movedAlbum); Check(unmovedAgain.Count == 0 && File.Exists(movedAlbum.Location) && moveStore.GetTrack(movedAlbum.Id)!.Location == movedAlbum.Location, "Organizing a file already in place leaves it alone");
    var outsideSource = Path.Combine(root, "move-outside", "outside.mp3"); var outsideTrack = MoveTrack(outsideSource, "Outside Album"); await OrganizeTracks(outsideTrack); var outsideAfter = moveStore.GetTrack(outsideTrack.Id)!;
    Check(File.Exists(outsideSource) && outsideAfter.Location != outsideSource && File.Exists(outsideAfter.Location) && outsideAfter.SourceLocation == outsideSource, "Organizing a file from outside the folder copies it and keeps the original");
    var sharedSource = Path.Combine(moveRoot, "Loose", "shared.mp3"); var sharedOne = MoveTrack(sharedSource, "Shared One"); var sharedTwoId = moveStore.AddTrack(new Track { Title = "Other", Artist = "Artist", Album = "Shared Two", TrackNumber = 2, Location = Path.Combine(root, "move-outside", "placeholder.mp3") }); var sharedTwo = moveStore.GetTrack(sharedTwoId)!; sharedTwo.Location = sharedSource; moveStore.SaveTrack(sharedTwo);
    await OrganizeTracks(sharedOne); Check(File.Exists(sharedSource) && moveStore.GetTrack(sharedTwoId)!.Location == sharedSource, "A moved file stays while another track still uses it");
    await OrganizeTracks(moveStore.GetTrack(sharedTwoId)!); Check(!File.Exists(sharedSource) && File.Exists(moveStore.GetTrack(sharedTwoId)!.Location) && File.Exists(moveStore.GetTrack(sharedOne.Id)!.Location), "The file goes once the last track using it has moved");
    var historySource = Path.Combine(moveRoot, "History", "kept.mp3"); Directory.CreateDirectory(Path.GetDirectoryName(historySource)!); File.WriteAllText(historySource, "history"); var historyActive = Path.Combine(moveRoot, "History", "active.mp3"); var historyTrack = MoveTrack(historyActive, "History Album", historySource); await OrganizeTracks(historyTrack);
    Check(File.Exists(historySource) && !File.Exists(historyActive) && moveStore.GetTrack(historyTrack.Id)!.SourceLocation == historySource, "A track's historical source file is never removed by a move");
    await AlbumFolderChecks.RunAsync(root, Check);
    DuplicateEntryChecks.Run(root, Check);
    var renameRoot = Directory.CreateDirectory(Path.Combine(root, "rename-managed")).FullName; var renameFolder = Directory.CreateDirectory(Path.Combine(renameRoot, "Artist", "Album")).FullName; var renameJournals = Path.Combine(root, "rename-journals");
    var renameStore = new LibraryStore(Path.Combine(root, "rename.db"));
    Track RenameTrack(string file, string title, int number = 0, string? folder = null, int disc = 0) { var path = Path.Combine(folder ?? renameFolder, file); File.WriteAllText(path, file); var id = renameStore.AddTrack(new Track { Title = title, TrackNumber = number, DiscNumber = disc, Location = path }); return renameStore.GetTrack(id)!; }
    string? Retitle(Track track, string title) { var previous = track.Title; track.Title = title; return ManagedFileRename.Apply(renameStore, renameRoot, track, previous, renameJournals); }
    var numbered = RenameTrack("18 Ragtime.mp3", "Ragtime", 18); Retitle(numbered, "New Ragtime");
    Check(Path.GetFileName(numbered.Location) == "18 New Ragtime.mp3" && File.Exists(numbered.Location) && !File.Exists(Path.Combine(renameFolder, "18 Ragtime.mp3")) && renameStore.GetTrack(numbered.Id)!.Location == numbered.Location && renameStore.GetTrack(numbered.Id)!.SourceLocation == numbered.Location, "A new title renames the file, keeps its track number and updates the library");
    var numberInTitle = RenameTrack("08 Between Realities.mp3", "08 Between Realities"); Retitle(numberInTitle, "Between");
    Check(Path.GetFileName(numberInTitle.Location) == "Between.mp3", "A number that was part of the old title isn't kept as a prefix");
    var multiDisc = RenameTrack("21-41 Cirque.m4a", "Cirque", 41, disc: 21); Retitle(multiDisc, "Circus");
    Check(Path.GetFileName(multiDisc.Location) == "21-41 Circus.m4a", "A disc and track prefix stays when the title changes");
    var mismatched = RenameTrack("track7.mp3", "Something else", 7); Retitle(mismatched, "Seven");
    Check(Path.GetFileName(mismatched.Location) == "07 Seven.mp3", "A file not named after its title takes the usual number and title form");
    var special = RenameTrack("01 Special.mp3", "Special", 1); Retitle(special, "AC/DC: What? <Live> \"Now\"... ");
    Check(Path.GetFileName(special.Location) == "01 AC_DC_ What_ _Live_ _Now_.mp3" && File.Exists(special.Location), "Characters Windows doesn't allow in a file name are replaced, and trailing dots are removed");
    var reserved = RenameTrack("Reserved.mp3", "Reserved"); Retitle(reserved, "CON");
    Check(Path.GetFileName(reserved.Location) == "_CON.mp3" && File.Exists(reserved.Location), "Reserved Windows names are made safe");
    var longName = RenameTrack("Long.mp3", "Long"); Retitle(longName, new string('x', 99) + "😀" + new string('y', 80));
    var longStem = Path.GetFileNameWithoutExtension(longName.Location);
    Check(longStem.Length <= 100 && File.Exists(longName.Location) && !char.IsSurrogate(longStem[^1]) && longName.Title.Length > 100, "A long title is cut to a safe file name without splitting a character, and the title itself stays whole");
    var deepFolder = Directory.CreateDirectory(Path.Combine(renameRoot, new string('d', 60), new string('e', 60))).FullName;
    var deepTrack = RenameTrack("Deep.mp3", "Deep", folder: deepFolder); Retitle(deepTrack, new string('z', 95));
    Check(deepTrack.Location.Length <= 259 && File.Exists(deepTrack.Location), "A file name is shortened further so the whole path stays within the Windows limit");
    var taken = RenameTrack("Taken.mp3", "Taken"); var collider = RenameTrack("Other.mp3", "Other"); Retitle(collider, "Taken");
    Check(Path.GetFileName(collider.Location) == "Taken (2).mp3" && File.Exists(taken.Location), "A new title never overwrites another file");
    var caseOnly = RenameTrack("lower.mp3", "lower"); Retitle(caseOnly, "LOWER");
    Check(Directory.GetFiles(renameFolder, "LOWER.mp3").Select(Path.GetFileName).Single() == "LOWER.mp3" && caseOnly.Location.EndsWith("LOWER.mp3", StringComparison.Ordinal), "A change of capitals alone renames the file");
    var renameOutsideFolder = Directory.CreateDirectory(Path.Combine(root, "rename-outside")).FullName; var renameOutside = RenameTrack("Outside.mp3", "Outside", folder: renameOutsideFolder); Retitle(renameOutside, "Moved");
    Check(Path.GetFileName(renameOutside.Location) == "Outside.mp3" && File.Exists(renameOutside.Location), "Files outside the managed folder keep their names");
    var lockedTrack = RenameTrack("Locked.mp3", "Locked"); var lockedPath = lockedTrack.Location; string? lockedProblem;
    using (new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.Read)) lockedProblem = Retitle(lockedTrack, "Unlocked");
    Check(lockedProblem != null && lockedTrack.Location == lockedPath && File.Exists(lockedPath) && renameStore.GetTrack(lockedTrack.Id)!.Location == lockedPath, "A file in use keeps its name and the problem is reported");
    var missingDrop = Path.Combine(root, "missing-dropped.flac");
    var invalidResult = await dropService.ImportAsync(new[] { missingDrop }, dropPlaylist);
    Check(invalidResult.Failed == 1 && dropStore.CountTracks() == 3 && File.ReadAllText(invalidResult.LogPath).Contains("missing-dropped.flac"), "Dropped imports log missing paths without altering existing tracks");
    var unmanagedStore = new LibraryStore(Path.Combine(root, "unmanaged-drop.db"));
    var unmanagedService = new AudioDropImportService(unmanagedStore, Path.Combine(root, "unused-managed"), false, Path.Combine(root, "unmanaged-journals"), Path.Combine(root, "unmanaged-logs"));
    var unmanagedResult = await unmanagedService.ImportAsync(new[] { dropOne });
    Check(unmanagedResult.Imported == 1 && unmanagedStore.QueryTracks(new()).Single().Location == dropOne && !Directory.Exists(Path.Combine(root, "unused-managed")), "A library drop keeps the original location when managed files are off");
    using (var cancelledDrop = new CancellationTokenSource())
    {
        cancelledDrop.Cancel(); var stopped = await unmanagedService.ImportAsync(new[] { dropTwo }, cancellationToken: cancelledDrop.Token);
        Check(stopped.Cancelled && unmanagedStore.CountTracks() == 1, "A cancelled drop leaves existing library data intact");
    }
    var playlist = store.CreatePlaylist("Integration playlist");
    store.AddToPlaylist(playlist, new[] { imported.Id });
    var organizer = new FileOrganizer();
    var plan = organizer.Preview(new[] { new OrganizeTrack(imported.Id, imported.Location, imported.Title, imported.Artist, imported.Album, imported.AlbumArtist, imported.TrackNumber, 1) }, Path.Combine(root, "managed"));
    var locations = await organizer.ApplyAsync(plan, Path.Combine(root, "journals"));
    imported.Location = locations[imported.Id];
    store.SaveTrack(imported);
    var afterOrganize = store.QueryTracks(new TrackQuery { PlaylistId = playlist }).Single();
    Check(afterOrganize.Id == imported.Id && afterOrganize.Location == imported.Location && File.Exists(afterOrganize.Location), "Organizer database update retains playlist track identity");
    Check(afterOrganize.Location.Contains("Integration Album Artist") && afterOrganize.Location.Contains("1-02 Integration Title"), "Managed path uses album artist, disc and track number");
    Check(File.Exists(output) && Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source))) == sourceHash, "Conversion and organization preserve both source files");

    // Consolidation must enumerate the complete catalog, preserve identities, and be repeatable.
    var consolidationStore = new LibraryStore(Path.Combine(root, "consolidation.db"));
    var sources = Path.Combine(root, "consolidation-sources"); Directory.CreateDirectory(sources);
    var inputs = new List<Track>();
    for (var i = 0; i < 505; i++)
    {
        var path = Path.Combine(sources, $"{i}.mp3"); File.WriteAllText(path, $"audio {i}");
        inputs.Add(new Track { Title = i < 2 ? "Same title" : $"Track {i}", Artist = "Artist", Album = "Album", Location = path });
    }
    inputs.Add(new Track { Title = "Missing", Location = Path.Combine(sources, "missing.mp3") });
    consolidationStore.UpsertLocalTracks(inputs);
    var consolidation = new ConsolidationService(consolidationStore, Path.Combine(root, "consolidation-journals"));
    var managedRoot = Path.Combine(root, "consolidated");
    var fullPlan = consolidation.Plan(managedRoot);
    Check(fullPlan.Items.Count == 505 && fullPlan.Missing.Count == 1, "Consolidation plans beyond the visible page and reports missing files");
    var itemUpdates = new List<ConsolidationProgress>();
    var outcome = await consolidation.ApplyAsync(fullPlan, itemProgress: new InlineProgress<ConsolidationProgress>(itemUpdates.Add));
    Check(itemUpdates.Any(p => p.Completed == 505 && p.Total == 505 && p.Message.StartsWith("Consolidating")) && itemUpdates.Last().Completed == 505 && itemUpdates.Last().Message.StartsWith("Removing"), "Consolidation reports copy and original-removal progress");
    Check(outcome.Copied == 505 && outcome.RemovedOriginals == 505 && outcome.Failed == 0 && inputs.Take(505).All(t => !File.Exists(t.Location)), "Consolidation moves the entire available library and removes verified originals");
    Check(consolidationStore.QueryTracks(new TrackQuery { Limit = 1000 }).Count(t => t.Title != "Missing" && t.Location.StartsWith(managedRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(t.Location)) == 505, "Consolidation updates all catalog locations");
    var repeatPlan = consolidation.Plan(managedRoot);
    Check(repeatPlan.Items.All(i => i.AlreadyOrganized), "Repeated consolidation recognizes collision-suffixed files");
    using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
    var legacyMoveStore = new LibraryStore(Path.Combine(root, "legacy-consolidation.db"));
    var legacyMoveRoot = Path.Combine(root, "legacy-managed"); var legacyMoveSource = Path.Combine(root, "legacy-original.flac");
    File.Copy(source, legacyMoveSource);
    var legacyMoveTrack = new Track { Title = "Legacy", Artist = "Artist", Album = "Album", Location = legacyMoveSource };
    var legacyMovePlanItem = new FileOrganizer().Preview(new[] { new OrganizeTrack(1, legacyMoveSource, legacyMoveTrack.Title, legacyMoveTrack.Artist, legacyMoveTrack.Album) }, legacyMoveRoot).Single();
    Directory.CreateDirectory(Path.GetDirectoryName(legacyMovePlanItem.Destination)!); File.Copy(legacyMoveSource, legacyMovePlanItem.Destination);
    legacyMoveTrack.Location = legacyMovePlanItem.Destination; legacyMoveTrack.SourceLocation = legacyMoveSource; legacyMoveStore.AddTrack(legacyMoveTrack);
    var legacyMoveService = new ConsolidationService(legacyMoveStore, Path.Combine(root, "legacy-journals"));
    var legacyMoveResult = await legacyMoveService.ApplyAsync(legacyMoveService.Plan(legacyMoveRoot));
    Check(legacyMoveResult.RemovedOriginals == 0 && File.Exists(legacyMoveSource) && File.Exists(legacyMoveTrack.Location), "Consolidation never removes a matching historical source outside the library");
    File.WriteAllText(legacyMoveSource, "modified original");
    var changedResult = await legacyMoveService.ApplyAsync(legacyMoveService.Plan(legacyMoveRoot));
    Check(changedResult.RemovedOriginals == 0 && File.ReadAllText(legacyMoveSource) == "modified original", "Consolidation never touches a historical source even if it differs");
    File.Copy(source, legacyMoveSource, true);
    using (var connection = new SqliteConnection($"Data Source={Path.Combine(root, "legacy-consolidation.db")}"))
    {
        connection.Open();
        connection.CreateCollation("WBTUNES_NOCASE", (a, b) => System.Globalization.CultureInfo.InvariantCulture.CompareInfo.Compare(a, b, System.Globalization.CompareOptions.IgnoreCase));
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO tracks(library_id,persistent_id,title,location) VALUES('test','shared-original','Shared',$location)";
        command.Parameters.AddWithValue("$location", legacyMoveSource); command.ExecuteNonQuery();
    }
    var oneLegacyItem = legacyMoveService.Plan(legacyMoveRoot).Items.Single(x => x.TrackId == legacyMoveTrack.Id || x.AlreadyOrganized);
    var sharedOutcome = await legacyMoveService.ApplyAsync(new ConsolidationPlan(new[] { oneLegacyItem }, Array.Empty<string>()));
    Check(sharedOutcome.RemovedOriginals == 0 && File.Exists(legacyMoveSource), "Consolidation keeps a historical source used by another track");
    var activeLocal = Path.Combine(root, "active-local.flac"); var unrelatedHistory = Path.Combine(root, "historical-share-copy.flac");
    File.Copy(source, activeLocal); File.Copy(source, unrelatedHistory);
    var historyStore = new LibraryStore(Path.Combine(root, "history-safety.db"));
    historyStore.AddTrack(new Track { Title = "Local", Artist = "Artist", Album = "Album", Location = activeLocal, SourceLocation = unrelatedHistory });
    var historyService = new ConsolidationService(historyStore, Path.Combine(root, "history-journals"));
    var historyResult = await historyService.ApplyAsync(historyService.Plan(Path.Combine(root, "history-managed")));
    Check(historyResult.RemovedOriginals == 1 && !File.Exists(activeLocal) && File.Exists(unrelatedHistory), "Moving a local library file never deletes its matching historical network-source copy");
    var cancelledResult = await consolidation.ApplyAsync(repeatPlan, cancellationToken: cancelled.Token);
    Check(cancelledResult.Cancelled && cancelledResult.Copied == 0, "Cancelled consolidation leaves completed library locations intact");

    var partialStore = new LibraryStore(Path.Combine(root, "partial-consolidation.db"));
    var partialPaths = Enumerable.Range(0, 3).Select(i => Path.Combine(sources, $"partial-{i}.mp3")).ToArray();
    foreach (var path in partialPaths) File.WriteAllText(path, path);
    partialStore.UpsertLocalTracks(partialPaths.Select((path, i) => new Track { Title = $"Partial {i}", Artist = "Artist", Album = "Album", Location = path }));
    var partialService = new ConsolidationService(partialStore, Path.Combine(root, "partial-journals"));
    var partialPlan = partialService.Plan(Path.Combine(root, "partial-managed"));
    using var stopAfterFirst = new CancellationTokenSource();
    var progressCalls = 0;
    var partialResult = await partialService.ApplyAsync(partialPlan, new InlineProgress<string>(_ => { if (++progressCalls == 2) stopAfterFirst.Cancel(); }), stopAfterFirst.Token);
    Check(partialResult.Cancelled && partialResult.Copied == 1 && partialStore.QueryTracks(new TrackQuery()).Count(t => t.Location.Contains("partial-managed")) == 1, "Mid-operation cancellation retains the completed catalog update");
    var remainingPlan = partialService.Plan(Path.Combine(root, "partial-managed"));
    File.Delete(remainingPlan.Items.First(i => !i.AlreadyOrganized).Source);
    var failureResult = await partialService.ApplyAsync(remainingPlan);
    Check(failureResult.Failed == 1 && failureResult.Copied == 1 && failureResult.AlreadyOrganized == 1, "A missing source after preview is reported while other files finish");

    var legacyRoot = Path.Combine(root, "legacy-data");
    var newRoot = Path.Combine(root, "music", "WBTunes");
    var legacyStore = new LibraryStore(Path.Combine(legacyRoot, "library.db"));
    var legacyTrack = new Track { Title = "Migration track", Location = source };
    legacyStore.AddTrack(legacyTrack);
    File.WriteAllText(Path.Combine(legacyRoot, "settings.json"), "{\"LibraryName\":\"Existing library\"}");
    Directory.CreateDirectory(Path.Combine(legacyRoot, "journals"));
    File.WriteAllText(Path.Combine(legacyRoot, "journals", "existing.jsonl"), "journal");
    using (var live = new SqliteConnection($"Data Source={Path.Combine(legacyRoot, "library.db")};Pooling=False"))
    {
        live.Open();
        live.CreateCollation("WBTUNES_NOCASE", (a, b) => System.Globalization.CultureInfo.InvariantCulture.CompareInfo.Compare(a, b, System.Globalization.CompareOptions.IgnoreCase));
        using var write = live.CreateCommand(); write.CommandText = "UPDATE tracks SET title='WAL committed'"; write.ExecuteNonQuery();
        Check(LibraryDataMigration.MigrateIfNeeded(legacyRoot, newRoot), "Existing library migrates to the Music folder");
        var migrated = new LibraryStore(Path.Combine(newRoot, "library.db"));
        Check(migrated.QueryTracks(new TrackQuery()).Single().Title == "WAL committed" && File.Exists(Path.Combine(legacyRoot, "library.db")), "SQLite backup includes committed WAL data and retains original database");
        Check(LibraryDataMigration.CleanupBlockReason(legacyRoot, newRoot, migrated) == null, "Unchanged migrated data with no old-folder audio references is eligible for cleanup");
        var legacyAudio = Path.Combine(legacyRoot, "audio.mp3"); File.WriteAllText(legacyAudio, "audio");
        Check(LibraryDataMigration.CleanupBlockReason(legacyRoot, newRoot, migrated) != null, "Changed old library files block cleanup");
        File.Delete(legacyAudio);
        var trackReferencingOldFolder = migrated.QueryTracks(new TrackQuery()).Single();
        trackReferencingOldFolder.SourceLocation = Path.Combine(legacyRoot, "original.mp3");
        migrated.SaveTrack(trackReferencingOldFolder);
        Check(LibraryDataMigration.CleanupBlockReason(legacyRoot, newRoot, migrated) != null, "Old-folder source references block cleanup");

    }
    Check(File.ReadAllText(Path.Combine(newRoot, "settings.json")).Contains("Existing library") && File.Exists(Path.Combine(newRoot, "journals", "existing.jsonl")), "Migration retains preferences and journals");
    Check(!LibraryDataMigration.MigrateIfNeeded(legacyRoot, newRoot), "Migration does not overwrite an existing destination library");
    var conflictRoot = Path.Combine(root, "migration-conflict"); Directory.CreateDirectory(conflictRoot);
    File.WriteAllText(Path.Combine(conflictRoot, "settings.json"), "different settings");
    try { LibraryDataMigration.MigrateIfNeeded(legacyRoot, conflictRoot); throw new Exception("Conflicting settings were overwritten"); }
    catch (IOException) { Check(!File.Exists(Path.Combine(conflictRoot, "library.db")) && File.ReadAllText(Path.Combine(conflictRoot, "settings.json")) == "different settings", "Migration stops without overwriting conflicting files or creating an empty library"); }

    AudioTagWriter.WriteLyrics(imported.Location, "First line\nSecond line");
    Check(AudioTagWriter.ReadLyrics(imported.Location) == "First line\nSecond line", "Lyrics round-trip through the audio file tag");
    var totalTrack = store.GetTrack(imported.Id)!;
    totalTrack.TrackCount = 12; totalTrack.DiscCount = 3;
    var editTags = new AudioTagMetadata(totalTrack.Title, totalTrack.Artist, totalTrack.AlbumArtist, totalTrack.Album, totalTrack.Genre, totalTrack.Composer, totalTrack.Grouping, totalTrack.TrackNumber, totalTrack.DiscNumber, totalTrack.Year, totalTrack.Comments, totalTrack.Compilation, totalTrack.SortTitle, totalTrack.SortArtist, totalTrack.SortAlbum, totalTrack.SortAlbumArtist, totalTrack.SortComposer, totalTrack.TrackCount, totalTrack.DiscCount);
    AudioTagWriter.WriteMetadata(totalTrack.Location, editTags, new HashSet<string> { "TrackCount", "DiscCount" });
    store.SaveTrack(totalTrack);
    using (var tagged = TagLib.File.Create(totalTrack.Location)) Check(tagged.Tag.TrackCount == 12 && tagged.Tag.DiscCount == 3, "Track and disc totals persist in audio tags");
    var savedTotals = store.GetTrack(totalTrack.Id)!;
    Check(savedTotals.TrackCount == 12 && savedTotals.DiscCount == 3, "Track and disc totals persist in library catalog");

    var importFixture = Path.Combine(root, "progress-import.xml");
    var xmlBuilder = new System.Text.StringBuilder("<plist version=\"1.0\"><dict><key>Library Persistent ID</key><string>PROGRESS</string><key>Tracks</key><dict>");
    for (var i = 1; i <= 1100; i++) xmlBuilder.Append($"<key>{i}</key><dict><key>Persistent ID</key><string>{i}</string><key>Name</key><string>Song {i}</string></dict>");
    xmlBuilder.Append("</dict><key>Playlists</key><array/></dict></plist>"); File.WriteAllText(importFixture, xmlBuilder.ToString());
    var progressStore = new LibraryStore(Path.Combine(root, "progress-import.db"));
    var importUpdates = new List<ImportProgress>();
    progressStore.ImportXml(importFixture, new InlineProgress<ImportProgress>(importUpdates.Add));
    Check(importUpdates.Any(p => p.BytesRead > 0 && p.TotalBytes > 0 && p.BytesRead <= p.TotalBytes), "XML import reports read progress against the source file size");

    var xmlStore = new LibraryStore(Path.Combine(root, "xml-catalog.db"));
    var xmlA = new Track { Title = "A & café", Artist = "Artist", Album = "Album", Location = source, TrackNumber = 2, TrackCount = 9, DiscNumber = 1, DiscCount = 2, BitRateKbps = 192, SampleRate = 44100 };
    var xmlB = new Track { Title = "B", Artist = "Artist", Album = "Album", Location = Path.Combine(root, "other # café.mp3"), BitRateKbps = 320, SampleRate = 48000 };
    File.WriteAllText(xmlB.Location, "other test audio");
    xmlA.Id = xmlStore.AddTrack(xmlA); xmlB.Id = xmlStore.AddTrack(xmlB);
    var folderId = xmlStore.CreateFolder("Folder");
    var folderPid = xmlStore.GetPlaylists().Single(p => p.Id == folderId).PersistentId;
    var regularId = xmlStore.CreatePlaylist("Ordered", folderPid);
    xmlStore.AddToPlaylist(regularId, new[] { xmlB.Id, xmlA.Id, xmlB.Id });
    xmlStore.CreateSmartPlaylist("Dynamic", new TrackQuery { RuleArtist = "Artist" });
    xmlStore.CreateSmartPlaylist("Played twice", new TrackQuery { MinimumPlayCount = 2 });
    var xmlPath = Path.Combine(root, "WBTunes Library.xml");
    using (var monitor = new LibraryChangeMonitor(xmlStore.DatabasePath))
    {
        var initial = monitor.Version;
        xmlStore.RecordPlay(xmlA.Id);
        Check(monitor.Version != initial, "Change monitor sees committed writes from another connection");
    }
    xmlStore.ExportXml(xmlPath);
    var document = System.Xml.Linq.XDocument.Load(xmlPath);
    static string PlistValue(System.Xml.Linq.XElement dict, string key)
    {
        var element = dict.Elements().First(x => x.Name.LocalName == "key" && x.Value == key);
        return element.ElementsAfterSelf().First().Value;
    }
    var trackDict = document.Descendants("key").First(x => x.Value == "Tracks").ElementsAfterSelf().First();
    var trackExportIds = trackDict.Elements("dict").Select(x => PlistValue(x, "Persistent ID")).ToArray();
    var playlistArray = document.Descendants("key").First(x => x.Value == "Playlists").ElementsAfterSelf().First();
    var playlistDicts = playlistArray.Elements("dict").ToArray();
    var playlistExportIds = playlistDicts.Select(x => PlistValue(x, "Playlist Persistent ID")).ToArray();
    Check(trackExportIds.All(x => System.Text.RegularExpressions.Regex.IsMatch(x, "^[0-9A-F]{16}$")) && trackExportIds.Distinct().Count() == trackExportIds.Length, "Track exports have unique phone-compatible IDs");
    Check(playlistExportIds.All(x => System.Text.RegularExpressions.Regex.IsMatch(x, "^[0-9A-F]{16}$")) && playlistExportIds.Distinct().Count() == playlistExportIds.Length, "Playlist exports have unique phone-compatible IDs");
    Check(!trackExportIds.Intersect(playlistExportIds).Any(), "Track and playlist export IDs do not collide");
    var exportedFolder = playlistDicts.Single(x => PlistValue(x, "Name") == "Folder");
    var exportedChild = playlistDicts.Single(x => PlistValue(x, "Name") == "Ordered");
    Check(PlistValue(exportedChild, "Parent Persistent ID") == PlistValue(exportedFolder, "Playlist Persistent ID"), "Folder parent uses the persistent export mapping");
    var exportedDynamic = playlistDicts.Single(x => PlistValue(x, "Name") == "Dynamic");
    var dynamicItems = exportedDynamic.Elements().First(x => x.Name.LocalName == "key" && x.Value == "Playlist Items").ElementsAfterSelf().First().Elements("dict").Select(x => long.Parse(PlistValue(x, "Track ID"))).ToArray();
    Check(dynamicItems.SequenceEqual(xmlStore.QueryTracks(new TrackQuery { RuleArtist = "Artist" }).Select(t => t.Id)), "Smart playlist exports keep the library's sort order");
    var libraryId = PlistValue(document.Root!.Element("dict")!, "Library Persistent ID");
    var eventTrack = trackDict.Elements("dict").Single(x => PlistValue(x, "Name") == "A & café");
    var listening = new RadioStudioEvent("device-1", "event-1", libraryId, PlistValue(eventTrack, "Persistent ID"), "completed_play", "2026-01-01T12:00:00Z");
    var firstReceipt = xmlStore.ApplyRadioStudioEvent(xmlPath, listening);
    Check(firstReceipt == xmlStore.ApplyRadioStudioEvent(xmlPath, listening) && xmlStore.QueryTracks(new TrackQuery { Search = "A & café" }).Single().PlayCount == 2, "RadioStudio event retry returns the same receipt without incrementing twice");
    try { xmlStore.ApplyRadioStudioEvent(xmlPath, listening with { Kind = "skip" }); throw new Exception("Conflicting event accepted"); }
    catch (InvalidDataException) { Check(true, "RadioStudio rejects conflicting event IDs"); }
    try { xmlStore.ApplyRadioStudioEvent(Path.Combine(root, "unregistered.xml"), listening); throw new Exception("Unregistered XML accepted"); }
    catch (InvalidDataException) { Check(true, "RadioStudio rejects an unregistered XML path"); }
    var skip = listening with { EventId = "event-2", Kind = "skip", OccurredAt = "2025-01-01T12:00:00Z" };
    await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => xmlStore.ApplyRadioStudioEvent(xmlPath, skip))));
    var afterEvents = xmlStore.QueryTracks(new TrackQuery { Search = "A & café" }).Single();
    Check(afterEvents.SkipCount == 1 && afterEvents.PlayCount == 2, "Concurrent retries commit one skip and preserve play counts");
    Check(afterEvents.LastPlayed > new DateTime(2025, 1, 1), "An older listening event cannot move last played backwards");
    var interrupted = listening with { EventId = "event-3", Kind = "skip" };
    using (var lockedXml = new FileStream(xmlPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
    {
        xmlStore.ApplyRadioStudioEvent(xmlPath, interrupted);
        try { xmlStore.ExportXml(xmlPath); throw new Exception("Locked XML was unexpectedly replaced"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Check(true, "A committed receipt survives an interrupted XML publication"); }
    }
    xmlStore.ApplyRadioStudioEvent(xmlPath, interrupted);
    Check(xmlStore.QueryTracks(new TrackQuery { Search = "A & café" }).Single().SkipCount == 2, "Retry after publication failure does not apply the event twice");
    var unplayed = listening with { EventId = "event-4", Kind = "unmark_play", OccurredAt = "2026-01-02T12:00:00Z" };
    xmlStore.ApplyRadioStudioEvent(xmlPath, unplayed); xmlStore.ApplyRadioStudioEvent(xmlPath, unplayed);
    var afterUnplayed = xmlStore.QueryTracks(new TrackQuery { Search = "A & café" }).Single();
    Check(afterUnplayed.PlayCount == 1 && afterUnplayed.SkipCount == 2, "Marking a track unplayed withdraws one play once, even when retried");
    xmlStore.ApplyRadioStudioEvent(xmlPath, listening with { EventId = "event-5", OccurredAt = "2026-01-02T12:00:01Z" });
    var rootKeys = document.Root!.Element("dict")!.Elements().Where(e => e.Name.LocalName == "key").Select(e => e.Value).ToArray();
    Check(rootKeys.Contains("Tracks") && rootKeys.Contains("Playlists") && rootKeys.Contains("Library Persistent ID"), "XML export is an iTunes-style property list");
    var copy = new LibraryStore(Path.Combine(root, "xml-roundtrip.db"));
    var xmlImported = copy.ImportXml(xmlPath);
    var importedOrdered = copy.GetPlaylists().Single(p => p.Name == "Ordered");
    var importedItems = copy.QueryTracks(new TrackQuery { PlaylistId = importedOrdered.Id, SortBy = "PlaylistOrder", Limit = 100 });
    Check(xmlImported.Tracks == 2 && importedItems.Select(t => t.Title).SequenceEqual(new[] { "B", "A & café", "B" }), "Export imports with track metadata and repeated playlist order intact");
    Check(copy.GetPlaylists().Any(p => p.IsFolder && p.Name == "Folder") && copy.GetPlaylists().Any(p => p.Name == "Dynamic" && p.Count == 2), "Export includes folders and evaluated smart-playlist membership");
    Check(copy.QueryTracks(new TrackQuery { Search = "A & café" }).Single().TrackCount == 9 && copy.QueryTracks(new TrackQuery { Search = "A & café" }).Single().PlayCount == 1, "Export retains totals and play counts");
    var roundtripAudio = copy.QueryTracks(new TrackQuery { Search = "A & café" }).Single();
    Check(roundtripAudio.BitRateKbps == 192 && roundtripAudio.SampleRate == 44100, "Bitrate and sample rate survive XML export and import");
    Check(copy.QueryTracks(new TrackQuery { SortBy = "BitRate", Limit = 10 }).Select(t => t.BitRateKbps).SequenceEqual(new[] { 192, 320 }), "Bitrate sorts numerically");
    Check(copy.QueryTracks(new TrackQuery { SortBy = "SampleRate", Desc = true, Limit = 10 }).Select(t => t.SampleRate).SequenceEqual(new[] { 48000, 44100 }), "Sample rate sorts numerically");
    var highBitrate = xmlStore.CreateSmartPlaylist("High bitrate", new TrackQuery { RuleGroup = new SmartRuleGroup { Rules = new() { new SmartRule { Field = "BitRate", Operator = "atLeast", Value = "256" } } } });
    Check(xmlStore.QueryTracks(new TrackQuery { PlaylistId = highBitrate }).Single().BitRateKbps == 320, "Smart playlists evaluate the retained bitrate for locally imported tracks");
    var foreignXml = Path.Combine(root, "foreign.xml"); File.WriteAllText(foreignXml, "<plist><dict><key>other</key><string>keep</string></dict></plist>");
    try { xmlStore.ExportXml(foreignXml); throw new Exception("Foreign XML was overwritten"); }
    catch (IOException) { Check(File.ReadAllText(foreignXml).Contains("keep"), "Publisher refuses to overwrite an unrelated XML file"); }
    xmlStore.ExportXml(xmlPath);
    var reexport = System.Xml.Linq.XDocument.Load(xmlPath);
    var reexportTracks = reexport.Descendants("key").First(x => x.Value == "Tracks").ElementsAfterSelf().First();
    Check(trackExportIds.SequenceEqual(reexportTracks.Elements("dict").Select(x => PlistValue(x, "Persistent ID"))), "Track export IDs remain stable across exports");
    var reexportPlaylists = reexport.Descendants("key").First(x => x.Value == "Playlists").ElementsAfterSelf().First();
    var playedTwice = reexportPlaylists.Elements("dict").Single(x => PlistValue(x,"Name") == "Played twice");
    var playedItems = playedTwice.Elements("key").Single(x => x.Value == "Playlist Items").ElementsAfterSelf().First();
    Check(playedItems.Elements("dict").Count() == 1, "A committed listening event changes the next evaluated smart-playlist export");
    using (var monitor = new LibraryChangeMonitor(xmlStore.DatabasePath))
    {
        var version = monitor.Version;
        xmlStore.ExportXml(xmlPath);
        Check(monitor.Version == version, "Exporting an unchanged registration does not trigger another background export");
    }
    var timingStore = new LibraryStore(Path.Combine(root, "relative-timing.db"));
    var boundary = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    timingStore.AddTrack(new Track { Title = "Boundary", Location = Path.Combine(root, "boundary.mp3"), DateAdded = boundary.AddSeconds(-60) });
    timingStore.CreateSmartPlaylist("Recent", new TrackQuery { RuleGroup = new SmartRuleGroup { Rules = new() { new SmartRule { Field = "DateAdded", Operator = "withinLast", Value = "60" } } } });
    Check(timingStore.RelativeSmartRulesMayHaveChanged(boundary.AddSeconds(-1), boundary.AddSeconds(1)), "A relative smart-rule date boundary requires a fresh export");
    Check(!timingStore.RelativeSmartRulesMayHaveChanged(boundary.AddSeconds(2), boundary.AddSeconds(3)), "No relative smart-rule boundary permits reuse of the export");
    var beforeXml = File.ReadAllBytes(xmlPath);
    using var stoppedExport = new CancellationTokenSource(); stoppedExport.Cancel();
    try { xmlStore.ExportXml(xmlPath, stoppedExport.Token); throw new Exception("Cancelled export unexpectedly succeeded"); }
    catch (OperationCanceledException) { Check(beforeXml.SequenceEqual(File.ReadAllBytes(xmlPath)), "Cancelled export leaves the previous XML intact"); }
    try { xmlStore.ImportXml(xmlPath); throw new Exception("Self-import unexpectedly succeeded"); }
    catch (InvalidDataException) { Check(xmlStore.CountTracks() == 2, "Self-import is rejected without duplicating tracks"); }

    if (args.Contains("--playback"))
    {
        using var player = new AudioPlayer { Volume = 0 };
        var completions = new ConcurrentQueue<PlaybackCompletedEventArgs>();
        var completionSignal = new SemaphoreSlim(0);
        player.PlaybackCompleted += (_, completion) => { completions.Enqueue(completion); completionSignal.Release(); };
        var firstId = await player.PlayIdentifiedAsync(imported.Location);
        await completionSignal.WaitAsync(TimeSpan.FromSeconds(10));
        Check(completions.TryDequeue(out var first) && first.PlaybackId == firstId && first.SourcePath == imported.Location, "Playback completion carries immutable source and request identity");
        Check(first!.ShouldCountPlay && first.PlayedDuration.TotalSeconds >= .6, "A fully heard natural completion qualifies as a play");
        Check(player.CurrentPlaybackId == firstId, "Natural end retains playback identity for dispatcher checks");
        var longSource = Path.Combine(root, "long.wav");
        await Generate(longSource, 4);
        var secondTrack = new Track { Title = "Other track", Location = longSource, DurationMs = 4000 };
        secondTrack.Id = store.AddTrack(secondTrack);
        var secondId = await player.PlayIdentifiedAsync(longSource);
        // Simulate processing a delayed completion after the UI has already selected another track.
        var playbackTracks = new Dictionary<long, long> { [firstId] = imported.Id, [secondId] = secondTrack.Id };
        if (first.ShouldCountPlay)
            store.RecordPlay(playbackTracks[first.PlaybackId]);
        Check(store.QueryTracks(new()).Single(t => t.Id == imported.Id).PlayCount == 1 && store.QueryTracks(new()).Single(t => t.Id == secondTrack.Id).PlayCount == 0, "Delayed completion increments the original track rather than the new selection");
        Check(player.CurrentPlaybackId != first.PlaybackId, "A delayed old completion cannot advance the new queue selection");
        player.Pause();
        player.Seek(TimeSpan.FromSeconds(3.98));
        var limit = Stopwatch.StartNew();
        while (player.Position.TotalSeconds < 3 && limit.Elapsed < TimeSpan.FromSeconds(5))
            await Task.Delay(20);
        Check(player.CurrentPlaybackId == secondId && !player.IsPlaying && player.Position.TotalSeconds > 3, "Paused seek preserves playback identity and stays paused");
        player.Resume();
        Check(await completionSignal.WaitAsync(TimeSpan.FromSeconds(10)), "Seeking near the end still finishes the queue item");
        Check(completions.TryDequeue(out var scrubbed) && scrubbed.PlaybackId == secondId && scrubbed.ShouldCountPlay, "Scrubbing to the end and letting it finish counts as a play");
        await player.PlayAsync(longSource);
        player.Stop();
        await Task.Delay(600);
        Check(player.CurrentPlaybackId == 0 && completions.IsEmpty, "Manual stop invalidates identity and emits no completion");
        var rapidFirst = player.PlayIdentifiedAsync(longSource, knownDuration: TimeSpan.FromSeconds(4));
        var rapidSecond = player.PlayIdentifiedAsync(longSource, knownDuration: TimeSpan.FromSeconds(4));
        var rapidIds = await Task.WhenAll(rapidFirst, rapidSecond);
        Check(rapidIds[0] == 0 && rapidIds[1] != 0 && player.CurrentPlaybackId == rapidIds[1], "A newer playback request supersedes an in-flight startup");
        player.Pause();
        player.Seek(TimeSpan.FromSeconds(0.5));
        player.Seek(TimeSpan.FromSeconds(1.5));
        player.Seek(TimeSpan.FromSeconds(2.5));
        player.Resume();
        var seekLimit = Stopwatch.StartNew();
        while (!player.IsPlaying && seekLimit.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(20);
        Check(player.IsPlaying && player.Position.TotalSeconds >= 2.4 && player.CurrentPlaybackId == rapidIds[1], "Rapid seeks use the latest position and honor resume during decoder startup");
        player.Stop(); await Task.Delay(500);
        var invalid = Path.Combine(root, "invalid.mp3");
        await File.WriteAllTextAsync(invalid, "This is not audio");
        try
        {
            await player.PlayAsync(invalid);
            throw new Exception("Invalid audio was accepted");
        }
        catch (IOException) { Check(completions.IsEmpty && player.CurrentPlaybackId == 0, "Decoder failure cannot emit a counted completion or retain a stale identity"); }
    }
    await DlnaChecks.RunAsync(root, Check, Generate);
    Console.WriteLine($"{count} integration checks passed.");
}
finally
{
    SqliteConnection.ClearAllPools();
    Directory.Delete(root, recursive: true);
}

sealed class InlineProgress<T>(Action<T> action) : IProgress<T> { public void Report(T value) => action(value); }
