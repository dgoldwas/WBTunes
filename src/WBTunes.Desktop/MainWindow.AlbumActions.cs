using System.Windows;
using WBTunes.Core;

namespace WBTunes.Desktop;

/// <summary>What the album gallery's context menus can do with an album's or a selection's songs, carried out the same way as from the song list.</summary>
internal interface IAlbumActions
{
    Task PlayAlbumsAsync(IReadOnlyList<Track> tracks, bool shuffle);
    /// <summary>Puts the songs after the one playing (<paramref name="next"/>) or at the end of the queue; starts them when nothing is playing.</summary>
    Task EnqueueAsync(IReadOnlyList<Track> tracks, bool next);
    IReadOnlyList<Playlist> PlaylistTargets { get; }
    /// <summary>A null <paramref name="target"/> asks for the name of a new playlist.</summary>
    Task AddToPlaylistAsync(IReadOnlyList<Track> tracks, Playlist? target);
    void Copy(IReadOnlyList<Track> tracks);
    Task GetInfoAsync(IReadOnlyList<Track> tracks, bool artwork);
    Task FindMissingArtworkAsync(IReadOnlyList<Track> tracks);
    Task FindReplaceAsync(IReadOnlyList<Track> tracks);
    /// <summary>Gives the songs' albums a folder each when they share one.</summary>
    Task CleanUpFoldersAsync(IReadOnlyList<Track> tracks);
    Task ShowAlbumInSongsAsync(string album, string owner, bool compilation);
    void Reveal(IReadOnlyList<Track> tracks);
    void CopyPaths(IReadOnlyList<Track> tracks);
    /// <summary>Zips the songs and copies a public link to the zip.</summary>
    Task ShareAsync(IReadOnlyList<Track> tracks);
    /// <summary>With an <paramref name="album"/> name the question names the album; without one it speaks of the selected songs.</summary>
    Task RemoveAsync(IReadOnlyList<Track> tracks, string? album);
}

public partial class MainWindow : IAlbumActions
{
    Task IAlbumActions.PlayAlbumsAsync(IReadOnlyList<Track> tracks, bool shuffle)
    {
        if (tracks.Count == 0) return Task.CompletedTask;
        sharedPlaybackClient = null; sharedPlaybackId = 0; ++playRequest;
        var entries = tracks.Select(t => new QueueEntry(t.Id, null)).ToArray();
        return StartQueueAsync(entries, entries[0], shuffle);
    }
    async Task IAlbumActions.EnqueueAsync(IReadOnlyList<Track> tracks, bool next)
    {
        try { await EnqueueAsync(tracks.Select(t => t.Id).ToArray(), next); }
        catch (Exception ex) { Report(ex); }
    }
    async Task EnqueueAsync(IReadOnlyList<long> songs, bool next)
    {
        if (songs.Count == 0) return;
        var entries = songs.Select(id => new QueueEntry(id, null)).ToArray();
        var count = songs.Count == 1 ? "1 song" : $"{songs.Count:N0} songs";
        // With nothing of our own playing there is no queue to add to, so the songs simply play.
        if (sharedPlaybackClient != null || current == null || queueIndex < 0 || queueIndex >= queue.Count)
        {
            sharedPlaybackClient = null; sharedPlaybackId = 0; ++playRequest;
            queue = entries; failedQueueTracks.Clear(); queueIndex = 0;
            await PlayAvailableFromCurrentAsync();
            return;
        }
        var at = next ? queueIndex + 1 : queue.Count;
        queue = queue.Take(at).Concat(entries).Concat(queue.Skip(at)).ToArray();
        if (NowPlayingOpen) RefreshNowPlayingQueue();
        Status.Text = (next ? $"{count} will play next." : $"Added {count} to the end of the queue.") + (Shuffle.IsChecked == true ? " Shuffle is on, so the queue plays in random order." : "");
    }
    IReadOnlyList<Playlist> IAlbumActions.PlaylistTargets => PlaylistTargets;
    Task IAlbumActions.AddToPlaylistAsync(IReadOnlyList<Track> tracks, Playlist? target) => AddTracksToPlaylistAsync(tracks, target);
    void IAlbumActions.Copy(IReadOnlyList<Track> tracks) => CopyTracks(tracks, false);
    Task IAlbumActions.GetInfoAsync(IReadOnlyList<Track> tracks, bool artwork) => tracks.Count == 0 ? Task.CompletedTask : EditDetailsAsync(artwork, tracks.ToList());
    Task IAlbumActions.FindMissingArtworkAsync(IReadOnlyList<Track> tracks) => FindMissingArtworkAsync(tracks);
    Task IAlbumActions.FindReplaceAsync(IReadOnlyList<Track> tracks) => tracks.Count == 0 ? Task.CompletedTask : FindReplaceAsync(tracks.ToList());
    Task IAlbumActions.CleanUpFoldersAsync(IReadOnlyList<Track> tracks) => CleanUpAlbumsAsync(tracks);
    async Task IAlbumActions.ShowAlbumInSongsAsync(string album, string owner, bool compilation)
    {
        try { await ShowInLibraryAsync("Album", album, scope: new AlbumScope(album, owner, compilation)); }
        catch (Exception ex) { Report(ex); }
    }
    void IAlbumActions.Reveal(IReadOnlyList<Track> tracks) => RevealTracks(tracks);
    void IAlbumActions.CopyPaths(IReadOnlyList<Track> tracks) => CopyPaths(tracks);
    Task IAlbumActions.ShareAsync(IReadOnlyList<Track> tracks) => ShareTracksAsync(tracks);
    Task IAlbumActions.RemoveAsync(IReadOnlyList<Track> tracks, string? album) => RemoveTracksAsync(tracks, album);
}
