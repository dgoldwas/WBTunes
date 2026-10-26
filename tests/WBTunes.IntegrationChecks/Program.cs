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
