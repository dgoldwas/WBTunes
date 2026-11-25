# Validation — 2026-10-26

WBTunes 0.1 development preview, Windows x64, .NET SDK 8.0.427, installed FFmpeg 9.0.1.

The 0.3.5 feature work adds database size and field-level edit-provenance migrations, multi-select browsing, grouping counts, audio-folder import, configurable output devices, and recent-play shuffle avoidance. Version 0.3.6 adds resizable, persistent Column Browser panes and rounded controls. Version 0.3.7 preserves only still-visible track selections after a filter/page refresh. Version 0.3.8 adds exact-match text rules to native smart playlists. Version 0.3.9 makes browser splitters visible with a subtle divider and purple hover feedback after direct visual comparison with iTunes. Version 0.3.10 expands the splitter's hit target to the full divider width while retaining a narrow visual guide. Version 0.3.11 uses the WBTunes purple selection color in the track table. Version 0.3.12 adds contextual distinct-value counts to each Column Browser “All” row. `dotnet build WBTunes.sln -c Release` succeeded with 0 warnings and 0 errors for 0.3.12. Historical automated checks below describe the earlier implementation and were not rerun for these additions.

Current preview: `artifacts/WBTunes-0.3.12-win-x64.zip`, 73,893,727 bytes and 490 entries. `./build.ps1 -Zip` completed, and an entry enumeration found no backslash paths. The desktop was restarted against the existing local WBTunes database; its full-library summary rendered 321,031 tracks, 1.2 TB, and 14,290 hours. The live Column Browser shows contextual counts such as Genre `All (59)`, Artist `All (15,710)`, and Album `All (13,432)`; blanks remain a separate facet value and are excluded from those counts. Direct screenshots compared live iTunes and WBTunes windows; browser columns are balanced and show a visible divider, and selected table rows use the purple accent. Hover state and manual drag persistence were not verified. This is not a full UI, playback, or import acceptance run.

## Automated checks

- 34 library checks passed: XML migration/exclusions, URL escaping and Unicode paths, metadata/history, search escaping, cascading facets, playlist hierarchy/order/duplicates, raw smart data, reimport preservation, mandatory smart-rule composition, occurrence removal/reorder, folders, deduplication, rollback/cancellation, consistent backup, non-destructive playlist removal, album-artist/composer sort overrides, compound order, queue order, and idempotent legacy-schema migration preserving edits/counts/membership.
- 39 audio checks passed: six real conversions of synthetic audio with duration and title/artist validation, explicit bitrate/rate/channels/bit depth and metadata overrides, invalid setting rejection, source and collision protection, cancellation, Windows path sanitization, compilation layout, verified organization copies, journal, managed-root boundaries and muted Windows output playback/pause/resume/stop.
- 17 integration checks passed: converted metadata and duration in SQLite, deduplication, organized paths preserving playlist identity, retained source files, immutable completion identity and count eligibility, delayed completion/new-selection race, paused seeking, seek-to-end eligibility, manual stop and invalid decoder input.
- Lightweight queue follow-up checks passed: duplicate occurrences, page independence, display/queue ordering, mandatory smart filters, indexed track retrieval.

## Existing library

Read-only input: `C:/Users/Dan/Music/iTunes/iTunes Music Library.xml`, 516,836,614 bytes.

The independent disposable import check created **321,031 audio tracks** and **32 playlist/folder entries** (29 playlists and 3 folders); 1,178 non-audio entries were excluded. Import completed in 96.13 seconds; first sorted 500-track page in 507 ms. The resulting database was about 441 MiB. The disposable test database was removed.

A separate initial WBTunes database was then populated in `%LOCALAPPDATA%/WBTunes/library.db` in 87.88 seconds with matching counts. This is a new database; original iTunes files and audio were not modified. No production audio was converted or organized during validation.

## Desktop observation

The actual native window was inspected with the full imported library. The five browser panes and folder hierarchy rendered. A column-virtualization rendering issue was found and corrected by retaining row virtualization and disabling column virtualization for the 16-column table. Searching `Robin and Marian` returned 88 tracks and corresponding narrowed browser values. Selecting the imported `00_Driving 1` playlist returned its 203 tracks, matching the observed iTunes playlist count.

The self-contained x64 release was subsequently launched successfully against the existing WBTunes database, applying its sort-field schema upgrade. The full 321,031-track count remained intact. The published application occupies roughly 165 MiB of working memory at rest in this observed run; this is a point-in-time observation, not a peak-memory or endurance guarantee. Column headings, real track rows, transport, search label and album-artist preference rendered in the packaged application.

Release package: `artifacts/WBTunes-0.1.0-win-x64.zip`, initially 73,627,877 bytes, 489 entries. ZIP entries were enumerated and verified to contain no backslash paths. FFmpeg/ffprobe remain external dependencies.

## Remaining acceptance

No physical listening assessment has been completed. Extended sessions, unusual device/driver output, UI workflows that edit a large real library, full iTunes smart criteria, Unicode collation parity, and automatic metadata-driven folder renaming are not verified or implemented as full parity. Custom conversion settings have synthetic backend checks; their complete desktop workflow still needs acceptance. See README and the research report for current limits.


## 0.3.23 preview checks

- Core checks cover nested smart rules, supported iTunes rule decoding, dynamic playlist references, XML import aliases, and import logs. The large-library check read the existing iTunes XML into a temporary database: 321,031 audio entries processed, 320,945 unique tracks, 86 matched existing locations, 1,178 non-audio entries excluded, and 32 playlist/folder entries.
- An initial audit of the user's 32 playlist definitions found smart entries requiring media-kind rules, limits, or references to missing/unsupported playlists. Music and Audiobooks category membership and audio-only handling of video categories were subsequently added; a full-library check after Music/Audiobooks support but before video-category support still found zero fully decoded live playlists. After correcting the text-rule offset and adding video-category support, a fixture containing the user's 32 playlist definitions and synthetic category memberships produced nine live smart playlists and nine snapshots; the complete library was not imported again with those final changes. Unsupported rules and unavailable category membership still remain snapshots. This is not full iTunes smart-rule parity.
- Integration checks use synthetic audio and temporary libraries to exercise verified consolidation, historical-source protection, changed/shared original retention, secure Home Sharing on loopback, certificate/secret rejection, and no-overwrite behavior. Separate computers, Windows Firewall, and physical playback interactions still require acceptance testing.
- Desktop checks exercise the seek thumb, mute toggle, theme switching, collapsible group headers, column resizing, nested-rule editor, conversion settings, and progress controls. Audio checks produce AAC VBR and verify variable packet sizes.


## Critical consolidation incident

WBTunes 0.3.23 could delete historical `SourceLocation` files, including network-share originals, even when a track's active library location was a different local file. Consolidation must only remove the active `Location` that was in the plan and verified as copied; `SourceLocation` is historical identity metadata and must never be selected for cleanup. Do not run consolidation in 0.3.23. Recover affected originals from the managed copies or server backups after verifying paths and contents.


## Issue #11 - DLNA media server (2026-11-25)

Version `2026.11.25.03`, Release build, 0 warnings.

**Automated.** The integration suite runs the server on loopback against a temporary library with discovery off: 87 DLNA checks cover the device and service descriptions, browsing the root and every container kind, A–Z and # folders past 500 entries, paging and `TotalMatches`, `BrowseMetadata` on every id kind with the right parent, error 701 for unknown or malformed ids and 402 for a bad flag, a playlist with a repeated track, a live smart playlist, a folder, compilation grouping on and off, titles with `&`, `<`, quotes, non-ASCII text and control characters, the ConnectionManager and registrar actions, media whole, `bytes=a-b`, `bytes=a-`, suffix and unsatisfiable ranges and `HEAD`, 404 for a protected file or an unknown id, covers at both sizes and a track without one, an event subscription that receives its initial `SystemUpdateID` and is renewed and ended, a refused off-network callback, a rebuild after a library change, SSDP search parsing and message formatting, and the local-subnet predicate. The desktop suite checks the WPF cover resizer (JPEG, fits each size, keeps its shape) and the 48 and 120 px icons. Core 181, integration 248 (with playback), audio 81 and desktop 73 checks passed. Two earlier desktop runs each failed one UI timing check that has nothing to do with DLNA (switching playlist sort order; F2 editing deep in a long list). Both checks passed in the next two runs, and the base commit passed both runs it was given.

**Discovery on this computer.** A scratch harness started the server with discovery on and sent a real multicast `M-SEARCH` for `MediaServer:1` from each private adapter (Ethernet 192.168.0.2 and two Hyper-V switches). Each was answered from UDP 1900 with a `LOCATION` on that adapter, and the description it named loaded. Windows' own SSDP service kept running alongside: Windows' UPnP stack found the server from its announcements, read the description, called `IsAuthorized` and read the ContentDirectory description.

**Full library.** On a copy of the 321,000-track library, building the catalog took 2.9 s (2.1 s again with album artists) and held about 20 MB. Browsing Artists, Albums, Genres, Composers, Recently Added, a letter folder, an artist, an album and Playlists each took under 30 ms. The first page of the 320,990-entry "Dan's Library" playlist took 180 ms. There were 27 artist folders; the B folder held 549 artists.

**First Shield session (2026.11.25.03).** VLC on the Shield found WBTunes, browsed it (about 150 Browse calls in 20 seconds) and played a track with its cover. VLC asked for that cover about 120 times in a second, once per listed item; 120 simultaneous requests for one uncached cover all succeed here. When changing tracks, VLC sent one more Browse 30 seconds into playback and then nothing more, while the server went on answering here in milliseconds. The log then recorded requests but not their outcome, so 2026.11.25.04 logs each request's status, the Browse asked for and returned, timing, and how much of a song was sent before the player hung up. The same version announces only on real adapters: with the Hyper-V and WSL switches included, Windows read the description about every 10 seconds on each of three addresses; on the Ethernet adapter alone it still reads it every 10 seconds, apparently its own behaviour while something on this PC searches every 3 seconds.

**2026.11.25.06.** After .04, changing tracks from VLC on the Shield worked. A genre's albums were ordered by artist, which looked unsorted on the Shield; they are now by title, and five of the library's 57 genres have over 500 albums (Soundtrack 5,855; Soundtrack (Rare Score) 2,432; Television 1,177; Game 756; Soundtrack (Songs) 624) and are split into # and A–Z folders.

**Not yet checked.** Discovery and playback from Kodi on the Shield and from another Windows PC, cover display on those players, and browse times measured from a player. The installer's firewall rules haven't been run through an install.

## Issue #9 - track metadata migration (2026-11-24)

Measured Release builds of commit `8eccb6c` and version `2026.11.24.01` on copies of the same 321,866-track library. Each build ran one warm-up followed by four timed passes in a persistent process. The builds took turns, reversing order each pass. Values are median elapsed times on a shared Windows machine. The scan used `SELECT sum(length(title)) FROM tracks NOT INDEXED`. Album queries used compilation grouping.

| Operation | Before | After |
| --- | ---: | ---: |
| Forced track-table scan | 416 ms | 140 ms |
| GetPlaylists | 412 ms | 337 ms |
| QueryAllVisualAlbums | 857 ms | 821 ms |
| ReadAlbumSummaries | 1,011 ms | 899 ms |
| ExportXml | 10,480 ms | 8,248 ms |

The checkpointed database went from 937,426,944 to 886,730,752 bytes after migration and compaction. The track table went from 92,019 to 28,293 leaf pages. All 321,866 original metadata strings matched by track ID, and SQLite reported zero foreign-key violations. The catalog and RadioStudio generation counters retained their values.

Exporting from the same database path before and after migration produced byte-identical 373,341,882-byte XML files (SHA-256 `274b61877151f7810bf86664a6f14a438695b8e76fb8b3ea3a0a4c74407fd10a`). The core, audio, integration, and desktop check suites passed, including a forced mid-migration rollback, retry, and repeated startup.
