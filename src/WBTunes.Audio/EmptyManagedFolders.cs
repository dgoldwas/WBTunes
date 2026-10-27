namespace WBTunes.Audio;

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
