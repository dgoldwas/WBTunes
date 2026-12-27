using System.IO;
using System.Windows;
using System.Windows.Controls;
using WBTunes.Audio;
using WBTunes.Core;
using WBTunes.Desktop;

internal static class AlbumCleanupChecks
{
    public static void Run(Window owner)
    {
        var temporary = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "WBTunes-cleanup-check-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var root = Path.Combine(temporary, "Music"); var folder = Directory.CreateDirectory(Path.Combine(root, "Composer", "Film")).FullName;
            var store = new LibraryStore(Path.Combine(temporary, "library.db"));
            long Add(string file, string album, int number)
            {
                var path = Path.Combine(folder, file); File.WriteAllText(path, file);
                return store.AddTrack(new Track { Title = "Theme", Artist = "Composer", Album = album, TrackNumber = number, Location = path });
            }
            var chosen = Add("02 Theme 1.mp3", "Film", 2); Add("01 Theme.mp3", "Film (Expanded)", 1); Add("02 Theme.mp3", "Film (Expanded)", 2);
            var cleanup = AlbumFolderCleanup.Read(store, root, [chosen]);
            var dialog = new AlbumCleanupWindow(owner, cleanup, cleanup.Plan(false), cleanup.Plan(true)) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
            dialog.Show(); dialog.UpdateLayout();
            var list = Program.Descendants(dialog).OfType<ListView>().Single();
            var others = Program.Descendants(dialog).OfType<CheckBox>().Single();
            var apply = Program.Descendants(dialog).OfType<Button>().Single(button => button.IsDefault);
            if (others.IsChecked != true || list.Items.Count != 3 || !Equals(apply.Content, "Clean up 3 files") || !list.Items.Cast<AlbumCleanupWindow.Row>().Any(row => row is { Folder: @"Composer\Film (Expanded)", After: "01 Theme.mp3" }))
                throw new Exception("Clean Up Album Folders does not preview every album in the folder");
            others.IsChecked = false; others.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); dialog.UpdateLayout();
            if (list.Items.Count != 1 || dialog.Plan.Moves.Count != 1 || !Equals(apply.Content, "Clean up 1 file"))
                throw new Exception("Clean Up Album Folders does not leave the other albums out when asked");
            dialog.Close();
            Console.WriteLine("PASS Clean Up Album Folders previews every move and can leave the other albums alone");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(temporary, true); } catch (IOException) { }
        }
    }
}
