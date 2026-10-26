# WBTunes 0.3.22 — Windows development preview

A native Windows audio-library manager built around an indexed SQLite database, an iTunes XML importer, and local FFmpeg audio services. No iTunes installation is needed to run WBTunes.

## Run

Open `artifacts/WBTunes-0.3.22-win-x64/WBTunes.exe` after running `./build.ps1`, or run `WBTunes.exe` from an extracted portable ZIP. The published application includes .NET. Development requires the .NET 8 SDK and Windows.

Playback, metadata reading, and conversion require **ffmpeg.exe and ffprobe.exe**. WBTunes searches `tools/` beside the application, the application folder, then PATH. Alternatively set `WBTUNES_FFMPEG` and `WBTUNES_FFPROBE` to explicit executable paths. These are already installed on the development computer. They are not bundled with the application.

The default database, settings, import backups, and organization journals are in your Windows Music folder under `WBTunes`. The default managed audio folder is `Music/WBTunes/Media`, and new installations copy added audio there by default. On first launch, an existing `%LOCALAPPDATA%/WBTunes` library is copied to the new location using a SQLite backup; the original is retained. Existing managed-folder preferences and audio locations stay unchanged. Preferences → Advanced provides controls to run the old per-user uninstaller and to move unchanged, verified old library data to the Recycle Bin; cleanup is blocked when the current library still references files there. If a library database already exists in the Music folder it is used without overwriting it. Use `WBTunes.exe --data C:/some/separate/folder` for an isolated library. Copy the database using Preferences → Advanced → Back up library database, not by copying a live WAL database file on its own.

## Use

- Import iTunes XML imports the exported audio tracks and playlist folders, retaining track persistent IDs, ratings, counts, dates, grouping, sort fields, and unknown metadata. It reads the XML and references existing audio files; it does not move them. Reimport preserves local edits and play increments.
- Browse by genre, artist or album artist, album, composer, grouping, year, rating, play count, and media kind. Choose which browser fields to show; each “All” row reports the number of available nonblank values under that field. “Use album artists” groups by Album Artist and falls back to Track Artist where Album Artist is blank; “Group compilations” collects tracks marked as compilations under one Compilations entry. Select multiple values within one field (OR) and combine fields (AND). Drag the dividers between browser fields to adjust their widths; widths persist. Search combines with filters and has a field selector for title, artist, album, genre, composer, comments, location, and more. Click a column heading to sort and click it again to reverse the order; arrows show the active sort. Shift-click adds sort columns. Right-click a column header to toggle visible columns directly; right-click rows for track actions. Drag headings to rearrange them. Track and disc columns can display values such as `3 of 28` and `2 of 3`. Column order, widths, visibility, browser selections, search field/text, sort, grouping, window size, album-artist preference, and volume persist. The summary reports matching track count, catalog file size, total play length, and playlist count. Each track can show its file size. The table displays 500 tracks at a time; group headings include counts across the full matching result.
- Create playlists/folders and drag selected tracks onto a regular playlist, or use the table context menu. Imported playlist order and repeated occurrences are retained. Context-menu removal and up/down movement target individual occurrences. The sidebar context menu renames or deletes the selected playlist/folder.
- Create a smart playlist from the active browser/search filters plus rating/play-count ranges and exact-match title, artist, album artist, album, genre, composer, or grouping rules. Imported iTunes smart playlists show their last exported membership; original binary criteria are retained but are not evaluated.
- Select tracks and use Edit details (Ctrl+I) to write common metadata tags to the selected audio files and update the WBTunes catalog. Batch edits apply changed fields only; “Part of a compilation” is a checkbox and supports mixed selections. Compilation flags are written to supported ID3, MP4, and Vorbis comment tags. Play count, skip count, rating, and playback dates remain WBTunes catalog values. Tag support depends on the container and file access permissions.
- Artwork… opens the current cover image and accepts image files by drag-and-drop or file picker. Apply writes the front-cover image into every selected audio file; Remove artwork clears embedded pictures. The current track cover appears in the player bar.
- Select a track and press Enter or Play. Player controls include seek, volume, previous/next, shuffle without immediate repeats, and repeat track. The track list uses compact rows. The core library name can be changed in Preferences and stays above playlists in the sidebar.
- Preferences uses General, Playback, Files, and Advanced tabs for the library name, playback device and volume, managed/import and conversion folders, and database backup/data-folder access. Play-history policy is documented below.
- Importing XML, adding audio, and consolidating the library show a progress panel with elapsed time and an estimated remaining time when a total is available. Folder scanning and other phases with unknown totals show indeterminate progress.
- Import audio files or recursively scan a folder. Folder import skips reparse points, ignores inaccessible directories, reports duplicates, and continues after per-file errors.
- Convert creates and imports MP3, AAC, FLAC, ALAC, WAV, or AIFF. Defaults are MP3 320 kb/s, AAC 256 kb/s and WAV/AIFF 24-bit; the conversion dialog accepts supported bitrate, sample-rate, channel, and bit-depth settings. Original audio is retained. Protected DRM files cannot be converted. Conversion and organization have a Cancel operation button; previously completed work is retained.
- File → Consolidate Library copies the entire catalog into the managed music folder, independent of the current selection and filters. Files are organized by album artist/album and track number, verified before library locations change, and originals are retained. Missing files are skipped and reported; completed work remains if canceled.
- Organize files previews `Album Artist/Album/[disc-]track Title.ext` destinations, copies and verifies audio, updates WBTunes locations, and retains originals. Preferences can enable organized copies for future audio imports. XML imports keep their source paths.

## Library XML and RadioStudio

WBTunes automatically writes `WBTunes Library.xml` in its library data folder (`Music/WBTunes` by default) on startup, after committed library changes while it is open, and when it closes. The output is an iTunes-style property list with track IDs, metadata, file URLs, folder hierarchy, ordered playlists, and current membership for WBTunes smart playlists. The file is written to a temporary file and atomically replaced. If publishing fails, the previous XML remains and WBTunes reports an error; resolve it and restart or make another library change to retry.

In RadioStudio Settings, set **iTunes XML library** to the generated XML path and refresh the library. RadioStudio must be able to access the audio paths in that file; this feature does not provide network sharing or transfer. RadioStudio's iTunes COM statistics writeback does not write to WBTunes. WBTunes persistent IDs are not proof of a live iTunes COM track. Imported iTunes track IDs are retained where unique; duplicate persistent IDs prevent publication rather than silently merging tracks.

WBTunes remains the authority for its own generated XML. Changes made directly to that file are not automatically ingested and will be replaced by the next export. Use File → Import external iTunes/WBTunes XML to import another library manually; reimport is additive and preserves local edits, and WBTunes rejects importing its own generated snapshot to prevent duplicate tracks. Imported Apple smart-playlist criteria are not recreated by this export; playlists contain their current membership.

## Migration and parity limits

This is a working first implementation, not yet an iTunes feature-parity release. See [the investigation](docs/ITUNES-RESEARCH.md) for evidence and remaining work. In particular:

- Imported smart playlists are membership snapshots. Apple’s opaque binary criteria are preserved but not decoded or evaluated; full nested rules, time/size limits, and dependent playlists are not implemented.
- Automatic moves/renames after metadata edits, missing-file relocation, saved encoder presets, are not implemented.
- Groups are still displayed within each 500-track page, although their headings report counts across the complete filtered result. Not all iTunes display/layout preferences are replicated.
- Removing a track from a playlist leaves the library and audio intact. There is no destructive audio-delete workflow.
- Physical listening, long sessions, and manual acceptance on a large library remain necessary.

The player increments a count at natural completion after listening for half the track duration or four minutes, whichever is shorter. Seeking past audio does not count as listening, and stopping does not count as completion. Stable playback identities prevent delayed completion events from incrementing a newly selected track. This is an explicit WBTunes policy; Apple's internal threshold was not established by this investigation.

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

Run `artifacts/WBTunes-0.3.22-Setup.exe` to install in Program Files (administrator approval is required). The installer includes the .NET runtime, creates a Start menu shortcut and offers a desktop shortcut. Uninstalling leaves your library data in `Music/WBTunes`. This preview installer does not include FFmpeg or FFprobe; install them separately as described above on every computer. Home Sharing is not implemented yet.

To build the installer, install Inno Setup 6 and run `./build-installer.ps1`; pass `-Compiler` if ISCC.exe is installed somewhere other than the per-user default.
