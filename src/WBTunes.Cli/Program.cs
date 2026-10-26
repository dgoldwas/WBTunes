using System.Text.Json;
using WBTunes.Core;
if (args.Length < 2) { Console.WriteLine("WBTunes library tool: stats DATABASE | import DATABASE XML | export DATABASE XML"); return 2; }
try
{
    var store = new LibraryStore(args[1]);
    if (args[0] == "import" && args.Length == 3)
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
catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
