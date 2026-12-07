using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using WBTunes.Audio;
using WBTunes.Core;

internal static class IngestCommand
{
    internal const string Usage = "WBTunes.Cli ingest FOLDER --format mp3|aac|flac|alac|wav|aiff [--data FOLDER] [--media-root FOLDER] [--options JSON_FILE] [--workers N]";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions OptionsJson = new(Json) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private static readonly HashSet<string> OptionNames = new(StringComparer.Ordinal)
    {
        "--format", "--data", "--media-root", "--options", "--workers"
    };

    internal static async Task<int> RunAsync(string[] args)
    {
        if (args is ["--help" or "-h"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            return await IngestAsync(args, stop.Token);
        }
        catch (ArgumentException ex)
        {
            WriteResult(new { status = "invalid_arguments", error = ex.Message });
            Console.Error.WriteLine(Usage);
            return 2;
        }
        catch (Exception ex)
        {
            WriteResult(new { status = "failed", error = ex.Message });
            return 1;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static async Task<int> IngestAsync(string[] args, CancellationToken token)
    {
        if (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException("An input folder is required.");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i += 2)
        {
            if (!OptionNames.Contains(args[i]) || i + 1 == args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(args[i + 1]) || !values.TryAdd(args[i], args[i + 1]))
                throw new ArgumentException($"Unknown, repeated, or missing value for option {args[i]}.");
        }
        var format = values.GetValueOrDefault("--format")?.ToLowerInvariant();
        if (format is null || !ConversionService.Formats.Contains(format))
            throw new ArgumentException("Choose an output format with --format.");
        var workers = Math.Min(4, ConversionService.DefaultParallelism);
        if (values.TryGetValue("--workers", out var workerCount) &&
            (!int.TryParse(workerCount, NumberStyles.None, CultureInfo.InvariantCulture, out workers) || workers < 1 || workers > Environment.ProcessorCount))
            throw new ArgumentException($"Choose a worker count from 1 to {Environment.ProcessorCount}.");
        var options = new ConversionOptions();
        if (values.TryGetValue("--options", out var optionsFile))
        {
            try
            {
                options = JsonSerializer.Deserialize<ConversionOptions>(File.ReadAllText(optionsFile), OptionsJson)
                    ?? throw new ArgumentException("Conversion options must be a JSON object.");
            }
            catch (JsonException ex) { throw new ArgumentException($"Invalid conversion options: {ex.Message}", ex); }
        }
        ConversionService.ValidateOptions(format, options);

        var input = Path.GetFullPath(args[0]);
        if (!Directory.Exists(input)) throw new ArgumentException($"Input folder not found: {input}");
        var data = Path.GetFullPath(values.GetValueOrDefault("--data") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "WBTunes"));
        var database = Path.Combine(data, "library.db");
        if (!File.Exists(database))
            throw new FileNotFoundException($"Initialize a library in WBTunes first, or point --data at an existing WBTunes data folder. Expected {database}.");
        var settingsPath = Path.Combine(data, "settings.json");
        var configuredRoot = values.GetValueOrDefault("--media-root");
        if (configuredRoot is null && File.Exists(settingsPath))
            configuredRoot = JsonSerializer.Deserialize<MediaSettings>(File.ReadAllText(settingsPath), Json)?.MediaRoot;
        var media = Path.TrimEndingDirectorySeparator(Path.GetFullPath(
            string.IsNullOrWhiteSpace(configuredRoot) ? Path.Combine(data, "Media") : configuredRoot));
        if (ContainsPath(input, media) || ContainsPath(media, input))
            throw new ArgumentException("Use an input folder separate from the managed media folder so subsequent runs only scan source files.");

        _ = MediaTools.Resolve("ffprobe");
        _ = MediaTools.Resolve("ffmpeg");
        // Serialize CLI batches for this database, including the copy and encode work outside SQLite.
        using var batchLock = new FileStream(Path.Combine(data, "ingest.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var store = new LibraryStore(database);
        var journals = Path.Combine(data, "journals");
        var logs = Path.Combine(data, "Import Logs");
        var inputs = new Dictionary<long, string>();
        var importer = new AudioDropImportService(store, media, true, journals, logs);
        var import = await importer.ImportAsync(new[] { input }, progress: new ImportProgress(), cancellationToken: token,
            onTrack: (path, id) => inputs.TryAdd(id, path));

        var outputLog = Path.Combine(logs, $"ingest-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.jsonl");
        using var log = new StreamWriter(outputLog) { AutoFlush = true };
        var converter = new ManagedConversionService(store, media, journals);
        var organizer = new FileOrganizer();
        var tracks = new List<(Track Track, string SourcePath)>();
        var converted = 0;
        var reused = 0;
        var organizationFailed = 0;
        var conversionFailed = 0;
        var processed = 0;
        var canceled = import.Cancelled;
        try
        {
            foreach (var (id, sourcePath) in inputs)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var track = store.GetTrack(id) ?? throw new IOException("The imported track is no longer in the library.");
                    var source = File.Exists(track.Location) ? track.Location : sourcePath;
                    var plan = organizer.Preview(new[] { new OrganizeTrack(id, source, track.Title, track.Artist,
                        track.Album, track.AlbumArtist, track.TrackNumber, track.DiscNumber, track.Compilation) }, media);
                    if (!plan[0].AlreadyOrganized)
                        await organizer.ApplyAsync(plan, journals, token);
                    var location = plan[0].Destination;
                    if (!string.Equals(location, track.Location, StringComparison.OrdinalIgnoreCase) &&
                        !store.TryUpdateTrackLocation(id, track.Location, location))
                        throw new IOException("The track location changed during organization. Run the batch again.");
                    track.Location = location;
                    tracks.Add((track, sourcePath));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Record(new { status = "failed", stage = "organize", sourceTrackId = id, sourcePath, error = ex.Message });
                    organizationFailed++;
                }
            }

            await Parallel.ForEachAsync(tracks,
                new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = token },
                async (entry, ct) =>
                {
                    var (track, sourcePath) = entry;
                    var id = track.Id;
                    try
                    {
                        var file = new FileInfo(track.Location);
                        var fingerprint = JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            track.Id, track.PersistentId, file.Length, file.LastWriteTimeUtc, media = media.ToUpperInvariant(), format, options
                        }, Json);
                        var key = "batch_conversion:" + Convert.ToHexString(SHA256.HashData(fingerprint));
                        var receipt = store.GetSetting(key)?.Split(':', 2);
                        if (receipt is [var rowId, var persistentId] &&
                            long.TryParse(rowId, NumberStyles.None, CultureInfo.InvariantCulture, out var outputId) &&
                            store.GetTrack(outputId) is { } prior && prior.PersistentId == persistentId && File.Exists(prior.Location))
                        {
                            Record(new { status = "already_converted", sourceTrackId = id, sourcePath, trackId = outputId, location = prior.Location });
                            Interlocked.Increment(ref reused);
                            return;
                        }

                        var result = await converter.ConvertAsync(track, format, options, ct, key);
                        Record(new { status = "converted", sourceTrackId = id, sourcePath, result.TrackId, result.Location });
                        Interlocked.Increment(ref converted);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        Record(new { status = "failed", stage = "convert", sourceTrackId = id, sourcePath, error = ex.Message });
                        Interlocked.Increment(ref conversionFailed);
                    }
                    finally
                    {
                        var done = Interlocked.Increment(ref processed);
                        if (done % 250 == 0 || done == tracks.Count)
                            Console.Error.WriteLine($"Conversion processed {done} of {tracks.Count} tracks.");
                    }
                });
        }
        catch (OperationCanceledException) { canceled = true; }

        var code = canceled ? 130 : import.Failed + organizationFailed + conversionFailed > 0 ? 1 : 0;
        WriteResult(new
        {
            status = canceled ? "canceled" : code == 0 ? "completed" : "completed_with_errors",
            database, mediaRoot = media, format, import.Imported, import.Existing, import.Unsupported, importFailed = import.Failed,
            tracks = inputs.Count, organized = tracks.Count, organizationFailed, converted, alreadyConverted = reused, conversionFailed,
            importLog = import.LogPath, outputLog
        });
        return code;

        void Record<T>(T row)
        {
            lock (log) log.WriteLine(JsonSerializer.Serialize(row, Json));
        }
    }

    private static bool ContainsPath(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static void WriteResult<T>(T result) => Console.WriteLine(JsonSerializer.Serialize(result, Json));

    private sealed record MediaSettings(string? MediaRoot);

    private sealed class ImportProgress : IProgress<AudioDropProgress>
    {
        private string? lastMessage;
        public void Report(AudioDropProgress value)
        {
            if ((value.Completed == 0 || value.Completed == value.Total || value.Completed % 250 == 0) && value.Message != lastMessage)
            {
                Console.Error.WriteLine(value.Message);
                lastMessage = value.Message;
            }
        }
    }
}
