using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using WBTunes.Core;
using WBTunes.Desktop;

internal static class DuplicateEntriesChecks
{
    public static void Run(MainWindow owner)
    {
        static Track Entry(long id, string title, long plays) => new() { Id = id, Title = title, Artist = "Band", Album = "Album", Location = @"C:\Music\a.mp3", PlayCount = plays };
        var dialog = new DuplicateEntriesWindow(owner, [new(Entry(1, "Same", 2), [Entry(2, "Same", 1)]), new(Entry(3, "One", 0), [Entry(4, "Another", 0)])]) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
        dialog.Show(); dialog.UpdateLayout();
        var buttons = Program.Descendants(dialog).OfType<Button>().ToArray(); var merge = buttons.Single(button => button.IsDefault);
        if (dialog.Chosen.Count != 1 || dialog.Chosen[0].Keep.Id != 1 || !Equals(merge.Content, "Merge 1 song")) throw new Exception("Entries with different details should start unselected");
        buttons.Single(button => Equals(button.Content, "Select all")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (dialog.Chosen.Count != 2 || !Equals(merge.Content, "Merge 2 songs")) throw new Exception("Select all did not choose every duplicate");
        buttons.Single(button => Equals(button.Content, "Select none")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (merge.IsEnabled) throw new Exception("Nothing selected can still be merged");
        dialog.Close();

        var queue = typeof(MainWindow).GetField("queue", BindingFlags.NonPublic | BindingFlags.Instance)!; var before = queue.GetValue(owner);
        queue.SetValue(owner, new[] { new QueueEntry(2, 5), new QueueEntry(9, null) });
        owner.FollowMergedEntries(new Dictionary<long, long> { [2] = 1 });
        if (!((IReadOnlyList<QueueEntry>)queue.GetValue(owner)!).SequenceEqual([new QueueEntry(1, 5), new QueueEntry(9, null)])) throw new Exception("The queue lost a merged song");
        queue.SetValue(owner, before);
        Console.WriteLine("PASS Find Duplicate Entries leaves differing entries unselected and keeps merged songs in the queue");
    }
}
