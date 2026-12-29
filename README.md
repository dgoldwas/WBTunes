<p align="center">
  <img src="src/WBTunes.Desktop/Assets/WBTunes.png" width="96" alt="WBTunes icon">
</p>

<h1 align="center">WBTunes</h1>

<p align="center">
  <strong>Your iTunes library, on Windows, without iTunes.</strong><br>
  A music-library manager that imports your iTunes library and keeps playing, organizing and syncing it.
</p>

<p align="center">
  <a href="https://github.com/dgoldwas/WBTunes/releases/latest"><strong>⬇ Download for Windows</strong></a>
  &nbsp;·&nbsp;
  <a href="docs/FAQ.md">FAQ</a>
  &nbsp;·&nbsp;
  <a href="CHANGELOG.md">What's new</a>
  &nbsp;·&nbsp;
  <a href="https://warmbutter.com">Warm Butter Design</a>
</p>

A native Windows audio-library manager built around an indexed SQLite database, an iTunes XML importer, and local FFmpeg audio services. No iTunes installation is needed to run WBTunes. This is a working implementation, not yet an iTunes feature-parity release; see [Limits](#limits).

Release history is in [CHANGELOG.md](CHANGELOG.md). Version numbers are `YYYY.MM.DD.#`: the release date, then the count of that day's releases, starting at 1 (`2026.12.29.1`, then `.2`, … `.10`). Releases up to 2026.12.28.01 wrote the count with two digits, and can still be built. The version is set only in `src/WBTunes.Desktop/WBTunes.Desktop.csproj`.

## Get started

1. Download `WBTunes-<version>-Setup.exe` from the [latest release](https://github.com/dgoldwas/WBTunes/releases/latest) and run it. Windows 10 or 11, 64-bit.
2. Bring in your music. To move from iTunes, choose **File → Import external iTunes/WBTunes XML…** and pick the library XML iTunes exported; your songs, playlists, ratings and play counts come across, and the files stay where they are. Otherwise drag audio files or folders onto the window.
3. Select a song and press **Enter** to play it. Start typing anywhere to search the whole library.
4. Press **F1** for help, or see the [FAQ](docs/FAQ.md).

## Install and run

- **Installer:** run `artifacts/WBTunes-<version>-Setup.exe` to install into `C:\Program Files\WarmButter\WBTunes` (administrator approval is required). It includes FFmpeg/FFprobe, installs the Microsoft .NET 8 Desktop Runtime first if it is missing (downloaded from Microsoft and shared with other Warm Butter apps), creates a Start menu shortcut, offers a desktop shortcut, and removes an earlier `Program Files\WBTunes` copy and the .NET runtime files that releases before 2026.12.02.01 installed beside `WBTunes.exe`. Uninstalling leaves your library data in `Music/WBTunes`.
- **Upgrading an older per-user copy.** Setup and the installed app check for WBTunes in `%LOCALAPPDATA%\Programs\WBTunes`. They redirect standard desktop and taskbar shortcuts and remove a duplicate Start menu entry when the new shortcut is present. A recognized portable copy with matching shortcuts moves to `%LOCALAPPDATA%\WarmButter\Previous installations` for recovery. A newer copy, a copy with its own uninstaller, and shortcuts with custom arguments are left alone. Unexpected files such as a library database prevent the folder from moving.
- **Portable:** extract `WBTunes-<version>-win-x64.zip` and run `WBTunes.exe` (it includes the .NET runtime, so nothing needs installing), or run `artifacts/WBTunes-<version>-win-x64/WBTunes.exe` after `./build.ps1`.
- **Development:** the .NET 8 SDK and Windows. To build the installer, install Inno Setup 6 and run `./build-installer.ps1`, which publishes a framework-dependent payload to `artifacts/WBTunes-<version>-win-x64-installer` (pass `-Compiler` if ISCC.exe is not in the per-user default location; `-Install` installs the result and refuses while WBTunes is running).

Playback, metadata reading, and conversion use the FFmpeg and FFprobe programs bundled in `tools/`, a pinned LGPL shared build; the installer includes its license and build/source details. WBTunes searches that folder first; the `WBTUNES_FFMPEG` and `WBTUNES_FFPROBE` environment variables override the bundled executables when set.

The UI is per-monitor DPI aware and sizes album thumbnails for the display scale. Artwork changed outside WBTunes may need a restart to clear the in-memory cover cache. Animations follow the Windows "Show animations" setting.

### Where data lives

The database, settings, import backups, import logs, and organization journals are in your Windows Music folder under `WBTunes`. The default managed audio folder is `Music/WBTunes/Media`, and new installations copy added audio there by default. An existing database in the Music folder is used without being overwritten. On first launch, an existing `%LOCALAPPDATA%/WBTunes` library is copied to the new location with a SQLite backup and the original is retained; managed-folder preferences and audio locations stay unchanged. **Preferences → Advanced** can run the old per-user uninstaller and move unchanged, verified old library data to the Recycle Bin (blocked while the library still references files there). Use `WBTunes.exe --data C:/some/separate/folder` for an isolated library. Copy the database with **Preferences → Advanced → Back up library database**, not by copying a live WAL file on its own.

If settings can't be saved (file in use or not writable), a warning stays at the top of the window until a later save works, and closing offers to retry or close without saving. Saving retries when the file is briefly busy.

## Library views

The left sidebar holds the library, shared libraries (Home Sharing), **Recently Added**, **Songs**, **Albums**, **Discover**, and your playlists and folders. WBTunes opens on Songs or Albums, whichever you used last, and restores the last local playlist or library view with its filters. It never opens on Discover. The highlighted rows are the library and the view or playlist that is open; from a playlist or a shared library, one click on any of the four views goes back to your own library.

**Menu bar and right-click menus.** What you can do by right-clicking songs, albums and playlists is also in the menu bar, with the same names, shortcuts and results: playing, playlists and play counts in **Song**, Cut, Copy, Paste and artwork in **Edit**, files in **File**, columns in **View**, and playlist commands in **Playlists**. The commands act on what is selected in the view that is showing. Right-clicking in the column browser acts on every song listed below for what is chosen there, on all pages, whatever is selected in the list. **All** stands for the whole list, so removing is grayed out there. One that can't be used now is grayed out; hold the pointer over it to see why.

### Songs

- **Column browser.** Browse by genre, artist or album artist, album, composer, grouping, year, rating, play count, and media kind. Choose which fields appear; each "All" row reports the number of nonblank values. *Use album artists* groups by Album Artist falling back to Track Artist; *Group compilations* collects compilation tracks under one Compilations entry. Select several values within a field (OR) and combine fields (AND). Right-click one or several of them to play, shuffle, queue, edit, convert or remove all their songs, or add them to a playlist (see *Menu bar and right-click menus*). Drag the dividers to resize fields and the bottom edge to resize the browser; sizes persist. Show or hide it with **View → Column browser** (hidden by default in Albums, shown in Songs). Selections, such as several albums, can be dragged onto a playlist or the library.
- **Search** matches every word in any order, ignores accents, combines with filters, and has a field selector (title, artist, album, genre, composer, comments, location, and more). Eligible searches use a maintained SQLite trigram index, falling back to the original matching rules for short, Unicode, punctuation-sensitive, and other unsupported searches; browser facets are cached until the database changes and searches superseded by typing are canceled.
- **Song list.** Click a heading to sort and again to reverse (arrows show the sort); Shift-click adds sort columns. Drag headings to reorder; right-click a heading to choose **Compact columns** (nine fields, the default for new libraries) or **Detailed columns** (17 fields). Both keep your widths and column order. You can also show or hide individual columns, set a width, or auto-size one or all columns. **View → Show columns** and **View → Auto Size All Columns** do the same from the menu bar. Drag a column boundary to resize it, or double-click it to fit. Track and disc columns can read `3 of 28` and `2 of 3`. Date Added and last-played times show in local time. Kind uses iTunes' wording for every format. Rows alternate in color, and the playing song is bold.
- **Paging and grouping.** The table loads 500 songs at a time. **Ctrl+A** selects the page; when the list holds more, **Select all N songs** at the bottom selects every song in the list (the whole search, album, composer, playlist and so on), so Edit details, Find and replace, Convert, Organize, Add to playlist, play counts, Copy and Remove act on all of them at once. *Group by* headings show counts across the full filtered result and can be collapsed; grouping applies to the loaded page.
- **Album blocks.** When sorted by album or album artist with Group by None, each album is a block: a heading with album, artist, year, song count and length, and its cover beside its songs. Hover over a cover for Play and Shuffle (the album's songs as listed, in disc and track order); click it to select them. Heading totals cover the whole filtered album even when a page splits it, and the heading repeats on the next page. Sorting by album separates same-named albums by album artist; sorting by album artist orders each artist's albums by name. Turn blocks off with **View → Album artwork in song list**. Shared libraries keep the plain list.
- **Editing.** Press F2, or click the selected song again, to edit Title, Artist, or Composer in the list. Enter saves and moves to the same field on the next song. **Get Info / Edit details** (Ctrl+I) writes common tags to the selected files and the catalog; batch edits apply changed fields only, "Part of a compilation" is a checkbox that supports mixed selections, and pulldowns suggest existing values that start with what you type once you have typed two letters. Song Info stays open and has previous/next buttons that save and step through the list. Play count, skip count, rating, and playback dates stay WBTunes catalog values. Compilation flags are written to supported ID3, MP4, and Vorbis tags; tag support depends on the container and file permissions.
- **Artwork.** The Artwork tab (or **Edit artwork…**) shows the current cover and accepts image files by drag-and-drop or file picker; Apply writes the front cover into every selected file and Remove clears embedded pictures. Shared artwork shows when editing several songs from one album.
- **Persisted state.** Column order, widths and visibility, browser selections, search text and field, sort, grouping, the position, size and maximized state of each resizable window, album-artist preference, and volume persist. Each library or playlist remembers its own sort; new views default to album order. The status bar reports matching songs, catalog file size, total play length, and playlist count.

### Albums and Recently Added

Albums and Recently Added show covers, follow the Light or Dark theme, and honor the active search and browser filters. Albums are grouped as in Songs and can be sorted by album/artist, album title, track count, or year; you can browse by artist. The footer pages through albums 60 at a time. They remember their view, artist, page, and sort. Use **Back** beside the album title to return to where you were browsing. Songs flow down each column in disc and track order, then continue at the top of the next column. The layout adjusts as you resize the window. Scroll over the songs with the mouse wheel, double-click a song to play it, or select several with Ctrl or Shift.

**Select multiple albums** in Grid, Recently Added, or Spectrum with **Select**, then click covers to toggle them. You can also Ctrl-click individual albums or Shift-click a range. Right-click a checked album to play, queue, share, add to a playlist, or find missing artwork for the selection. The same commands are in the **Song** menu. Selections carry across grid pages. Ctrl+A adds the current page or all matching albums in Spectrum. Press Esc to clear the selection. A plain click outside selection mode opens the album.

**Spectrum** in Albums arranges covers by color, then grayscale from dark to light. Click the color strip to jump, or use Ctrl+wheel or the size slider to zoom. Hover over a cover or focus it with the keyboard to see the title, artist, and Play button. Click a cover for its tracks. Choose **Grid** to return to the paged view.

The first visit indexes one representative track per matching album. Leave Spectrum to pause and return to resume. WBTunes saves colors and small thumbnails beside the library in `library.db.spectrum.db`. Browsing cached covers does not reopen the music files. New paths and artwork edits made in WBTunes are indexed on the next visit.

Choose **Refresh missing artwork** to recheck embedded covers for every album without a thumbnail in the current Spectrum view, including unavailable files. Clear filters first to include the whole library. Albums with working thumbnails stay cached. When only some missing covers were unavailable, **Retry unavailable** checks just those files. To update a single cover, right-click the album and choose **Refresh cover color**.

**Recently Added** lists albums newest first, dated by the earliest Date Added among their songs, under headings: This Week, This Month, Last 3 Months, Last 6 Months, Last Year, then each earlier year. The **Show** menu beside Sort limits it to albums added this month, in the last 3 or 6 months, or in the last year.

Selecting a playlist from these views opens it as a song list. Artwork edits refresh the visible albums. Album and artist pages browse the local library; shared libraries remain in Songs.

### Discover

Picks from the music in the local library, based on what you've played and when (it ignores the song list's search and filters). It shows the album you played last with Play and Shuffle, a button that shuffles every never-played song, and shelves of albums: recently played; never played; ones you know (at least three songs and half the album heard) but haven't played in over three years; ones whose earliest song was added on today's date in an earlier year; and recently added. Albums with no name are left out. Random shelves stay the same all day; **Deal again** draws another set and **Shuffle these** shuffles a shelf's songs together. Click an album to open it, or hover over its cover to play it. Discover reads every album when it opens (about two seconds on a 320,000-song library) and again after the library changes, showing its previous picks meanwhile.

### Floating search

Start typing in any view, or press Ctrl+K, to open floating search: artists, albums, songs, and playlists appear as you type from an in-memory index of the whole library, with the strongest match first, the time each search took, and your recent picks when it opens. The first search builds the index in the background and keeps what you type. Closing search keeps the index ready for repeat searches. After ten minutes with search closed and no further view closures, WBTunes releases it. Accents are optional, and words can span fields (`beatles abbey` finds the album). The highlighted result's cover colors the panel. Enter or a click shows the result in the song list (a song opens in its album, in track order, with the song selected; an album shows exactly that album; a playlist opens). Ctrl+Enter or Ctrl+click plays it (an artist shuffles). Esc closes. A section with more results ends in a "Show all" row that lists up to 100. Typing still goes to a focused text box, pulldown, or filter list. Turn it off in **Edit → Preferences → General → Use floating search**, which also removes the shortcut and releases the index's memory.

### Audiobooks and Voice Memos

Audiobooks and voice memos get their own sidebar sections, shown when the library has some. Songs, Albums, Recently Added, Discover and their shuffles show music only; playlists and floating search still include everything. Tracks in the iTunes Audiobooks list and `.m4b`, `.aa` and `.aax` files are audiobooks; tracks with the genre "Voice Memo" are voice memos. Move a song between sections with **Section** in Get Info; only the library changes, not the file, and the choice survives an iTunes reimport. An audiobook resumes where you left it (Previous starts it over), and its position is kept in `settings.json`. Voice Memos lists the newest first. Smart playlists can filter by section with the **Section** rule (is / is not Music, Audiobook or Voice Memo); the separate *Media kind* rule follows the categories imported from iTunes. Shared libraries don't use sections yet.

## Playback

Select a song and press Enter or Play. Controls: seek (drag the handle or click the bar), volume, mute (the speaker button, without changing the slider), previous/next, shuffle without immediate repeats, and repeat track. The player bar shows the current cover. The play-count policy is below.

**Now Playing stage.** Click the cover in the player, the expand button beside it, **View → Now Playing**, or press F11 for a full-window stage: full-size cover, a backdrop and readable accent taken from the cover, the song's waveform as the seek bar (hover for the time), and the whole sequence being played, including songs already heard, with the current song marked and centered. Each song shows its place on its album in small text (`5 of 34`, `Disc 2, Track 5 of 20`). Click any song to play it. If you scroll away, choose **Show current** to return to the playing song. Space plays or pauses, the left and right arrows seek 5 seconds, and Esc returns to the library while the music continues. Waveforms are decoded with FFmpeg when a song first appears and kept in memory for the last 12 songs; if a file can't be decoded the bar is flat and still seeks.

**Play counts.** A count increments when a track plays to its natural end, including after scrubbing to the end and letting it finish. Next, Stop, and starting another track don't count. Stable playback identities stop delayed completion events from incrementing a newly selected track. Right-click songs, or open the **Song** menu, and choose **Play count → Increase play count…** or **Reduce play count…** to adjust totals by hand (reductions stop at zero). This is an explicit WBTunes policy; Apple's internal threshold was not established. Converted versions start with zero plays.

**Theme.** **View → Dark mode** switches themes and is remembered; the title bar, menus, scrollbars, and dialogs follow.

## Playlists

- Create playlists and folders (**Playlists** menu or sidebar). Rename or delete the selected one, or edit a smart playlist's rules, from the **Playlists** menu or by right-clicking it. Drag a playlist or folder onto a folder to organize the sidebar, or onto empty space to move it to the root. Imported order and repeated occurrences are kept.
- Add songs by dragging them (from the song list, an album's track list, or a column-browser selection) or whole albums from Albums, Recently Added, or Discover onto a regular playlist; with **Add selection to playlist…**; or with copy and paste: Ctrl+C in Songs or an album track list, then Ctrl+V (or **Paste**) in a regular playlist. Ctrl+X in a regular playlist and a paste elsewhere moves songs; they leave the source only when the paste succeeds.
- Drag selected songs or a column-browser selection from your library or a connected Home Sharing library to the desktop or a folder in Windows Explorer. You can also drag a whole album from Albums, Recently Added, or Discover. WBTunes copies the audio files and leaves the originals in place. Missing local files are skipped.
- Drag audio files or folders from Windows Explorer onto the library, the song list, or a regular playlist. Folders are scanned recursively; existing tracks are reused and still added to the playlist. New files follow the managed-folder preference and the originals stay put. Smart playlists accept no manual drops. Details are logged in `Music/WBTunes/Import Logs`.
- In a regular playlist, click **Playlist Order** and drag selected rows to rearrange occurrences, or use the **Playlists** menu or the context menu to move or remove individual occurrences. Moved songs stay selected. Select albums in the column browser and press Delete, or right-click any entries there, to remove their songs from the playlist. Removing from a playlist never touches the library or audio. With a playlist selected in Albums, its Playlist tab shows ordered occurrences 60 at a time with **Play playlist** and **Shuffle playlist**.
- **Smart playlists** support nested all/any groups. Rules cover the active browser/search filters plus rating and play-count ranges and match rules on title, artist, album artist, album, genre, composer, grouping, media kind, location, dates, time, size, plays, bit rate, sample rate, and compilation. The editor uses plain units (times as `3:30` or `1:05:00`, sizes in MB, ratings as stars, kbps and Hz), a date picker, "in the last" periods in weeks, days, or hours, and suggests values from the library once two letters are typed; conditions read as in iTunes. Limits can be set by random, album, artist, genre, name, rating, last played, play count, or date added. Random playlists keep their songs across restarts, replacing only songs that stop matching; **Refresh Selection** picks new ones. Smart playlists show a Playlist Order column with the order their rules produce. Rules of built-in iTunes playlists and smart folders can be viewed, and references to missing playlists are flagged.

## Importing, converting, and organizing

### Batch imports from PowerShell

Run `WBTunes.Cli.exe` from the WBTunes installation or portable folder, or call it by its full path from an automation.

```powershell
.\WBTunes.Cli.exe ingest "D:\Incoming Music" --format flac
.\WBTunes.Cli.exe ingest "D:\Incoming Music" --format aac --options "D:\aac-settings.json" --workers 4
```

`ingest` recursively scans the input folder, imports audio, and files the originals into the managed folder by album artist and album. It then creates organized converted copies and adds them to the library. The input files are kept. Use an input folder separate from the managed folder. Tracks already in the library are reused, and rerunning with the same settings skips completed conversions whose output is still in the library and on disk.

Choose `mp3`, `aac`, `flac`, `alac`, `wav`, or `aiff`. The command uses the desktop conversion defaults unless you pass a JSON settings file. For example, `{"rateMode":"vbr","vbrQuality":2,"sampleRate":44100,"channels":2}` selects an AAC quality-based VBR encode. The normal library and its configured managed folder are used by default. Pass `--data` to select an existing WBTunes data folder and `--media-root` to override the managed folder for this run.

The command returns a single JSON summary on stdout, including the import log and a per-track JSON Lines output log. Progress goes to stderr. Exit code `0` means success, `1` means a failure or partial batch, `2` means invalid arguments, and `130` means canceled with Ctrl+C. Completed files and catalog entries are retained.

- **iTunes XML.** *Import external iTunes/WBTunes XML* brings in audio tracks and playlist folders, keeping persistent IDs, ratings, counts, dates, grouping, sort fields, and unknown metadata. It references existing files without moving them. Reimport is additive (tracks missing from a later export are kept), preserves local edits and play increments, and reuses tracks with matching source identities or file locations; differing regular playlists are kept as labeled imported duplicates and supported old smart snapshots upgrade to editable rules. WBTunes refuses to import its own generated snapshot. It can't identify all duplicate audio with different paths. Members of the iTunes Audiobooks list import as audiobooks and tracks with the genre "Voice Memo" as voice memos (see *Audiobooks and Voice Memos*); iTunes bookmark positions aren't in the XML, so resume positions start fresh.
- **Smart playlist import.** A subset of text, numeric, date, media-kind, and playlist-membership rules imports as editable, live rules, including references to supported smart playlists and "limit to … selected by random". Music and Audiobooks categories use the exported category membership; newly added local audio counts as Music. Unsupported fields, limits, or references keep their last exported membership; the import log in `Music/WBTunes/Import Logs` lists them.
- **Add audio.** *Add audio files…* and *Import audio folder…* (recursive; skips reparse points and inaccessible directories, reports duplicates, continues after per-file errors). Audio already inside the managed folder is moved to its organized location rather than duplicated. Imports, consolidation, and organization show a progress panel with elapsed and estimated remaining time (indeterminate when totals are unknown) and a Cancel button; completed work is kept.
- **Convert.** Select songs and choose **File → Convert…**, or right-click them and choose **Convert…**, to create and import MP3, AAC, FLAC, ALAC, WAV, or AIFF. Choose format, rate control, sample rate, channels, and lossless bit depth; save named settings with **Save preset**. The window opens with the preset you last chose, even after a restart, says when you have changed something from it, and sums up what will be made, with an estimated size where the format has a fixed bitrate. Defaults are MP3 320 kb/s, AAC 256 kb/s, and 24-bit WAV/AIFF. The built-in AAC/M4A VBR preset uses FFmpeg's native AAC encoder in quality-based VBR mode (`-q:a 2`, roughly 165–180 kb/s on typical music); quality 1 makes the smallest files and 5 the largest. If an overriding FFmpeg build can't do quality-based AAC VBR, WBTunes reports an error rather than writing something else. Originals are retained, tags the container supports are copied, and the catalog metadata is preserved on the new track. Protected DRM files can't be converted. Converted audio is always organized in the managed folder, even when copying imports is off, and temporary staging files are removed.
- **Organize files** previews `Album Artist/Album/[disc-]track Title.ext` destinations and verifies each new file before updating locations. Files inside the chosen folder are moved; files from elsewhere are copied and the originals kept. Editing an artist, album artist, album, title, track number, disc number, or compilation setting renames or moves managed files automatically (compilations stay under Various Artists; names are made safe for length and special characters). *Preferences* can enable organized copies for future imports. XML imports keep their source paths.
- **Clean Up Album Folders** gives albums that share a folder one each. iTunes cut long folder names short, so albums whose names start alike ended up together. Right-click an album or several selected albums, or choose **Library → Clean Up Album Folders…**. Selecting every song on a page of Songs includes the pages after it. The preview lists every move, including the other albums in the same folder, which you can leave out. Files take the same names as in *Organize files*, except that compilations already under `Compilations` stay there. Only files inside the managed folder move; each copy is verified before the old file is removed, and missing or in-use files are skipped and reported. **Library → Clean Up All Album Folders…** does the same for every folder in the managed folder that holds more than one album or whose name iTunes cut short, whatever is selected or filtered.
- **Library → Find Duplicate Entries…** lists songs that are in the library more than once but point to the same audio file, and merges the ones you select. The kept entry gets the combined plays and skips, the earliest date added, the latest play, and a rating if it had none, and takes the other entry's place in playlists. Entries whose details differ start unselected, because only the kept entry's details stay. Audio files are never changed or deleted, and later iTunes imports treat the merged entries as the kept song. It doesn't look for separate copies of a song in different files. Removed entries are recorded in `journals/merged-entries.jsonl`.
- **Library → Consolidate Library** moves the whole catalog (independent of selection and filters) into the managed folder, organized by album artist, album, and track. Each copy is verified and the library updated before the old file is removed; historical source locations, other copies, changed files, and files referenced by another entry are kept and reported. Missing files are skipped.
- **Library → Find Missing Artwork** checks only the selected local songs, selected albums, or the open album. You can also right-click an album or selected songs and choose **Find Missing Artwork**. With nothing selected and no album open, no scan runs. Choose an image file, reuse a selected song's cover from the same album, or select **Search online** to look up the album title and artist with MusicBrainz and Cover Art Archive. If no cover is available there, WBTunes tries the iTunes album catalog. Use **Previous** and **Next** to compare matches when several are available. Check the edition and preview before adding it. WBTunes fits the image within 800 × 800 pixels without cropping or enlarging it, then embeds a JPEG in each selected song without artwork on that album. Existing pictures stay intact. Use an opaque RGB image for local files.
- **Library → Artwork Cleanup** finds album covers larger than any screen needs (over 1,400 pixels or 600 KB) and makes them smaller. It reads the cover of every song, so the first check of a large library takes a while; it can be canceled and picks up where it stopped, and later checks open only new or changed files. Covers are grouped by album, and each is tried once so the list shows the real space saved. The chosen covers are rewritten as JPEGs of at most 1,200 pixels in every song of the album. Each file is changed through a checked copy, and only if it still holds the cover that was checked; other pictures in the files are kept, and a copy of each original cover is kept in `Music/WBTunes/Artwork Backup` unless you untick it. Covers with see-through areas, CMYK covers, GIFs and WebP images are left alone.
- **Remove from library…**, in the **Song** menu and the context menus, removes songs and their playlist occurrences; you can keep the audio files or delete the current ones after a warning (Recycle Bin for local files where available, permanent for network files). Historical paths and files used by other tracks aren't deleted. **Show audio file in Explorer** and **Copy as Path** are in the **File** menu and the song context menu; paths are copied in quotes, one to a line. The column browser's right-click menu has these three commands too, with **Show in Explorer** opening the folder of the first song that is still there.
- **Preferences** (Ctrl+, or the gear at the top right) has General (library name, floating search), Playback (device, volume), Files (managed/import and conversion folders, organize-on-import), and Advanced (database backup, data folder, old-data cleanup).

## Library XML and RadioStudio

WBTunes writes `WBTunes Library.xml` in its data folder (`Music/WBTunes` by default) on startup, after committed library changes, and on close. Playing songs doesn't rewrite it: play counts, skips and play dates reach the XML with the next export, and RadioStudio's play-count sync exports after applying its plays. It is an iTunes-style property list with stable track and playlist IDs, metadata, file URLs, folder hierarchy, ordered playlists, and current membership for WBTunes smart playlists (as of the last export, for rules that depend on plays). It is written to a temporary file and atomically replaced; exports don't block edits or play counts, wait for a quiet moment, can replace a snapshot RadioStudio is reading, and reuse a current snapshot when closing. A temporary file left by an interrupted export is removed by a later one. If publishing fails the previous XML remains and WBTunes reports an error; resolve it and restart or change the library to retry.

In RadioStudio Settings, set **iTunes XML library** to that path and refresh. RadioStudio must be able to reach the audio paths in it; WBTunes provides no network sharing for this. RadioStudio's iTunes COM statistics writeback does not write to WBTunes, and a persistent ID is not proof of a live iTunes COM track. Imported iTunes track IDs are retained where unique; duplicate persistent IDs prevent publication instead of silently merging tracks. A versioned RadioStudio integration contract applies listening events idempotently in batches (see [docs/RADIOSTUDIO_INTEGRATION.md](docs/RADIOSTUDIO_INTEGRATION.md)).

WBTunes is the authority for its generated XML: direct edits aren't ingested and are replaced by the next export. Apple smart-playlist criteria aren't recreated in the export; those playlists list their current membership.

## Home Sharing (preview)

Install this version of WBTunes on both computers. On the computer with the music, choose **Sharing → Home Sharing**, select **Start sharing this library**, and copy the connection code. On the other computer, open **Sharing → Home Sharing**, paste the code, and select **Connect**. Pairing is remembered: sharing resumes when WBTunes restarts and the shared library reappears when the computer is reachable; offline libraries leave the sidebar. To disconnect permanently, right-click an online shared library and choose **Disconnect and forget**, or select a computer in the Home Sharing window and choose **Disconnect selected computer**. **Stop sharing** makes your library unavailable until you start it again.

Select a shared library to browse, filter, sort, and play its tracks without changing it. Shared playlist folders aren't displayed.

- **Copy files without importing.** Drag songs or a column-browser selection to the desktop or a folder in Explorer. You can also drag songs from the Home Sharing window. WBTunes verifies each download and names the file using the song title and available track and disc numbers. Neither library changes.
- **Add to your library.** Drag tracks onto the local library or a regular local playlist to copy them into the managed folder, with each copy verified. If a track is already in your library, you can overwrite it, add a new copy, or keep what you have. Copies get today's date as Date Added.

Connections use TLS with a certificate fingerprint contained in the connection code, so treat the whole code as a password and share it only through a trusted channel. WBTunes must be open on both computers, which must be reachable on the local network (firewall access may be needed). There is no internet relay and no router configuration; hostname resolution helps when local IPs change. Pairing credentials are protected for the current Windows user. Tested on one computer over a local network; separate-computer and firewall behavior still need verification.

## Share links

Right-click an album or selected songs and choose **Share…**, or choose **Sharing → Share…** (Ctrl+Shift+S). WBTunes zips the audio files (an album as `01 Title`, `02 Title`… in disc and track order) into `Music/WBTunes/Shared`, and copies a public download link to the clipboard. The link works while this computer is on and WBTunes is open.

Links reach the computer through [Tailscale Funnel](https://tailscale.com/kb/1223/funnel), at its `https://<computer>.<tailnet>.ts.net/wbtunes/…` address, so Tailscale must be installed and signed in. The first share turns Funnel on for WBTunes; if the tailnet doesn't allow Funnel or HTTPS certificates yet, Tailscale opens a page in the browser to allow them. Only zips given a link can be downloaded, each at an address that can't be guessed, and interrupted downloads resume.

**Sharing → Active Shares…** lists each share with its size, date and download count. From there, copy a link again, give a share a password (people opening the link type it before the download starts; changing it signs out anyone who used the old one), show the zip in Explorer, or **Stop sharing**, which ends the link and moves the zip to the Recycle Bin.

## DLNA media server

WBTunes can appear on your home network as a DLNA media server, so players such as Kodi or VLC (on an NVIDIA Shield, a PC or a phone), Windows Media Player and networked receivers can browse the library and play it with album covers. Turn it on in **Preferences → Sharing → DLNA media server**. It is off until you do, and it runs only while WBTunes is open. Players list it as **WBTunes: *library name***; you can change the name there. The same page shows the address it is serving on, any problem with the network ports, and the devices that have connected.

Players see **Music** (Artists, Albums, Genres, Composers and the 200 most recently added albums), **Playlists** (folders, playlists and live smart playlists, in playlist order with repeats kept), and **Audiobooks** and **Voice Memos** when the library has any. Artists and albums follow **Use album artist** and **Group compilations**. Albums are listed alphabetically by title everywhere except Recently Added. A list of more than 500 artists, albums, genres or composers is split into A–Z and # folders, and so is a genre, artist or composer with more than 500 albums, so long lists can be paged through from a remote. Files are sent as they are, without conversion; copy-protected `.m4p` files and songs that aren't on this computer are left out. Playing over DLNA doesn't change play counts.

DLNA has no passwords, so anyone on your home network can browse and play the library while it is on. WBTunes answers only devices on this computer's own private networks (10.x, 172.16–31.x and 192.168.x), never the internet or Tailscale, and its addresses name songs by number, never by file path. The installer allows WBTunes through Windows Firewall on private networks (TCP for the server, UDP 1900 for discovery); public networks stay blocked. Covers are resized once and kept in `Music/WBTunes/DLNA Artwork` (up to 200 MB); requests are logged to `Music/WBTunes/dlna.log`. Search and sorting from the player are not supported yet.

## Updates

WBTunes checks GitHub for a newer release shortly after it opens and every six hours. When there is one, **Update Available** appears at the bottom of the sidebar. **Help → Check for Updates…** checks immediately and answers in the update window: a newer version with its installer size and a **Release notes** button, that you're up to date, or why the check failed. A check that takes longer than half a second shows that it is running and can be canceled. **Download and install** downloads in the background while you keep working (click the sidebar button to see how far it is or to cancel it), verifies the installer's SHA-256 against the release, then asks before closing WBTunes (saving the library as usual), runs the installer silently after a UAC prompt, and reopens WBTunes. If an install fails, WBTunes says so the next time it opens and keeps offering the update. The releases are public, so no sign-in is needed. If `WBTUNES_GITHUB_TOKEN`, `GH_TOKEN` or `GITHUB_TOKEN` is set, or the GitHub CLI is signed in (`gh auth login`), WBTunes sends that sign-in along, which lets it check more often per hour; one GitHub turns down is dropped and the check made without it.

## Keyboard shortcuts

| Shortcut | Does |
|---|---|
| Enter | Play the selected song |
| Space | Play or pause |
| Ctrl+K, or start typing | Floating search |
| Ctrl+Enter | In floating search, play the highlighted result |
| F11 | Now Playing; Esc goes back |
| Alt+F4 | Quit WBTunes from the main window (File → Quit) |
| Left, Right | In Now Playing, seek 5 seconds |
| Ctrl+I | Get Info |
| Ctrl+H | Find and Replace |
| F2 | Edit the title, artist or composer in the list; in the sidebar, rename a playlist |
| Ctrl+C, Ctrl+X, Ctrl+V | Copy, cut and paste songs between playlists |
| Delete | Remove from the playlist, or from the library |
| Ctrl+Shift+S | Share… |
| Ctrl+, | Preferences |
| F1 | WBTunes Help |

## Questions and help

The [FAQ](docs/FAQ.md) answers the questions people ask most. Inside WBTunes, **Help → WBTunes Help** (**F1**) shows the FAQ and this guide, searchable and without needing the internet.

Found a bug, or missing something? **Help → Report a problem…** opens a new [issue](https://github.com/dgoldwas/WBTunes/issues) with your WBTunes and Windows versions filled in.

## Limits

- Some iTunes smart rules and limits can't be translated and remain membership snapshots; see the import log.
- Missing-file relocation and saved encoder presets beyond named conversion settings are not implemented, and not every iTunes display or layout preference is replicated.
- Removing a song from a playlist leaves the library and audio intact; destructive audio deletion happens only through **Remove from library…**.
- ASCII text comparisons use SQLite's NOCASE collation; non-ASCII searching, filtering, and sorting use a culture-aware, case-insensitive collation that may differ from iTunes ordering.
- Physical listening, long sessions, and manual acceptance on a large library remain necessary. See [the investigation](docs/ITUNES-RESEARCH.md) for evidence and remaining work.

## Build and checks

```powershell
dotnet build WBTunes.sln -c Release
dotnet run --project tests/WBTunes.Checks -c Release
dotnet run --project tests/WBTunes.IntegrationChecks -c Release
dotnet run --project src/WBTunes.Audio/Checks/WBTunes.Audio.Checks.csproj -c Release
dotnet run --project tests/PlacementFiles -c Release
./build.ps1 -Zip
```

The integration and audio checks also take `-- --playback --use-sound-device`: that opens the real sound device at volume 0, so they refuse `--playback` alone.

`tests/WBTunes.DesktopChecks` covers the desktop UI. However it is started, it moves to a hidden Windows desktop, stops if Windows says it isn't there, and uses a stand-in clipboard. No check listens outside this computer. `tests/check-version.checks.ps1` covers the version rule the build scripts apply. The ZIP builder writes forward-slash entry paths and verifies them. Test fixtures use temporary audio and database files; the large-library check reads the existing XML into a disposable database. The first launch after an upgrade that adds indexes builds them, which can take time and enlarge the database on large libraries; later edits keep them current.

For local diagnostics, run `dotnet run --project src/WBTunes.Cli -- benchmark-search DATABASE SEARCH_TERM` against a disposable database copy. It reports summary, track-page, and facet timings on the first and second runs without flushing the OS disk cache. SQLite connections that modify the WBTunes database must register its `WBTUNES_NOCASE` collation.

## License

WBTunes is made by [Warm Butter Design](https://warmbutter.com) and released under the [MIT License](LICENSE): use it, change it and share it freely, keeping the copyright notice. It comes with no warranty. The components it includes keep their own licenses; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
