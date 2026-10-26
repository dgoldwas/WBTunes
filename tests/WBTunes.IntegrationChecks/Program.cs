using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using WBTunes.Audio;
using WBTunes.Core;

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
    var source = Path.Combine(root, "original.flac");
    await Generate(source, 1.2);
    var sourceHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source)));
    var output = await new ConversionService().ConvertAsync(source, Path.Combine(root, "converted"), "alac");
    var metadata = await AudioMetadata.ReadAsync(output);
    var track = new Track { Title = metadata.Title, Artist = metadata.Artist, Album = metadata.Album, AlbumArtist = metadata.AlbumArtist, TrackNumber = metadata.TrackNumber, Location = output, DurationMs = metadata.DurationMs };
    track.Id = store.AddTrack(track);
    var imported = store.QueryTracks(new()).Single();
    Check(imported.Title == "Integration Title" && imported.Artist == "Integration Artist" && imported.TrackNumber == 2, "Converted audio imports into database with metadata");
    Check(imported.DurationMs == metadata.DurationMs && imported.Location == output, "Converted duration and file location persist");
    Check(store.AddTrack(track) == imported.Id && store.CountTracks() == 1, "Re-adding the same converted file preserves track identity");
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
    var outcome = await consolidation.ApplyAsync(fullPlan);
    Check(outcome.Copied == 505 && outcome.Failed == 0 && inputs.Take(505).All(t => File.Exists(t.Location)), "Consolidation copies the entire available library and keeps originals");
    Check(consolidationStore.QueryTracks(new TrackQuery { Limit = 1000 }).Count(t => t.Title != "Missing" && t.Location.StartsWith(managedRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(t.Location)) == 505, "Consolidation updates all catalog locations");
    var repeatPlan = consolidation.Plan(managedRoot);
    Check(repeatPlan.Items.All(i => i.AlreadyOrganized), "Repeated consolidation recognizes collision-suffixed files");
    using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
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
        Check(completions.TryDequeue(out var skipped) && skipped.PlaybackId == secondId && !skipped.ShouldCountPlay, "Seeking directly to the end does not qualify as a completed play");
        Check(store.QueryTracks(new()).Single(t => t.Id == secondTrack.Id).PlayCount == 0, "Skipped seek never adds to play history");
        await player.PlayAsync(longSource);
        player.Stop();
        await Task.Delay(600);
        Check(player.CurrentPlaybackId == 0 && completions.IsEmpty, "Manual stop invalidates identity and emits no completion");
        var invalid = Path.Combine(root, "invalid.mp3");
        await File.WriteAllTextAsync(invalid, "This is not audio");
        try
        {
            await player.PlayAsync(invalid);
            throw new Exception("Invalid audio was accepted");
        }
        catch (IOException) { Check(completions.IsEmpty && player.CurrentPlaybackId == 0, "Decoder failure cannot emit a counted completion or retain a stale identity"); }
    }
    Console.WriteLine($"{count} integration checks passed.");
}
finally
{
    SqliteConnection.ClearAllPools();
    Directory.Delete(root, recursive: true);
}

sealed class InlineProgress<T>(Action<T> action) : IProgress<T> { public void Report(T value) => action(value); }
