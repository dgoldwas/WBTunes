using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

namespace WBTunes.Core;

/// <summary>Copies a legacy library without modifying it. The destination database is committed last.</summary>
public static class LibraryDataMigration
{
    public static bool MigrateIfNeeded(string legacyDirectory, string destinationDirectory)
    {
        var source = Path.GetFullPath(legacyDirectory).TrimEnd(Path.DirectorySeparatorChar);
        var destination = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar);
        var oldDb = Path.Combine(source, "library.db");
        var newDb = Path.Combine(destination, "library.db");
        if (!File.Exists(oldDb) || File.Exists(newDb)) return false;
        if (destination.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || source.StartsWith(destination + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The old and new library folders cannot contain one another.");
        var before = Inventory(source);
        Directory.CreateDirectory(destination);
        CopyFiles(source, destination, source);
        var temporary = Path.Combine(destination, ".library-migration-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var sourceConnection = new SqliteConnectionStringBuilder { DataSource = oldDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
            var destinationConnection = new SqliteConnectionStringBuilder { DataSource = temporary, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString();
            using (var from = new SqliteConnection(sourceConnection))
            using (var to = new SqliteConnection(destinationConnection))
            {
                from.Open(); to.Open(); from.BackupDatabase(to);
            }
            var after = Inventory(source);
            if (!before.SequenceEqual(after)) throw new IOException("The old library changed during migration. Close the old WBTunes and try again.");
            File.Move(temporary, newDb, overwrite: false);
            File.WriteAllText(Path.Combine(destination, "legacy-migration.json"), JsonSerializer.Serialize(new MigrationRecord(source, after)));

        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return true;
    }

    private sealed record FileRecord(string Path, long Length, string Hash);
    private sealed record MigrationRecord(string Source, List<FileRecord> Files);

    private static List<FileRecord> Inventory(string root)
    {
        var records = new List<FileRecord>();
        void Visit(string directory)
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Library migration cannot follow a symbolic link or junction.");
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException($"Library migration cannot follow a link: {file}");
                if (string.Equals(file, System.IO.Path.Combine(root, "library.db-shm"), StringComparison.OrdinalIgnoreCase)) continue;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                records.Add(new(System.IO.Path.GetRelativePath(root, file), stream.Length, Convert.ToHexString(SHA256.HashData(stream))));
            }
            foreach (var child in Directory.EnumerateDirectories(directory)) Visit(child);
        }
        Visit(root);
        return records.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Returns a reason when old data cannot be safely offered for cleanup.</summary>
    public static string? CleanupBlockReason(string sourceDirectory, string destinationDirectory, LibraryStore currentStore)
    {
        var source = System.IO.Path.GetFullPath(sourceDirectory).TrimEnd(System.IO.Path.DirectorySeparatorChar);
        if (!Directory.Exists(source)) return "No old library data folder was found.";
        var marker = System.IO.Path.Combine(destinationDirectory, "legacy-migration.json");
        if (!File.Exists(marker)) return "There is no verified migration record for this library.";
        var record = JsonSerializer.Deserialize<MigrationRecord>(File.ReadAllText(marker)) ?? throw new IOException("The migration record is invalid.");
        if (!string.Equals(record.Source, source, StringComparison.OrdinalIgnoreCase)) return "The old folder does not match the migration record.";
        if (!record.Files.SequenceEqual(Inventory(source))) return "The old library files changed after migration. They must be reviewed before cleanup.";
        const int size = 10000;
        for (var offset = 0; ; offset += size)
        {
            var tracks = currentStore.QueryTracks(new TrackQuery { Limit = size, Offset = offset });
            foreach (var track in tracks)
                foreach (var location in new[] { track.Location, track.SourceLocation })
                {
                    if (string.IsNullOrWhiteSpace(location)) continue;
                    var full = System.IO.Path.GetFullPath(location);
                    if (full.StartsWith(source + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        return "The current library still references a file in the old folder. Keep that folder until those files are relocated.";
                }
            if (tracks.Count < size) break;
        }
        return null;
    }

    private static void CopyFiles(string source, string destination, string root)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0 || (File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Library migration cannot follow a symbolic link or junction.");
        foreach (var file in Directory.EnumerateFiles(source))
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException($"Library migration cannot follow a link: {file}");
            var name = Path.GetFileName(file);
            if (source == root && (name.Equals("library.db", StringComparison.OrdinalIgnoreCase) || name.Equals("library.db-wal", StringComparison.OrdinalIgnoreCase) || name.Equals("library.db-shm", StringComparison.OrdinalIgnoreCase))) continue;
            var target = Path.Combine(destination, name);
            if (File.Exists(target))
            {
                using var a = File.OpenRead(file); using var b = File.OpenRead(target);
                if (a.Length != b.Length || !SHA256.HashData(a).SequenceEqual(SHA256.HashData(b)))
                    throw new IOException($"A different file already exists in the new library folder: {target}");
                continue;
            }
            var temporaryCopy = target + ".wbtunes-migration-" + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.Copy(file, temporaryCopy, overwrite: false); File.Move(temporaryCopy, target, overwrite: false); }
            finally { if (File.Exists(temporaryCopy)) File.Delete(temporaryCopy); }
        }
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(directory));
            Directory.CreateDirectory(target);
            CopyFiles(directory, target, root);
        }
    }
}
