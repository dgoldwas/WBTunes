using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using WBTunes.Audio;
using WBTunes.Core;

namespace WBTunes.Desktop;
public partial class MainWindow : Window
{
    readonly LibraryStore store;
    readonly AudioPlayer player = new();
    readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    readonly DispatcherTimer playerTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    readonly SemaphoreSlim refreshGate = new(1, 1);
    readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource? jobCancellation;
    CancellationToken JobToken => jobCancellation?.Token ?? lifetime.Token;
    readonly List<SortTerm> sortTerms = new();
    Settings settings = new();
    List<Track> page = new(); IReadOnlyList<QueueEntry> queue = Array.Empty<QueueEntry>(); IReadOnlyList<Playlist> playlists = Array.Empty<Playlist>();
    readonly Dictionary<long, long> playbackTracks = new(); long playRequest;
    Track? current; long? playlistId; string sortBy = "Title"; bool desc, changing, busy, closing; int offset, queueIndex = -1, refreshVersion; long total;
    const int PageSize = 500;
    string SettingsPath => Path.Combine(App.DataDirectory, "settings.json");
    public MainWindow()
    {
        store = new LibraryStore(Path.Combine(App.DataDirectory, "library.db"));
        try
        {
            settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) ?? new();
        }
        catch { }
        InitializeComponent();
        VolumeBar.Value = settings.Volume;
        UseAlbumArtists.IsChecked = settings.UseAlbumArtists;
        searchTimer.Tick += async (_, _) => { searchTimer.Stop(); offset = 0; await RefreshAsync(); };
        playerTimer.Tick += (_, _) => { if (!SeekBar.IsMouseCaptureWithin) { SeekBar.Maximum = Math.Max(1, player.Duration.TotalSeconds); SeekBar.Value = player.Position.TotalSeconds; } TimeText.Text = $"{FormatTime(player.Position)} / {FormatTime(player.Duration)}"; PauseButton.Content = player.IsPlaying ? "Ⅱ" : "▶"; };
        playerTimer.Start();
        player.PlaybackCompleted += (_, completion) => Dispatcher.BeginInvoke(async () => { if (closing) return; try { if (playbackTracks.Remove(completion.PlaybackId, out var trackId) && completion.ShouldCountPlay) await Task.Run(() => store.RecordPlay(trackId)); if (player.CurrentPlaybackId == completion.PlaybackId) await AdvanceAsync(1, true); } catch (Exception e) { Report(e); } });
        player.PlaybackFailed += (_, e) => Dispatcher.BeginInvoke(() => Report(e));
    }
    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (settings.WindowWidth >= MinWidth && settings.WindowWidth <= SystemParameters.VirtualScreenWidth)
            Width = settings.WindowWidth;
        if (settings.WindowHeight >= MinHeight && settings.WindowHeight <= SystemParameters.VirtualScreenHeight)
            Height = settings.WindowHeight;
        foreach (var layout in settings.Columns.OrderBy(c => c.Index))
        {
            var column = TracksGrid.Columns.FirstOrDefault(c => c.SortMemberPath == layout.Field);
            if (column == null)
                continue;
            if (layout.Width >= 30 && layout.Width <= 2000)
                column.Width = new DataGridLength(layout.Width);
            if (layout.Index >= 0 && layout.Index < TracksGrid.Columns.Count)
                column.DisplayIndex = layout.Index;
            column.Visibility = layout.Visible ? Visibility.Visible : Visibility.Collapsed;
        }
        if (TracksGrid.Columns.All(c => c.Visibility == Visibility.Collapsed))
            TracksGrid.Columns[0].Visibility = Visibility.Visible;
        ArtistGroup.Header = UseAlbumArtists.IsChecked == true ? "Album artist" : "Artist";
        await ReloadPlaylistsAsync();
        await RefreshAsync();
    }
    TrackQuery Query(bool paged = true) => new() { Search = SearchBox.Text.Trim(), PlaylistId = playlistId, Genre = Selected(GenreList), Artist = UseAlbumArtists.IsChecked == true ? null : Selected(ArtistList), AlbumArtist = UseAlbumArtists.IsChecked == true ? Selected(ArtistList) : null, Album = Selected(AlbumList), Composer = Selected(ComposerList), Grouping = Selected(GroupingList), SortBy = sortBy, Sorts = sortTerms.ToList(), Desc = desc, Offset = paged ? offset : 0, Limit = paged ? PageSize : int.MaxValue };
    static string? Selected(ListBox list) => list.SelectedIndex <= 0 ? null : list.SelectedItem as string;
    async Task RefreshAsync()
    {
        if (!IsLoaded || closing)
            return;
        var version = ++refreshVersion;
        var q = Query();
        var artistField = UseAlbumArtists.IsChecked == true ? "AlbumArtist" : "Artist";
        if (!busy)
            Status.Text = "Loading library view…";
        await refreshGate.WaitAsync();
        try
        {
            if (version != refreshVersion)
                return;
            var data = await Task.Run(() => { var count = store.CountTracks(q); var tracks = store.QueryTracks(q).ToList(); var facets = new Dictionary<string, IReadOnlyList<string>>(); foreach (var f in new[] { "Genre", artistField, "Album", "Composer", "Grouping" }) { var fq = CopyQuery(q); typeof(TrackQuery).GetProperty(f)!.SetValue(fq, null); facets[f] = store.GetFacets(f, fq); } return (count, tracks, facets); });
            if (version != refreshVersion || closing)
                return;
            total = data.count;
            page = data.tracks;
            changing = true;
            try
            {
                foreach (var (field, list) in new[] { ("Genre", GenreList), (artistField, ArtistList), ("Album", AlbumList), ("Composer", ComposerList), ("Grouping", GroupingList) })
                {
                    var old = Selected(list);
                    list.ItemsSource = new[] { "All" }.Concat(data.facets[field]).ToArray();
                    list.SelectedItem = old ?? "All";
                    if (list.SelectedIndex < 0)
                        list.SelectedIndex = 0;
                }
            }
            finally { changing = false; }
            TracksGrid.ItemsSource = page.Select(t => new TrackRow(t)).ToList();
            ApplyGrouping();
            Summary.Text = $"{total:N0} tracks · {playlists.Count(p => !p.IsFolder):N0} playlists";
            PageText.Text = total == 0 ? "0 tracks" : $"{offset + 1:N0}–{offset + page.Count:N0} of {total:N0}";
            var p = playlists.FirstOrDefault(p => p.Id == playlistId);
            Notice.Text = p?.IsSmart == true && string.IsNullOrEmpty(p.SmartQueryJson) ? "Imported smart playlist: showing its last exported membership. Original iTunes rules are preserved; automatic evaluation of those rules is not yet supported." : total == 0 ? "Import your iTunes XML or add audio files to begin. Your existing audio files stay in place." : "Click a column to sort; Shift-click adds another sort column. Drag selected tracks onto a playlist. Details and play history are saved locally.";
            if (!busy)
                Status.Text = "Ready";
        }
        catch (Exception e) { Report(e); }
        finally { refreshGate.Release(); }
    }
    static TrackQuery CopyQuery(TrackQuery q) => JsonSerializer.Deserialize<TrackQuery>(JsonSerializer.Serialize(q))!;
    async Task ReloadPlaylistsAsync()
    {
        playlists = await Task.Run(() => store.GetPlaylists());
        changing = true;
        try
        {
            PlaylistsTree.Items.Clear();
            var nodes = playlists.ToDictionary(p => p.Id, p => new TreeViewItem { Header = $"{(p.IsFolder ? "▱" : p.IsSmart ? "◇" : "♫")}  {p.Name}", Tag = p, ToolTip = p.IsSmart ? "Smart playlist" : "Playlist", AllowDrop = true });
            foreach (var p in playlists)
            {
                var n = nodes[p.Id];
                var parents = playlists.Where(x => x.IsFolder && x.PersistentId == p.ParentPersistentId && x.Id != p.Id).ToArray();
                var parent = parents.FirstOrDefault(x => x.LibraryId == p.LibraryId) ?? (parents.Length == 1 ? parents[0] : null);
                var visited = new HashSet<long> { p.Id };
                var check = parent;
                while (check != null)
                {
                    if (!visited.Add(check.Id))
                    {
                        parent = null;
                        break;
                    }
                    check = playlists.FirstOrDefault(x => x.IsFolder && x.LibraryId == check.LibraryId && x.PersistentId == check.ParentPersistentId);
                }
                if (parent != null)
                    nodes[parent.Id].Items.Add(n);
                else
                    PlaylistsTree.Items.Add(n);
                if (p.Id == playlistId)
                    n.IsSelected = true;
            }
        }
        finally { changing = false; }
    }
    async void AllAudio_Click(object sender, RoutedEventArgs e)
    {
        playlistId = null;
        ViewTitle.Text = "All audio";
        offset = 0;
        ResetFilters();
        await RefreshAsync();
    }
    async void Playlist_Selected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (changing)
            return;
        if ((e.NewValue as TreeViewItem)?.Tag is Playlist p)
        {
            if (p.IsFolder)
                return;
            playlistId = p.Id;
            ViewTitle.Text = p.Name;
            offset = 0;
            sortBy = "PlaylistOrder";
            sortTerms.Clear();
            desc = false;
            ResetFilters();
            await RefreshAsync();
        }
    }
    void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded)
            return;
        searchTimer.Stop();
        searchTimer.Start();
    }
    async void Facet_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (changing || !IsLoaded)
            return;
        offset = 0;
        await RefreshAsync();
    }
    void ResetFilters()
    {
        changing = true;
        foreach (var l in new[] { GenreList, ArtistList, AlbumList, ComposerList, GroupingList })
            l.SelectedIndex = 0;
        SearchBox.Text = "";
        searchTimer.Stop();
        changing = false;
    }
    async void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        ResetFilters();
        offset = 0;
        await RefreshAsync();
    }
    async void Tracks_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var field = e.Column.SortMemberPath;
        if (string.IsNullOrEmpty(field))
            return;
        var previous = sortTerms.FirstOrDefault(t => t.Field == field);
        desc = previous != null ? !previous.Desc : sortBy == field && !desc;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            sortTerms.Clear();
        else
            sortTerms.RemoveAll(t => t.Field == field);
        sortTerms.Add(new SortTerm(field, desc));
        sortBy = sortTerms[0].Field;
        foreach (var c in TracksGrid.Columns)
        {
            var term = sortTerms.FirstOrDefault(t => t.Field == c.SortMemberPath);
            c.SortDirection = term == null ? null : term.Desc ? ListSortDirection.Descending : ListSortDirection.Ascending;
        }
        offset = 0;
        await RefreshAsync();
    }
    async void AlbumArtists_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        changing = true;
        ArtistList.SelectedIndex = 0;
        ArtistGroup.Header = UseAlbumArtists.IsChecked == true ? "Album artist" : "Artist";
        changing = false;
        settings.UseAlbumArtists = UseAlbumArtists.IsChecked == true;
        SaveSettings();
        offset = 0;
        await RefreshAsync();
    }
    void GroupBy_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
            return;
        ApplyGrouping();
    }
    void ApplyGrouping()
    {
        if (TracksGrid.ItemsSource == null)
            return;
        var v = CollectionViewSource.GetDefaultView(TracksGrid.ItemsSource);
        v.GroupDescriptions.Clear();
        var field = (GroupBy.SelectedItem as ComboBoxItem)?.Content?.ToString();
        if (field != null && field != "None")
            v.GroupDescriptions.Add(new PropertyGroupDescription(field));
    }
    async void PreviousPage_Click(object sender, RoutedEventArgs e)
    {
        offset = Math.Max(0, offset - PageSize);
        await RefreshAsync();
    }
    async void NextPage_Click(object sender, RoutedEventArgs e)
    {
        if (offset + PageSize < total)
        {
            offset += PageSize;
            await RefreshAsync();
        }
    }
    List<Track> Selection() => TracksGrid.SelectedItems.Cast<TrackRow>().Select(r => r.Track).ToList();
    async Task RunJob(string label, Func<Task> action)
    {
        if (busy)
        {
            Status.Text = "Wait for the current library operation to finish.";
            return;
        }
        busy = true;
        jobCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        CancelJob.Visibility = Visibility.Visible;
        Status.Text = label;
        Cursor = Cursors.Wait;
        try
        {
            await action();
            Status.Text = "Ready";
        }
        catch (OperationCanceledException) { Status.Text = "Cancelled"; }
        catch (Exception e) { Report(e); }
        finally { busy = false; jobCancellation.Dispose(); jobCancellation = null; CancelJob.Visibility = Visibility.Collapsed; Cursor = null; if (!closing) { await ReloadPlaylistsAsync(); await RefreshAsync(); } }
    }
    void CancelJob_Click(object sender, RoutedEventArgs e)
    {
        jobCancellation?.Cancel();
        Status.Text = "Cancelling… completed files are retained.";
    }
    void Report(Exception e)
    {
        Status.Text = e.Message;
        MessageBox.Show(this, e.Message, "WBTunes", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    async void ImportXml_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "Import iTunes XML library", Filter = "iTunes XML library|*.xml", InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "iTunes") };
        if (d.ShowDialog(this) != true)
            return;
        await RunJob("Importing library…", async () => { await Task.Run(() => store.Backup(Path.Combine(App.DataDirectory, $"before-import-{DateTime.Now:yyyyMMdd-HHmmss}.db"))); var progress = new Progress<ImportProgress>(p => Status.Text = p.Message); var result = await Task.Run(() => store.ImportXml(d.FileName, progress, JobToken)); MessageBox.Show(this, $"Library imported.\n\n{result.Tracks:N0} audio tracks\n{result.Playlists:N0} playlist/folder entries\n{result.Skipped:N0} non-audio entries excluded\n\nYour audio files have not been moved.", "Import complete"); });
    }
    async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "Add audio files", Filter = "Audio|*.mp3;*.m4a;*.aac;*.flac;*.wav;*.aif;*.aiff;*.wma;*.ogg;*.opus;*.m4b|All files|*.*", Multiselect = true };
        if (d.ShowDialog(this) != true)
            return;
        await RunJob("Reading audio metadata…", () => AddAudioAsync(d.FileNames));
    }
    async Task AddAudioAsync(IEnumerable<string> files, Track? template = null)
    {
        foreach (var file in files)
        {
            JobToken.ThrowIfCancellationRequested();
            Status.Text = $"Adding {Path.GetFileName(file)}";
            var m = await AudioMetadata.ReadAsync(file, JobToken);
            var t = new Track { Title = string.IsNullOrWhiteSpace(m.Title) ? Path.GetFileNameWithoutExtension(file) : m.Title, Artist = m.Artist, AlbumArtist = m.AlbumArtist, Album = m.Album, Genre = m.Genre, Composer = m.Composer, Grouping = m.Grouping, TrackNumber = m.TrackNumber, DiscNumber = m.DiscNumber, Year = m.Year, DurationMs = m.DurationMs, Location = Path.GetFullPath(file), DateAdded = DateTime.UtcNow };
            if (template != null)
            {
                t.Title = template.Title;
                t.Artist = template.Artist;
                t.AlbumArtist = template.AlbumArtist;
                t.Album = template.Album;
                t.Genre = template.Genre;
                t.Composer = template.Composer;
                t.Grouping = template.Grouping;
                t.TrackNumber = template.TrackNumber;
                t.DiscNumber = template.DiscNumber;
                t.Year = template.Year;
                t.Rating = template.Rating;
                t.SortTitle = template.SortTitle;
                t.SortArtist = template.SortArtist;
                t.SortAlbum = template.SortAlbum;
                t.SortAlbumArtist = template.SortAlbumArtist;
                t.SortComposer = template.SortComposer;
                t.Compilation = template.Compilation;
                t.Comments = template.Comments;
            }
            if (settings.ManageImports && !string.IsNullOrWhiteSpace(settings.MediaRoot))
            {
                var org = new FileOrganizer();
                var plan = org.Preview(new[] { ToOrganize(t) }, settings.MediaRoot);
                var paths = await org.ApplyAsync(plan, Path.Combine(App.DataDirectory, "journals"), JobToken);
                t.Location = paths[t.Id];
            }
            await Task.Run(() => store.UpsertLocalTrack(t));
        }
    }
    async void NewPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var name = Dialogs.Text(this, "New playlist", "Playlist name");
        if (string.IsNullOrWhiteSpace(name))
            return;
        await Task.Run(() => store.CreatePlaylist(name, SelectedFolder()));
        await ReloadPlaylistsAsync();
    }
    string? SelectedFolder() => ((PlaylistsTree.SelectedItem as TreeViewItem)?.Tag as Playlist) is { IsFolder: true } p ? p.PersistentId : null;
    async void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        var name = Dialogs.Text(this, "New playlist folder", "Folder name");
        if (string.IsNullOrWhiteSpace(name))
            return;
        await Task.Run(() => store.CreateFolder(name, SelectedFolder()));
        await ReloadPlaylistsAsync();
    }
    async void NewSmart_Click(object sender, RoutedEventArgs e)
    {
        var values = Dialogs.Form(this, "New smart playlist", new[] { ("Name", "New smart playlist"), ("Minimum rating (0–100)", "0"), ("Maximum play count (blank = any)", "") }, "Saves the current search and browser filters as live rules, plus optional rating and play-count conditions.");
        if (values == null)
            return;
        if (!int.TryParse(values[1], out var rating) || rating < 0 || rating > 100 || (!string.IsNullOrWhiteSpace(values[2]) && (!long.TryParse(values[2], out var max) || max < 0)))
        {
            MessageBox.Show(this, "Enter a rating from 0 to 100 and a nonnegative play count.");
            return;
        }
        var q = Query(false);
        q.PlaylistId = null;
        q.MinimumRating = rating;
        q.MaximumPlayCount = long.TryParse(values[2], out var playMax) ? playMax : null;
        await Task.Run(() => store.CreateSmartPlaylist(values[0], q));
        await ReloadPlaylistsAsync();
    }
    async void AddToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var selection = Selection();
        if (selection.Count == 0)
            return;
        var choices = playlists.Where(p => !p.IsFolder && !p.IsSmart).ToArray();
        var choice = Dialogs.Choose(this, "Add to playlist", "Choose a playlist", choices.Select(p => $"{p.Name}  [#{p.Id}]"));
        if (choice == null)
            return;
        var target = choices.First(p => $"{p.Name}  [#{p.Id}]" == choice);
        await Task.Run(() => store.AddToPlaylist(target.Id, selection.Select(t => t.Id)));
        await ReloadPlaylistsAsync();
    }
    async void RemoveFromPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (playlistId == null || playlists.FirstOrDefault(p => p.Id == playlistId)?.IsSmart == true)
            return;
        var positions = Selection().Where(t => t.PlaylistPosition.HasValue).Select(t => t.PlaylistPosition!.Value).ToArray();
        await Task.Run(() => store.RemovePlaylistPositions(playlistId.Value, positions));
        await RefreshAsync();
    }
    async Task MovePlaylistAsync(int delta)
    {
        if (playlistId == null || playlists.FirstOrDefault(p => p.Id == playlistId)?.IsSmart == true)
            return;
        var t = Selection().FirstOrDefault();
        if (t?.PlaylistPosition is not long position)
            return;
        await Task.Run(() => store.MovePlaylistItem(playlistId.Value, position, delta));
        sortBy = "PlaylistOrder";
        desc = false;
        await RefreshAsync();
    }
    async void MovePlaylistUp_Click(object sender, RoutedEventArgs e) => await MovePlaylistAsync(-1);
    async void MovePlaylistDown_Click(object sender, RoutedEventArgs e) => await MovePlaylistAsync(1);
    async void RenamePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if ((PlaylistsTree.SelectedItem as TreeViewItem)?.Tag is not Playlist p)
            return;
        var name = Dialogs.Text(this, "Rename playlist or folder", "Name", p.Name);
        if (string.IsNullOrWhiteSpace(name))
            return;
        await Task.Run(() => store.RenamePlaylist(p.Id, name));
        if (playlistId == p.Id)
            ViewTitle.Text = name;
        await ReloadPlaylistsAsync();
    }
    async void DeletePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if ((PlaylistsTree.SelectedItem as TreeViewItem)?.Tag is not Playlist p)
            return;
        if (MessageBox.Show(this, $"Remove {p.Name} from WBTunes? Tracks and audio files are retained.", "Delete playlist or folder", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
            return;
        await Task.Run(() => store.DeletePlaylist(p.Id));
        if (playlistId == p.Id)
        {
            playlistId = null;
            ViewTitle.Text = "All audio";
        }
        await ReloadPlaylistsAsync();
        await RefreshAsync();
    }
    void Tracks_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && Selection().Count > 0)
            DragDrop.DoDragDrop(TracksGrid, new DataObject("WBTunesTracks", Selection().Select(t => t.Id).ToArray()), DragDropEffects.Copy);
    }
    async void Playlist_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("WBTunesTracks") is not long[] ids)
            return;
        var node = FindParent<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (node?.Tag is Playlist p && !p.IsFolder && !p.IsSmart)
        {
            await Task.Run(() => store.AddToPlaylist(p.Id, ids));
            await ReloadPlaylistsAsync();
            e.Handled = true;
        }
    }
    static T? FindParent<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source != null)
        {
            if (source is T t)
                return t;
            source = System.Windows.Media.VisualTreeHelper.GetParent(source);
        }
        return null;
    }
    async void Edit_Click(object sender, RoutedEventArgs e)
    {
        var tracks = Selection();
        if (tracks.Count == 0)
            return;
        var t = tracks[0];
        var specs = new[] { ("Title", "Title"), ("Artist", "Artist"), ("AlbumArtist", "Album artist"), ("Album", "Album"), ("Genre", "Genre"), ("Composer", "Composer"), ("Grouping", "Grouping"), ("TrackNumber", "Track number"), ("DiscNumber", "Disc number"), ("Year", "Year"), ("Rating", "Rating (0–100)"), ("Compilation", "Compilation (true/false)"), ("Comments", "Comments"), ("SortTitle", "Sort title"), ("SortArtist", "Sort artist"), ("SortAlbum", "Sort album"), ("SortAlbumArtist", "Sort album artist"), ("SortComposer", "Sort composer") };
        var properties = specs.Select(s => typeof(Track).GetProperty(s.Item1)!).ToArray();
        var fields = specs.Select((s, i) => (s.Item2, s.Item1 == "Title" && tracks.Count > 1 ? "" : Convert.ToString(properties[i].GetValue(t)) ?? "")).ToArray();
        var values = Dialogs.Form(this, tracks.Count == 1 ? "Track details" : $"Edit {tracks.Count} tracks", fields, tracks.Count > 1 ? "Only values you change are applied to all selected tracks. Audio-file tags are unchanged; edits are stored in WBTunes." : "Edits are stored in WBTunes. Audio-file tags are unchanged.");
        if (values == null)
            return;
        var parsed = new object[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            if (properties[i].PropertyType == typeof(int))
            {
                if (!int.TryParse(values[i], out var number) || number < 0 || (properties[i].Name == "Rating" && number > 100))
                {
                    MessageBox.Show(this, $"Enter a valid nonnegative value for {specs[i].Item2}. Ratings range from 0 to 100.");
                    return;
                }
                parsed[i] = number;
            }
            else if (properties[i].PropertyType == typeof(bool))
            {
                if (!bool.TryParse(values[i], out var value))
                {
                    MessageBox.Show(this, "Compilation must be true or false.");
                    return;
                }
                parsed[i] = value;
            }
            else
                parsed[i] = values[i];
        }
        await RunJob("Saving track details…", async () => { await Task.Run(() => { foreach (var track in tracks) { JobToken.ThrowIfCancellationRequested(); for (var i = 0; i < properties.Length; i++) if (values[i] != fields[i].Item2) properties[i].SetValue(track, parsed[i]); store.SaveTrack(track); } }); });
    }
    async void Convert_Click(object sender, RoutedEventArgs e)
    {
        var selection = Selection();
        if (selection.Count == 0)
        {
            MessageBox.Show(this, "Select the tracks you want to convert.");
            return;
        }
        var format = Dialogs.Choose(this, "Convert audio", "Create copies in this format. Originals are retained.", new[] { "flac", "alac", "wav", "aiff", "mp3", "aac" });
        if (format == null)
            return;
        var values = Dialogs.Form(this, $"{format.ToUpperInvariant()} encoding", new[] { ("Bit rate kb/s (MP3/AAC only; blank = preset)", ""), ("Sample rate Hz (blank = source)", ""), ("Channels (blank = source; 1 = mono; 2 = stereo)", ""), ("PCM bit depth (lossless only; blank = default)", "") }, "Defaults: MP3 320 kb/s, AAC 256 kb/s; source sample rate/channels; WAV/AIFF 24-bit. Source-rate choices: 44100, 48000, 88200, 96000, 192000 Hz, subject to encoder support. Lossless depth: 16 or 24; WAV/AIFF also 32.");
        if (values == null)
            return;
        var parsed = new int?[4];
        for (var i = 0; i < values.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(values[i]))
                continue;
            if (!int.TryParse(values[i], out var number) || number <= 0)
            {
                MessageBox.Show(this, "Enter positive whole numbers or leave settings blank.");
                return;
            }
            parsed[i] = number;
        }
        var conversionOptions = new ConversionOptions { BitRateKbps = parsed[0], SampleRate = parsed[1], Channels = parsed[2], PcmBits = parsed[3] };
        var d = new OpenFolderDialog { Title = "Choose a folder for converted audio" };
        if (d.ShowDialog(this) != true)
            return;
        await RunJob("Converting audio…", async () => { var service = new ConversionService(); foreach (var track in selection) { Status.Text = $"Converting {track.Title}…"; var tags = new Dictionary<string, string> { { "title", track.Title }, { "artist", track.Artist }, { "album_artist", track.AlbumArtist }, { "album", track.Album }, { "genre", track.Genre }, { "composer", track.Composer }, { "grouping", track.Grouping }, { "comment", track.Comments }, { "date", track.Year == 0 ? "" : track.Year.ToString() }, { "sort_name", track.SortTitle }, { "sort_artist", track.SortArtist }, { "sort_album", track.SortAlbum } }; var result = await service.ConvertAsync(track.Location, d.FolderName, format, conversionOptions with { MetadataTags = tags }, JobToken); await AddAudioAsync(new[] { result }, track); } });
    }
    static OrganizeTrack ToOrganize(Track t) => new(t.Id, t.Location, t.Title, t.Artist, t.Album, t.AlbumArtist, t.TrackNumber, t.DiscNumber, t.Compilation);
    async void Organize_Click(object sender, RoutedEventArgs e)
    {
        var tracks = Selection();
        if (tracks.Count == 0)
        {
            MessageBox.Show(this, "Select tracks to organize. Use Ctrl+A to select the current page.");
            return;
        }
        var d = new OpenFolderDialog { Title = "Choose the managed audio folder", InitialDirectory = settings.MediaRoot };
        if (d.ShowDialog(this) != true)
            return;
        try
        {
            var org = new FileOrganizer();
            var plan = org.Preview(tracks.Select(ToOrganize), d.FolderName);
            var preview = string.Join("\n", plan.Take(8).Select(p => $"{Path.GetFileName(p.Source)}\n  → {p.Destination}"));
            if (MessageBox.Show(this, $"Copy {plan.Count} selected files into organized album folders?\n\n{preview}\n\nOriginals are retained. WBTunes will use the verified copies.", "Organize files — preview", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                return;
            await RunJob("Copying and verifying audio…", async () => { var paths = await org.ApplyAsync(plan, Path.Combine(App.DataDirectory, "journals"), JobToken); await Task.Run(() => { foreach (var track in tracks) if (paths.TryGetValue(track.Id, out var path)) { track.Location = path; store.SaveTrack(track); } }); settings.MediaRoot = d.FolderName; SaveSettings(); });
        }
        catch (Exception ex) { Report(ex); }
    }
    void Settings_Click(object sender, RoutedEventArgs e)
    {
        var choice = Dialogs.Choose(this, "Library settings", "Choose a setting", new[] { "Choose visible columns", "Set managed audio folder", "Enable organized copies when adding audio", "Disable organized copies when adding audio", "Back up library database", "Open WBTunes data folder" });
        switch (choice)
        {
            case "Choose visible columns":
                Dialogs.Columns(this, TracksGrid);
                break;
            case "Set managed audio folder":
                var d = new OpenFolderDialog { Title = "Managed audio folder", InitialDirectory = settings.MediaRoot };
                if (d.ShowDialog(this) == true)
                    settings.MediaRoot = d.FolderName;
                break;
            case "Enable organized copies when adding audio":
                if (string.IsNullOrWhiteSpace(settings.MediaRoot))
                {
                    MessageBox.Show(this, "Set a managed audio folder first.");
                    return;
                }
                settings.ManageImports = true;
                break;
            case "Disable organized copies when adding audio":
                settings.ManageImports = false;
                break;
            case "Back up library database":
                store.Backup(Path.Combine(App.DataDirectory, $"library-backup-{DateTime.Now:yyyyMMdd-HHmmss}.db"));
                MessageBox.Show(this, "Database backup created in the WBTunes data folder.");
                break;
            case "Open WBTunes data folder":
                Process.Start(new ProcessStartInfo("explorer.exe", App.DataDirectory) { UseShellExecute = true });
                break;
        }
        SaveSettings();
    }
    void SaveSettings()
    {
        settings.Volume = (float)VolumeBar.Value;
        settings.WindowWidth = WindowState == WindowState.Normal ? Width : RestoreBounds.Width;
        settings.WindowHeight = WindowState == WindowState.Normal ? Height : RestoreBounds.Height;
        settings.Columns = TracksGrid.Columns.Select(c => new ColumnLayout { Field = c.SortMemberPath, Width = c.ActualWidth, Index = c.DisplayIndex, Visible = c.Visibility == Visibility.Visible }).ToList();
        var temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, SettingsPath, true);
    }
    void Reveal_Click(object sender, RoutedEventArgs e)
    {
        var t = Selection().FirstOrDefault();
        if (t != null && File.Exists(t.Location))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{t.Location}\"") { UseShellExecute = true });
    }
    async void Play_Click(object sender, RoutedEventArgs e) => await PlaySelectionAsync();
    async void Tracks_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) != null)
            await PlaySelectionAsync();
    }
    async Task PlaySelectionAsync()
    {
        var selected = Selection().FirstOrDefault();
        if (selected == null)
            return;
        var request = ++playRequest;
        var q = Query(false);
        var matchingQueue = await Task.Run(() => store.QueryQueue(q));
        if (request != playRequest)
            return;
        queue = matchingQueue;
        queueIndex = -1;
        for (var i = 0; i < queue.Count; i++)
            if (queue[i].TrackId == selected.Id && queue[i].PlaylistPosition == selected.PlaylistPosition)
            {
                queueIndex = i;
                break;
            }
        await PlayCurrentAsync();
    }
    async Task PlayCurrentAsync()
    {
        if (queueIndex < 0 || queueIndex >= queue.Count)
            return;
        var request = ++playRequest;
        var entry = queue[queueIndex];
        var track = await Task.Run(() => store.GetTrack(entry.TrackId));
        if (track == null || request != playRequest)
            return;
        try
        {
            current = null;
            var playbackId = await player.PlayIdentifiedAsync(track.Location, lifetime.Token);
            if (playbackId == 0 || request != playRequest)
                return;
            playbackTracks[playbackId] = track.Id;
            foreach (var old in playbackTracks.Keys.Where(k => k < playbackId - 16).ToArray())
                playbackTracks.Remove(old);
            current = track;
            NowTitle.Text = track.Title;
            NowArtist.Text = $"{track.Artist} · {track.Album}";
        }
        catch (Exception e) { Report(e); }
    }
    async Task AdvanceAsync(int step, bool ended = false)
    {
        if (queue.Count == 0)
            return;
        if (ended && Repeat.IsChecked == true)
        {
            await PlayCurrentAsync();
            return;
        }
        queueIndex = Shuffle.IsChecked == true ? Random.Shared.Next(queue.Count) : queueIndex + step;
        if (queueIndex < 0 || queueIndex >= queue.Count)
        {
            current = null;
            player.Stop();
            NowTitle.Text = "Queue finished";
            await RefreshAsync();
            return;
        }
        await PlayCurrentAsync();
    }
    async void PreviousTrack_Click(object sender, RoutedEventArgs e)
    {
        if (player.Position.TotalSeconds > 3)
            player.Seek(TimeSpan.Zero);
        else
            await AdvanceAsync(-1);
    }
    async void NextTrack_Click(object sender, RoutedEventArgs e) => await AdvanceAsync(1);
    async void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (player.IsPlaying)
            player.Pause();
        else if (current != null)
            player.Resume();
        else
            await PlaySelectionAsync();
    }
    void Stop_Click(object sender, RoutedEventArgs e)
    {
        playRequest++;
        current = null;
        player.Stop();
        NowTitle.Text = "Nothing playing";
        NowArtist.Text = "Select a track to start listening";
    }
    void Seek_Released(object sender, MouseButtonEventArgs e)
    {
        if (current != null)
            player.Seek(TimeSpan.FromSeconds(SeekBar.Value));
    }
    void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        player.Volume = (float)e.NewValue;
    }
    async void Tracks_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await PlaySelectionAsync();
        }
        if (e.Key == Key.Space)
        {
            e.Handled = true;
            Pause_Click(sender, e);
        }
    }
    void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (busy)
        {
            e.Cancel = true;
            MessageBox.Show(this, "Wait for the current operation to finish before closing WBTunes.");
            return;
        }
        closing = true;
        lifetime.Cancel();
        searchTimer.Stop();
        playerTimer.Stop();
        player.Dispose();
        SaveSettings();
    }
    static string FormatTime(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    public class Settings
    {
        public string MediaRoot { get; set; } = ""; public bool ManageImports
        {
            get; set;
        }
        public bool UseAlbumArtists
        {
            get; set;
        }
        public float Volume { get; set; } = 0.65f;
        public double WindowWidth { get; set; } = 1460;
        public double WindowHeight { get; set; } = 940;
        public List<ColumnLayout> Columns { get; set; } = new();
    }
    public class ColumnLayout
    {
        public string Field { get; set; } = ""; public double Width
        {
            get; set;
        }
        public int Index
        {
            get; set;
        }
        public bool Visible { get; set; } = true;
    }
    public class TrackRow
    {
        public TrackRow(Track t)
        {
            Track = t;
        }
        public Track Track
        {
            get;
        }
        public string Title => Track.Title; public string Artist => Track.Artist; public string Album => Track.Album; public string AlbumArtist => Track.AlbumArtist; public string Genre => Track.Genre; public string Composer => Track.Composer; public string Grouping => Track.Grouping; public int TrackNumber => Track.TrackNumber; public int DiscNumber => Track.DiscNumber; public int Year => Track.Year; public int Rating => Track.Rating; public long PlayCount => Track.PlayCount; public long DurationMs => Track.DurationMs; public string DurationText => FormatTime(TimeSpan.FromMilliseconds(Track.DurationMs)); public string Location => Track.Location; public DateTime? DateAdded => Track.DateAdded; public DateTime? LastPlayed => Track.LastPlayed;
    }
}
