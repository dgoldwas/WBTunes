using System.IO;
using WBTunes.Desktop;

var folder = Directory.CreateTempSubdirectory();
try
{
    var path = Path.Combine(folder.FullName, "settings.json");
    MainWindow.Settings Load() => MainWindow.Settings.Load(path);
    var settings = Load();
    void Save() => settings.Save(path);
    settings.Tint = "Example";
    settings.WindowPlacement = new() { Right = 800, Bottom = 600 };
    Save();
    Hold(path, FileShare.None, () => Check(Load().WindowPlacement?.Right == 800, "read"));
    settings.SongInfoPlacement = new() { Right = 640, Bottom = 480 };
    Hold(path, FileShare.Read, Save);
    Check(Load().SongInfoPlacement?.Right == 640, "replace");
    var before = File.ReadAllBytes(path);
    MainWindow.Settings fallback;
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) fallback = Load();
    var warnings = new List<string>();
    fallback.WarnIfUnreadable(warnings.Add);
    fallback.Save(path);
    fallback.WarnIfUnreadable(warnings.Add);
    Check(warnings.Count == 1 && warnings[0].Contains("restart"), "one warning");
    Check(File.ReadAllBytes(path).SequenceEqual(before), "file unchanged");
    Check(Load().Tint == "Example" && Load().WindowPlacement?.Right == 800, "preserve settings after refused read");
    foreach (var damage in new[] { "", "{" })
    {
        File.WriteAllText(path, damage);
        Check(Load().WindowPlacement == null, "damaged");
    }
}
finally { folder.Delete(true); }

static void Hold(string path, FileShare share, Action action)
{
    using var held = File.Open(path, FileMode.Open, FileAccess.Read, share);
    var release = new Thread(() => { Thread.Sleep(share == FileShare.None ? 450 : 250); held.Dispose(); });
    release.Start();
    try { action(); }
    finally { release.Join(); }
}

static void Check(bool ok, string name)
{
    Console.WriteLine($"{name}: {ok}");
    if (!ok) Environment.ExitCode = 1;
}
