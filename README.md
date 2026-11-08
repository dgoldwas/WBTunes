# WBTunes 0.3.68 — Windows development preview

A native Windows audio-library manager built around an indexed SQLite database, an iTunes XML importer, and local FFmpeg audio services. No iTunes installation is needed to run WBTunes.

## Run

Open `artifacts/WBTunes-0.3.68-win-x64/WBTunes.exe` after running `./build.ps1`, or run `WBTunes.exe` from an extracted portable ZIP. The published application includes .NET and the pinned LGPL shared FFmpeg build. Development requires the .NET 8 SDK and Windows.

Playback, metadata reading, and conversion use the FFmpeg and FFprobe programs bundled in `tools/`. WBTunes searches that folder first; `WBTUNES_FFMPEG` and `WBTUNES_FFPROBE` environment variables can override the bundled executables when explicitly set. The installer includes the LGPL license and build/source details for its pinned FFmpeg build.

The desktop UI uses per-monitor DPI awareness and sizes album thumbnails for the display scale. Changes to artwork made outside WBTunes may require restarting the app to clear its in-memory cover cache.

The default database, settings, import backups, and organization journals are in your Windows Music folder under `WBTunes`. The default managed audio folder is `Music/WBTunes/Media`, and new installations copy added audio there by default. On first launch, an existing `%LOCALAPPDATA%/WBTunes` library is copied to the new location using a SQLite backup; the original is retained. Existing managed-folder preferences and audio locations stay unchanged. Preferences → Advanced provides controls to run the old per-user uninstaller and to move unchanged, verified old library data to the Recycle Bin; cleanup is blocked when the current library still references files there. If a library database already exists in the Music folder it is used without overwriting it. Use `WBTunes.exe --data C:/some/separate/folder` for an isolated library. Copy the database using Preferences → Advanced → Back up library database, not by copying a live WAL database file on its own.

## Use

- Import iTunes XML imports the exported audio tracks and playlist folders, retaining track persistent IDs, ratings, counts, dates, grouping, sort fields, and unknown metadata. It reads the XML and references existing audio files; it does not move them. Reimport preserves local edits and play increments.
- Browse by genre, artist or album artist, album, composer, grouping, year, rating, play count, and media kind. Choose which browser fields to show; each “All” row reports the number of available nonblank values under that field. “Use album artists” groups by Album Artist and falls back to Track Artist where Album Artist is blank; “Group compilations” collects tracks marked as compilations under one Compilations entry. Select multiple values within one field (OR) and combine fields (AND). Drag the dividers between browser fields to adjust their widths; widths persist. Search matches every word in any order, combines with filters, and has a field selector for title, artist, album, genre, composer, comments, location, and more. Click a column heading to sort and click it again to reverse the order; arrows show the active sort. Shift-click adds sort columns. Right-click a column header to toggle visible columns directly; right-click rows for track actions. Drag headings to rearrange them. Track and disc columns can display values such as `3 of 28` and `2 of 3`. Column order, widths, visibility, browser selections, search field/text, sort, grouping, window size, album-artist preference, and volume persist. The summary reports matching track count, catalog file size, total play length, and playlist count. Each track can show its file size. The table displays 500 tracks at a time; group headings include counts across the full matching result.
- Use **Recently Added**, **Songs**, and **Albums** in the left sidebar to switch library views. Recently Added shows album covers newest first using the earliest Date Added value among each album's tracks. Albums use larger cover art and follow the app’s Light or Dark mode; album pages retain Play and Shuffle actions. The Albums view opens automatically once after upgrading so the new layout is easy to find. Choose **Songs** for the detailed table. Use **Views → Column browser** to show or hide the filter browser; it is hidden by default in Albums and visible by default in Songs. The view follows the active search and browser filters, supports album/artist, album-title, track-count, and year sorting, and remembers its view, artist selection, page, and sort. Album pages show artwork or a missing-art placeholder and tracks in disc/track order, with Play album and Shuffle album actions. When a playlist is selected in the sidebar, its Playlist tab shows ordered occurrences, including repeats, 60 at a time, with Play playlist and Shuffle playlist actions. Playlist folders remain in the sidebar, and playlist editing and drag/drop are available in Songs view. Album and artist pages currently browse the local library; shared libraries remain in the Songs view. Artwork changes refresh the visible album and artist browser.
- Choose **Discover**, under Albums in the sidebar, for picks from the whole local library based on what you've played and when; it ignores the song list's search and filters. It shows the album you played last with Play and Shuffle, a button that shuffles every song with no plays, and shelves of albums: recently played; never played; ones you know (at least three songs and half the album heard) but haven't played in over three years; ones whose earliest song was added on today's date in an earlier year; and recently added. Albums are grouped as in the Albums view, and albums with no name are left out. The never-played and haven't-heard shelves pick at random but stay the same all day; **Deal again** draws another set and **Shuffle these** shuffles the songs of a shelf's albums together. Click an album to open it in the song list in track order, or hover over its cover to play it. Discover reads every album when it opens (about two seconds on a 320,000-song library) and again after the library changes, showing its previous picks meanwhile. WBTunes never opens on Discover: it opens on Songs or Albums, whichever you used last.
- Create playlists/folders and drag selected tracks onto a regular playlist, or use the table context menu. Imported playlist order and repeated occurrences are retained. Context-menu removal and up/down movement target individual occurrences. The sidebar context menu renames or deletes the selected playlist/folder.
- Create a smart playlist from the active browser/search filters plus rating/play-count ranges and exact-match title, artist, album artist, album, genre, composer, or grouping rules. Supported imported iTunes smart playlists use editable, live rules; unsupported criteria retain their last exported membership.
- Select tracks and use Edit details (Ctrl+I) to write common metadata tags to the selected audio files and update the WBTunes catalog. Batch edits apply changed fields only; “Part of a compilation” is a checkbox and supports mixed selections. Compilation flags are written to supported ID3, MP4, and Vorbis comment tags. Play count, skip count, rating, and playback dates remain WBTunes catalog values. Tag support depends on the container and file access permissions.
- Artwork… opens the current cover image and accepts image files by drag-and-drop or file picker. Apply writes the front-cover image into every selected audio file; Remove artwork clears embedded pictures. The current track cover appears in the player bar.
- Select a track and press Enter or Play. Player controls include seek, volume, previous/next, shuffle without immediate repeats, and repeat track. The track list uses compact rows. The core library name can be changed in Preferences and stays above playlists in the sidebar.
- Preferences uses General, Playback, Files, and Advanced tabs for the library name, playback device and volume, managed/import and conversion folders, and database backup/data-folder access. Play-history policy is documented below.
- Importing XML, adding audio, and consolidating the library show a progress panel with elapsed time and an estimated remaining time when a total is available. Folder scanning and other phases with unknown totals show indeterminate progress.
- Import audio files or recursively scan a folder. Folder import skips reparse points, ignores inaccessible directories, reports duplicates, and continues after per-file errors.
- Convert creates and imports MP3, AAC, FLAC, ALAC, WAV, or AIFF. Defaults are MP3 320 kb/s, AAC 256 kb/s and WAV/AIFF 24-bit; the conversion dialog accepts supported bitrate, sample-rate, channel, and bit-depth settings. Original audio is retained. Protected DRM files cannot be converted. Conversion and organization have a Cancel operation button; previously completed work is retained.
- File → Consolidate Library moves the entire catalog into the managed music folder, independent of the current selection and filters. Files are organized by album artist/album and track number. WBTunes verifies each copy and updates the library before removing the old file; it never deletes historical source locations or other copies. Changed files or files still referenced by another library entry are retained and reported. Missing files are skipped; completed work remains if canceled.
- Organize files previews `Album Artist/Album/[disc-]track Title.ext` destinations, verifies each new file, and updates WBTunes locations. Files already inside the chosen folder are moved; files from elsewhere are copied and the originals kept. Editing an artist, album artist, album, track number, disc number, or compilation setting moves files inside the managed folder automatically. Preferences can enable organized copies for future audio imports. XML imports keep their source paths.

## Library XML and RadioStudio

WBTunes automatically writes `WBTunes Library.xml` in its library data folder (`Music/WBTunes` by default) on startup, after committed library changes while it is open, and when it closes. The output is an iTunes-style property list with track IDs, metadata, file URLs, folder hierarchy, ordered playlists, and current membership for WBTunes smart playlists. The file is written to a temporary file and atomically replaced. If publishing fails, the previous XML remains and WBTunes reports an error; resolve it and restart or make another library change to retry.

In RadioStudio Settings, set **iTunes XML library** to the generated XML path and refresh the library. RadioStudio must be able to access the audio paths in that file; this feature does not provide network sharing or transfer. RadioStudio's iTunes COM statistics writeback does not write to WBTunes. WBTunes persistent IDs are not proof of a live iTunes COM track. Imported iTunes track IDs are retained where unique; duplicate persistent IDs prevent publication rather than silently merging tracks.

WBTunes remains the authority for its own generated XML. Changes made directly to that file are not automatically ingested and will be replaced by the next export. Use File → Import external iTunes/WBTunes XML to import another library manually; reimport is additive and preserves local edits, and WBTunes rejects importing its own generated snapshot to prevent duplicate tracks. Imported Apple smart-playlist criteria are not recreated by this export; playlists contain their current membership.

## Migration and parity limits

This is a working first implementation, not yet an iTunes feature-parity release. See [the investigation](docs/ITUNES-RESEARCH.md) for evidence and remaining work. In particular:

- Some iTunes smart rules and limits cannot be translated and remain membership snapshots; see the import log for details.
- Automatic moves/renames after metadata edits, missing-file relocation, saved encoder presets, are not implemented.
- Groups are still displayed within each 500-track page, although their headings report counts across the complete filtered result. Not all iTunes display/layout preferences are replicated.
- Removing a track from a playlist leaves the library and audio intact. There is no destructive audio-delete workflow.
- Physical listening, long sessions, and manual acceptance on a large library remain necessary.

The player increments a count whenever a track plays to its natural end, including after scrubbing to the end and letting it finish into the next track or the end of the queue. Next, Stop, and starting another track do not count as completion. Right-click selected tracks and choose **Increase play count…** or **Reduce play count…** to adjust their totals by hand; reductions stop at zero. Stable playback identities prevent delayed completion events from incrementing a newly selected track. This is an explicit WBTunes policy; Apple's internal threshold was not established by this investigation.

Conversion copies file-container-supported tags and preserves the original WBTunes catalog metadata on the new track. WAV and some other containers cannot embed every iTunes tag. Converted versions start with zero plays. Reimports are additive: tracks absent from a later XML export are retained. Local metadata edits and playlist changes take precedence over later exports. ASCII text comparisons use SQLite's NOCASE collation; non-ASCII search/filter and sorting use a culture-aware, case-insensitive collation, which may differ from iTunes ordering.

## Build and checks

```powershell
dotnet build WBTunes.sln -c Release
dotnet run --project tests/WBTunes.Checks -c Release
dotnet run --project tests/WBTunes.IntegrationChecks -c Release -- --playback
dotnet run --project src/WBTunes.Audio/Checks/WBTunes.Audio.Checks.csproj -c Release -- --playback
./build.ps1 -Zip
```

The ZIP builder explicitly writes forward-slash entry paths and verifies them. Test fixtures use temporary audio/database files. The large-library check reads the existing XML and uses a disposable database.

## Windows installer (preview)

Run `artifacts/WBTunes-0.3.68-Setup.exe` to install in Program Files (administrator approval is required). The installer includes the .NET runtime, creates a Start menu shortcut and offers a desktop shortcut. Uninstalling leaves your library data in `Music/WBTunes`. The installer includes FFmpeg and FFprobe.

To build the installer, install Inno Setup 6 and run `./build-installer.ps1`; pass `-Compiler` if ISCC.exe is installed somewhere other than the per-user default.


## Home Sharing (preview)

Install this version of WBTunes on both computers. On the computer with the music, choose **File > Home Sharing**, select **Start sharing this library**, and copy its connection code. Give the code only to someone you trust. On the other computer, open **File > Home Sharing**, paste the code and select **Connect**. Pairing is remembered: sharing resumes when WBTunes restarts, and the shared library reappears automatically when the computer becomes reachable. Offline libraries disappear from the sidebar. To disconnect permanently, right-click an online shared library and choose **Disconnect and forget**, or select an online or offline computer in the Home Sharing window and choose **Disconnect selected computer**. **Stop sharing** makes your library unavailable until you start it again. WBTunes must be open on both computers. The first connection still requires a code; computers must be reachable on the local network (or a network that routes between them), and firewall access may be needed. This does not provide an internet relay or configure routers. Hostname resolution helps when local IP addresses change. Pairing credentials are protected for the current Windows user.

Select a shared library to browse, filter, sort, and play its tracks without changing it. Drag tracks onto the local library or a regular local playlist to copy them into the managed music folder. Copies are verified; an already imported track is reused when added to another playlist. Shared playlist folders are not currently displayed in the sidebar.

Connections use TLS with a certificate fingerprint contained in the connection code. Treat the entire code as a password and share it through a trusted channel. The preview has been tested on one computer using a local network connection; separate-computer and firewall behavior still need verification.

## Smart playlists and XML imports

Smart playlists support nested all/any groups. iTunes XML imports support a subset of text, numeric, date, media-kind, and playlist-membership rules, including references to supported smart playlists. Music and Audiobooks categories use the exported iTunes category membership lists; newly added local audio is treated as Music. If a smart playlist uses unsupported fields, limits, or references, WBTunes retains its last exported membership instead of guessing. The import log in `Music/WBTunes/Import Logs` identifies unsupported rules and skipped entries. Importing the same library again preserves local edits, and tracks with matching source identities or file locations reuse existing tracks. Differing regular playlists are kept as labeled imported duplicates; supported old smart snapshots upgrade to editable rules. These checks do not identify all duplicate audio files with different paths.

## Conversion presets

Select tracks and choose **Convert** to open the format-aware settings window. Choose a format, rate control, sample rate, channels, and any supported lossless bit depth; save named settings with **Save preset**. The built-in AAC/M4A 192 kbps (VBR) preset uses FFmpeg's native AAC encoder in average-bitrate VBR mode (`-aac_rc abr`) to target 192 kbps while varying bitrate with the audio. The bundled FFmpeg build supports this mode. If you explicitly override FFmpeg with an older build, WBTunes reports a clear compatibility error rather than silently writing CBR audio. Conversion retains the originals and imports the new files into WBTunes.

Resize a song-list column by dragging the visible boundary in its header. Double-click the boundary to fit, or right-click the header and choose **Set Column Width** or **Auto Size Column**.

## Player and display

Start typing in any view, or press Ctrl+K, to open floating search: artists, albums, songs and playlists appear as you type, from an in-memory index of the whole library. Enter or a click shows the highlighted result in the song list (a song opens in its album with the song selected, and a playlist opens), Ctrl+Enter or Ctrl+click plays it (an artist shuffles), and Esc closes. A section with more results than it shows ends in a "Show all" row. Typing still goes to a focused text box, pulldown or filter list. Turn it off with **Edit > Preferences > General > Use floating search**, which also releases the index's memory.

While a song plays, click its cover in the player, the expand button beside it, **View > Now Playing**, or press F11 to open the full-window Now Playing stage. It shows the cover at full size, a backdrop and accent colour taken from that cover, the song's waveform as the seek bar, and an Up Next list you can click. Space plays or pauses, the left and right arrows seek 5 seconds, and Esc returns to the library while the music continues. Waveforms are decoded with FFmpeg when a song first appears on the stage and kept in memory for the last 12 songs; if a file can't be decoded, the bar is flat and still seeks. Animations follow the Windows "Show animations" setting.

Drag the playback-position handle to seek, or click the bar to jump to a position. The speaker button toggles mute without changing the volume slider. Choose **View > Dark mode** to switch themes; WBTunes remembers the setting. When the song list is grouped, click a group heading to collapse or expand it. Grouping applies to the currently loaded page of tracks.

When the song list is sorted by album or album artist and **Group by** is None, each album is shown as a block: a heading with the album, artist, year, song count and length, and the album's cover in the first column beside its songs. Hover over a cover for Play and Shuffle, which play the album's songs that the list shows, in disc and track order; click a cover to select those songs. Covers are read from each album's first song as albums scroll into view and shrink to fit short albums. The heading totals cover the whole filtered album even when the 500-song page splits it, and a split album's heading repeats on the next page. The playing song is shown in bold, and its album's heading has a speaker icon. Shared libraries keep the plain list. Turn the blocks off with **View > Album artwork in song list**. Sorting by album orders same-named albums by album artist, and sorting by album artist orders each artist's albums by name, so every album stays together in disc and track order.


To remove music, right-click selected songs and choose **Remove from library**. You can keep their audio files or delete the current files after a warning. Local files are sent to the Recycle Bin when available; network files may be deleted permanently. Historical source paths and files still used by other library tracks are not deleted. Removing tracks also removes their playlist occurrences.


Each library or playlist remembers its own sort order; new views default to album order. In a regular playlist, click **Playlist Order** and drag selected rows above or below another row to rearrange occurrences. Drag a playlist or folder onto a playlist folder to organize the sidebar, or onto empty sidebar space to move it to the root.


Drag audio files or folders from Windows Explorer onto the library, the song list, or a regular playlist. Folders are scanned recursively; existing library tracks are reused and can still be added to the target playlist. New files follow the managed-music-folder preference, and the originals remain in place. Smart playlists cannot accept manual drops. Drop import details are recorded in `Music/WBTunes/Import Logs`.

Converted audio is always organized in the configured managed music folder, even when copying newly imported audio is disabled. Successful conversions remove their temporary staging files; original audio is retained.

### Search performance

WBTunes maintains a SQLite trigram index for eligible text searches, and falls back to the original matching rules for short, Unicode, punctuation-sensitive, and other unsupported searches. The first launch after upgrading builds this index and common sort indexes; this can take time and increase database size on large libraries. Subsequent edits keep the index current. Browser facet results are cached until the database changes, and searches superseded by typing are cancelled.

For local diagnostics, run `dotnet run --project src/WBTunes.Cli -- benchmark-search DATABASE SEARCH_TERM` against a disposable database copy. The first and second runs report summary, track-page, and facet timings; they do not flush the OS disk cache. A first invocation on an older database upgrades its schema and builds the indexes. SQLite connections that modify the WBTunes database must register its `WBTUNES_NOCASE` collation.
