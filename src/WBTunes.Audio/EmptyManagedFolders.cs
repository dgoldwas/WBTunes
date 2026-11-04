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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"{Path.GetFileName(source)} was imported, but the original remains at {source}: {ex.Message}"; }
    }
    static bool IsInside(string managedRoot, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(managedRoot));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        // A folder linked into the managed root holds files that live elsewhere, so those keep the copy behavior.
        for (var directory = Path.GetDirectoryName(path); directory != null && !string.Equals(directory, root, StringComparison.OrdinalIgnoreCase); directory = Path.GetDirectoryName(directory))
            if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return false;
        return true;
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
