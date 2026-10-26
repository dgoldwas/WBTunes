# WBTunes 0.1 — Windows development preview

A native Windows audio-library manager built around an indexed SQLite database, an iTunes XML importer, and local FFmpeg audio services. No iTunes installation is needed to run WBTunes.

## Run

Open `artifacts/WBTunes-0.1.0-win-x64/WBTunes.exe` after running `./build.ps1`. The published application includes .NET. Development requires the .NET 8 SDK and Windows.

Playback, metadata reading, and conversion require **ffmpeg.exe and ffprobe.exe**. WBTunes searches `tools/` beside the application, the application folder, then PATH. Alternatively set `WBTUNES_FFMPEG` and `WBTUNES_FFPROBE` to explicit executable paths. These are already installed on the development computer. They are not bundled with the application.

The default database, settings, import backups, and organization journals are in `%LOCALAPPDATA%/WBTunes`. Use `WBTunes.exe --data C:/some/separate/folder` for an isolated library. Copy the database using Library settings → Back up library database, not by copying a live WAL database file on its own.

## Use

- Import iTunes XML imports the exported audio tracks and playlist folders, retaining track persistent IDs, ratings, counts, dates, grouping, sort fields, and unknown metadata. It reads the XML and references existing audio files; it does not move them. Reimport preserves local edits and play increments.
- Browse by genre, artist or album artist, album, composer, and grouping. Search combines with filters. Click column headings to sort; Shift-click adds sort columns. Rearrange columns by dragging them; Library settings controls visible columns. Column order, widths, visibility, window size, album-artist preference, and volume persist. The table displays 500 tracks at a time, with grouping within the displayed page.
- Create playlists/folders and drag selected tracks onto a regular playlist, or use the table context menu. Imported playlist order and repeated occurrences are retained. Context-menu removal and up/down movement target individual occurrences. The sidebar context menu renames or deletes the selected playlist/folder.
- Create a smart playlist from the active browser/search filters plus rating/play-count rules. Imported iTunes smart playlists show their last exported membership; original binary criteria are retained but are not evaluated.
- Edit details changes WBTunes metadata. Batch edits apply only changed fields. This preview does not write tags into audio files.
- Select a track and press Enter or Play. Player controls include seek, volume, previous/next, shuffle, and repeat track. Play-history policy is documented below.
- Convert creates and imports MP3, AAC, FLAC, ALAC, WAV, or AIFF. Defaults are MP3 320 kb/s, AAC 256 kb/s and WAV/AIFF 24-bit; the conversion dialog accepts supported bitrate, sample-rate, channel, and bit-depth settings. Original audio is retained. Protected DRM files cannot be converted. Conversion and organization have a Cancel operation button; previously completed work is retained.
- Organize files previews `Album Artist/Album/[disc-]track Title.ext` destinations, copies and verifies audio, updates WBTunes locations, and retains originals. Library settings can enable organized copies for future audio imports. XML imports keep their source paths.

## Migration and parity limits

This is a working first implementation, not yet an iTunes feature-parity release. See [the investigation](docs/ITUNES-RESEARCH.md) for evidence and remaining work. In particular:

- Imported smart playlists are snapshots. Full nested iTunes rules, time/size limits, and dependent playlists are not implemented.
- Automatic moves/renames after metadata edits, audio tag writing, missing-file relocation, album artwork, saved encoder presets, and full iTunes XML export are not implemented.
- Grouping applies to the current page. The browser currently selects one value per category. Not all iTunes display/layout preferences are replicated.
- Removing a track from a playlist leaves the library and audio intact. There is no destructive audio-delete workflow.
- Physical listening, long sessions, and manual acceptance on a large library remain necessary.

The player increments a count at natural completion after listening for half the track duration or four minutes, whichever is shorter. Seeking past audio does not count as listening, and stopping does not count as completion. Stable playback identities prevent delayed completion events from incrementing a newly selected track. This is an explicit WBTunes policy; Apple's internal threshold was not established by this investigation.

Conversion copies file-container-supported tags and preserves the original WBTunes catalog metadata on the new track. WAV and some other containers cannot embed every iTunes tag. Converted versions start with zero plays. Reimports are additive: tracks absent from a later XML export are retained. Local metadata edits and playlist changes take precedence over later exports. Search and browser case folding currently follow SQLite's ASCII NOCASE behavior.

## Build and checks

```powershell
dotnet build WBTunes.sln -c Release
dotnet run --project tests/WBTunes.Checks -c Release
dotnet run --project tests/WBTunes.IntegrationChecks -c Release -- --playback
dotnet run --project src/WBTunes.Audio/Checks/WBTunes.Audio.Checks.csproj -c Release -- --playback
./build.ps1 -Zip
```

The ZIP builder explicitly writes forward-slash entry paths and verifies them. Test fixtures use temporary audio/database files. The large-library check reads the existing XML and uses a disposable database.
