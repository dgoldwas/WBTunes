using WBTunes.Core;

namespace WBTunes.Audio;

/// <summary>Finishes an import whose source was already inside the managed folder by removing the source once its organized copy is in the library.</summary>
public static class ManagedImportMove
{
    /// <summary>Returns a problem to report, or null. Sources outside the managed folder are never touched.</summary>
    public static string? Complete(LibraryStore store, string? managedRoot, string source, string destination)
    {
        if (string.IsNullOrWhiteSpace(managedRoot) || string.IsNullOrWhiteSpace(source)) return null;
        source = Path.GetFullPath(source); destination = Path.GetFullPath(destination);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) || !IsInside(managedRoot, source)) return null;
        store.ForgetMovedSource(source, destination);
        if (store.HasTrackAtLocation(source)) return null;
        try { File.Delete(source); EmptyManagedFolders.RemoveForDeletedFile(managedRoot, source); return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"{Path.GetFileName(source)} is in its new place, but the original remains at {source}: {ex.Message}"; }
    }
    public static bool IsInside(string managedRoot, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(managedRoot));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        // A folder linked into the managed root holds files that live elsewhere, so those keep the copy behavior.
        for (var directory = Path.GetDirectoryName(path); directory != null && !string.Equals(directory, root, StringComparison.OrdinalIgnoreCase); directory = Path.GetDirectoryName(directory))
            if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }
}

/// <summary>Puts tracks in their organized places: files inside the root are moved, and files outside it are copied and left where they are.</summary>
public static class ManagedOrganize
{
    /// <summary>Works one track at a time so that stopping part way leaves every finished track complete. Returns problems to report; an original is only removed once its verified copy is in the library and no other track uses it.</summary>
    public static async Task<IReadOnlyList<string>> ApplyAsync(LibraryStore store, IReadOnlyCollection<Track> tracks, IReadOnlyList<OrganizeItem> plan, string root, string journalDirectory, CancellationToken cancellationToken = default)
    {
        var problems = new List<string>(); var organizer = new FileOrganizer(); var byId = tracks.ToDictionary(track => track.Id);
        foreach (var item in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.AlreadyOrganized) continue;
            await organizer.ApplyAsync(new[] { item }, journalDirectory, cancellationToken).ConfigureAwait(false);
            var track = byId[item.TrackId];
            if (string.IsNullOrWhiteSpace(track.SourceLocation)) track.SourceLocation = item.Source;
            if (ManagedImportMove.IsInside(root, item.Source) && string.Equals(track.SourceLocation, item.Source, StringComparison.OrdinalIgnoreCase)) track.SourceLocation = item.Destination;
            track.Location = item.Destination; store.SaveTrack(track);
            if (ManagedImportMove.Complete(store, root, item.Source, item.Destination) is { } problem) problems.Add(problem);
        }
        return problems;
    }
}

/// <summary>Renames a managed file to match its track's new title. Files outside the managed folder keep their names.</summary>
public static class ManagedFileRename
{
    /// <summary>Returns a problem to report, or null. The title stays changed even if the file can't be renamed.</summary>
    public static string? Apply(LibraryStore store, string? managedRoot, Track track, string previousTitle, string journalDirectory)
    {
        var source = track.Location;
        if (string.IsNullOrWhiteSpace(managedRoot) || string.IsNullOrWhiteSpace(source) || !File.Exists(source)) return null;
        source = Path.GetFullPath(source);
        if (!ManagedImportMove.IsInside(managedRoot, source) || store.HasOtherTrackAtLocation(source, new[] { track.Id })) return null;
        var destination = FileOrganizer.RenamedForTitle(source, previousTitle, track.Title, track.TrackNumber, track.DiscNumber, track.DiscCount);
        if (string.Equals(source, destination, StringComparison.Ordinal)) return null;
        var previousSource = track.SourceLocation; var moved = false;
        try
        {
            // If the app stops between the rename and saving, this record says where the file went.
            Directory.CreateDirectory(journalDirectory);
            File.AppendAllText(Path.Combine(journalDirectory, "title-renames.jsonl"), System.Text.Json.JsonSerializer.Serialize(new { utc = DateTime.UtcNow, track.Id, source, destination }) + "\n");
            File.Move(source, destination); moved = true;
            track.Location = destination;
            if (string.Equals(previousSource, source, StringComparison.OrdinalIgnoreCase)) track.SourceLocation = destination;
            store.SaveTrack(track);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            track.Location = source; track.SourceLocation = previousSource;
            if (moved) try { File.Move(destination, source); } catch (Exception undo) when (undo is IOException or UnauthorizedAccessException) { return $"“{track.Title}” was renamed on disk to {destination}, but the library still points at {source}: {ex.Message}"; }
            return $"The title of “{track.Title}” changed, but its file keeps its old name: {ex.Message}";
        }
    }
}

/// <summary>Removes only empty ancestors of a deleted file, strictly inside the managed root.</summary>
public static class EmptyManagedFolders
{
    public static void RemoveForDeletedFile(string? managedRoot, string deletedFile)
    {
        if (string.IsNullOrWhiteSpace(managedRoot) || string.IsNullOrWhiteSpace(deletedFile)) return;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(managedRoot));
        var parent = Path.GetDirectoryName(Path.GetFullPath(deletedFile));
        if (parent == null || !parent.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        // Never follow a junction or symbolic link anywhere along the path.
        try
        {
            for (var current = parent; current != null; current = Path.GetDirectoryName(current))
            {
                if (!Directory.Exists(current) || (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return;
                if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase)) break;
            }
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        while (parent != null && !string.Equals(parent, root, StringComparison.OrdinalIgnoreCase))
        {
            try { Directory.Delete(parent, false); }
            catch (IOException) { break; }
            catch (UnauthorizedAccessException) { break; }
            parent = Path.GetDirectoryName(parent);
        }
    }
}
