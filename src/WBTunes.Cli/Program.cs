using System.Text.Json;
using WBTunes.Core;
if (args.FirstOrDefault() == "ingest") return await IngestCommand.RunAsync(args[1..]);
if (args.Length < 2)
{
    Console.WriteLine("WBTunes library tool: stats DATABASE | import DATABASE XML | export DATABASE XML");
    Console.WriteLine(IngestCommand.Usage);
    return args.FirstOrDefault() is "--help" or "-h" ? 0 : 2;
}
try
{
    if (!File.Exists(args[1]) && (args[0] == "radiostudio-event" || args[0] == "radiostudio-events")) throw new FileNotFoundException("WBTunes database not found.");
    var openWatch = System.Diagnostics.Stopwatch.StartNew();
    var store = new LibraryStore(args[1]);
    if (args[0] == "benchmark-sort")
    {
        // Times the song list's first and middle pages and the play queue for each sort field, as the Songs view asks for them.
        Console.WriteLine(JsonSerializer.Serialize(new { OpenMs = openWatch.ElapsedMilliseconds }));
        var total = store.CountTracks();
        foreach (var field in args.Length > 2 ? args[2..] : new[] { "Album", "AlbumArtist", "Title" })
            for (var run = 0; run < 2; run++)
            {
                var query = new TrackQuery { SortBy = field, Sorts = new() { new(field) }, Limit = 500 };
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var first = store.QueryTracks(query); var firstMs = watch.ElapsedMilliseconds; watch.Restart();
                var albums = store.GetAlbumBlockStats(query, true, first.Select(track => track.Album).ToArray()); var headingsMs = watch.ElapsedMilliseconds; watch.Restart();
                query.Offset = (int)(total / 2); store.QueryTracks(query); var middleMs = watch.ElapsedMilliseconds; watch.Restart();
                var queue = store.QueryQueue(query); var queueMs = watch.ElapsedMilliseconds;
                Console.WriteLine(JsonSerializer.Serialize(new { Run = run + 1, Field = field, Tracks = total, FirstPageMs = firstMs, HeadingsMs = headingsMs, Albums = albums.Count, MiddlePageMs = middleMs, QueueMs = queueMs, Queued = queue.Count }));
            }
        return 0;
    }
    if (args[0] == "benchmark-search")
    {
        var term = args.Length > 2 ? args[2] : "Robin";
        var query = new TrackQuery { Search = term, Limit = 500 };
        for (var run = 0; run < 2; run++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var summary = store.GetSummary(query); var summaryMs = watch.ElapsedMilliseconds; watch.Restart();
            var tracks = store.QueryTracks(query); var tracksMs = watch.ElapsedMilliseconds;
            var facets = new Dictionary<string, long>();
            foreach (var field in new[] { "Genre", "Artist", "Album", "Composer", "Grouping" }) { watch.Restart(); store.GetFacets(field, query); facets[field] = watch.ElapsedMilliseconds; }
            Console.WriteLine(JsonSerializer.Serialize(new { Run = run + 1, Term = term, summary.Tracks, Returned = tracks.Count, SummaryMs = summaryMs, TracksMs = tracksMs, FacetsMs = facets }));
        }
        return 0;
    }
    if (args[0] == "radiostudio-events" && args.Length == 3)
    {
        var items = JsonSerializer.Deserialize<RadioStudioEvent[]>(Console.In.ReadToEnd(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException("Missing listening events.");
        if (items.Length == 0 || items.Length > 500) throw new InvalidDataException("Invalid listening event batch.");
        var receipts = new List<object>();
        foreach (var item in items)
        {
            try { receipts.Add(new { event_id = item.EventId, result = JsonSerializer.Deserialize<JsonElement>(store.ApplyRadioStudioEvent(args[2], item)), error = (string?)null }); }
            catch (InvalidDataException ex) { receipts.Add(new { event_id = item.EventId, result = (JsonElement?)null, error = ex.Message.Contains("reused with a different payload") ? "event_id_conflict" : "event_unresolved" }); }
        }
        store.ExportXml(args[2]);
        Console.WriteLine(JsonSerializer.Serialize(receipts));
        return 0;
    }
    else if (args[0] == "radiostudio-event" && args.Length == 3)
    {
        var input = Console.In.ReadToEnd();
        var item = JsonSerializer.Deserialize<RadioStudioEvent>(input, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException("Missing listening event.");
        var result = store.ApplyRadioStudioEvent(args[2], item);
        // A retry after a crash returns the committed receipt and republishes
        // the evaluated smart playlists without applying the event twice.
        store.ExportXml(args[2]);
        Console.WriteLine(result);
        return 0;
    }
    else if (args[0] == "import" && args.Length == 3)
    {
        var start = System.Diagnostics.Stopwatch.StartNew();
        if (store.CountTracks() > 0)
            store.Backup(args[1] + $".before-import-{DateTime.Now:yyyyMMdd-HHmmss}.bak");
        var result = store.ImportXml(args[2], new Progress<ImportProgress>(p => Console.WriteLine(p.Message)));
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            result,
            Seconds = start.Elapsed.TotalSeconds
        }));
    }
    else if (args[0] == "export" && args.Length == 3)
    {
        store.ExportXml(args[2]);
        Console.WriteLine($"Exported {args[2]}");
    }
    else if (args[0] != "stats")
        return 2;
    var playlists = store.GetPlaylists();
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        Tracks = store.CountTracks(),
        Playlists = playlists.Count(p => !p.IsFolder),
        Folders = playlists.Count(p => p.IsFolder),
        SmartSnapshots = playlists.Count(p => p.IsSmart && p.SmartQueryJson == "")
    }));
    return 0;
}
catch (Exception e)
{
    if (args[0] == "radiostudio-event" || args[0] == "radiostudio-events")
    {
        var code = e.Message.Contains("reused with a different payload", StringComparison.OrdinalIgnoreCase) ? "event_id_conflict"
            : e.Message.Contains("track is no longer", StringComparison.OrdinalIgnoreCase) ? "track_unresolved"
            : e.Message.Contains("registered", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("no longer an export", StringComparison.OrdinalIgnoreCase) ? "identity_mismatch"
            : e is Microsoft.Data.Sqlite.SqliteException sqlite && (sqlite.SqliteErrorCode == 5 || sqlite.SqliteErrorCode == 6) ? "database_locked"
            : e is FileNotFoundException ? "database_unavailable" : "write_or_export_unconfirmed";
        Console.WriteLine(JsonSerializer.Serialize(new { code }));
    }
    Console.Error.WriteLine(e.Message); return 1;
}
