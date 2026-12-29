namespace WBTunes.Audio;

/// <summary>Files that another program, such as a backup, a sync program or a virus scanner, holds for a moment.</summary>
static class HeldFile
{
    /// <summary>Tries again for about a third of a second while another program holds the file.</summary>
    public static T WaitOut<T>(Func<T> action)
    {
        for (var wait = 25; ; wait *= 2)
        {
            try { return action(); }
            catch (Exception ex) when (wait <= 200 && ex is (IOException or UnauthorizedAccessException) and not (FileNotFoundException or DirectoryNotFoundException)) { Thread.Sleep(wait); }
        }
    }

    public static void WaitOut(Action action) => WaitOut(() => { action(); return true; });

    /// <summary>Whether Windows refused because another program has the file, or part of it, to itself.</summary>
    public static bool IsHeld(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;

    public static IOException InUse(string path, IOException inner) =>
        new($"Another program is using {Path.GetFileName(path)}, so this change wasn't written to it. Close that program or wait a moment, then try again.", inner);
}
