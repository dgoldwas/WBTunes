# Spotify-inspired visual library: implementation plan

## Home Sharing continuation — 2026-10-31

- Persist the host identity and trusted peer credentials using Windows user protection; restore sharing and check remembered peers for availability.
- Hide unreachable computers and offer an explicit disconnect action for online or offline peers. Reconnection requires both apps to be open and network reachability; there is no internet relay.
- Isolated integration and desktop checks cover restart, offline detection, sidebar reappearance, explicit stop, and disconnect. Real two-computer and cross-network acceptance remain to be checked.

## Current continuation — 2026-10-30

The 0.3.59 release includes theme selection across library views, the relocated search and status bar, and removal of the Now Playing panel and Albums/Artists buttons. The older checked items below describe earlier versions and should not be read as the current UI contract.

- [x] Fix themed context menus and the compact sidebar so artwork does not displace the playlist list; package 0.3.61 and inspect both changes in isolated previews.
- [x] Commit and push those fixes and this updated plan (`47f4de4`).
- [ ] Validate browsing, artwork, responsiveness, and performance with the full library using a safe, consistent copy. The 321,093-track SQLite backup opened in 0.3.61, rendered album art, displayed Recently Added in date order, and opened an album. A two-word search returned 735 matches; the first 500 rows took 62 ms on the first measured run and 43 ms on the second. Broader browsing and layout still need acceptance.
- [ ] Implement and verify high-DPI appearance, including scaling, resizing, menus, and text across representative display scales. Per-monitor v2 awareness, layout rounding, DPI-sized cover decoding, and an 860-DIP minimum width are implemented; artwork sizing and the compact player layout are regression checked. Actual multiple-scale and cross-monitor visual acceptance remains outstanding.
- [ ] Check packaged audio playback and record what was observed, separating automated output checks from physical listening. A real album from the full-library copy played muted and its position advanced; 41 audio checks and 121 integration checks passed with playback. Audible output has not been independently heard.
- [x] Evaluate and document refresh behavior for artwork changed outside WBTunes. The in-memory cover cache is invalidated by WBTunes artwork edits; externally modified files can remain stale until the app is restarted. A file-watch or modification-stamp policy remains a future enhancement.
- [ ] Update documentation and package the verified continuation; commit and push the completed work.

Validation notes: the 0.3.61 full-library preview was run against a SQLite backup of the active catalog, not the live database. The real-album playback check was muted; elapsed time advanced to 0:03 before stopping. The desktop checks passed on a fresh isolated rerun after an initial run encountered an access error replacing its temporary settings file. Do not treat the retry as proof that the intermittent error is resolved.

On that 321,093-track copy, one measured album query took 1,602 ms for the first artist-sorted page, 1,760 ms at album offset 6,000, and 2,088 ms for the first Recently Added page. These are single runs while other machine activity was present, not a cold-cache benchmark or a latency guarantee.
The first two Recently Added pages contained 120 distinct album groups in descending stored-date order.

Updated 2026-10-29. This section is the current continuation plan. The older iTunes plan below is historical; its 50% checkpoint, version numbers, paths, and status are not current instructions. The user requested continued implementation until complete or the five-hour usage window reaches 20% remaining, then an installer and Git push.

## Current state

- `69aaa4a` committed an initial separate album-gallery window. It queries matching local-library albums across pages and opens track lists with playback through the existing player.
- `b158da5` committed the gallery continuation. The current working changes move it into the main library area as a persistent Songs/Albums view, add paged artist browsing and album sorting, and keep search/facets connected to the full query. Album and artist navigation, disc/track ordering, Play/Shuffle, accessible labels, theme resources, and missing-art placeholders are implemented.
- Release source passes the build, 77 core checks, 41 audio checks, 121 integration checks, and 28 desktop checks. The final packaged 0.3.54 app was opened with an isolated fixture: album cards, artist/album navigation, search filtering, playlist paging, and the Now Playing empty state rendered correctly. The synthetic 100k-track late-page query took 255 ms. Full-library performance, high-DPI appearance, embedded artwork rendering, and actual audio playback remain environment-level checks.
- Shared libraries stay in Songs view with an explicit local-library-only album-browser message.
- `68e66c1` committed the prior Date Added change. This continuation is ready for its final release commit and push on `main`.

## Visual follow-up from live user feedback

The 0.3.54 Albums pane was technically present but too visually close to the former interface and remained hidden behind the Songs view for users who had not selected it before. This follow-up makes the visual mode unmistakable and surfaces it on first upgrade.

- [x] Apply a dedicated dark music-player palette to Albums while preserving the user’s Dark mode preference for Songs.
- [x] Give album covers more space and add a Views menu toggle for the column browser; Albums hides it by default while Songs keeps it visible by default.
- [x] Move Songs and Albums into clean left-sidebar list items, add Recently Added, and show Albums once after upgrading while respecting the saved choice afterward. Recently Added groups by album and sorts on the earliest track Date Added in that album, so later-added tracks do not move an existing album.
- [x] Build and launch the 0.3.55 package with a safe isolated fixture; confirm the visible layout, Recently Added, sidebar navigation, and column browser toggle in both directions.
- [x] Package the 0.3.55 installer, update release notes, commit the follow-up as `e5311a5`, and push it to `origin/main`.
## Implement the visual experience

- [x] Integrate the visual browser into the main WBTunes window as a selectable view alongside the existing detailed song table. Keep playlists, sidebar, and player accessible. Persist the selected view, artist/list mode, page, and album sort.
- [x] Provide responsive album cards with artwork, title, album artist, useful metadata, clear missing-art placeholders, and accessible labels. Light/dark resources and responsive wrapping are implemented and the packaged empty-art placeholder was visually checked; high-DPI scaling remains unmeasured.
- [x] Provide artist browsing and artist pages showing that artist's albums, plus album detail pages with cover, disc/track ordering, Play and Shuffle. Back navigation works. Blank artists use Track Artist fallback; blank album titles have an Unknown album label.
- [x] Provide a playlist visual page that preserves ordered and repeated occurrences, pages 60 at a time with controls above the list, and uses the existing playback queue. Folder hierarchy stays in the sidebar; existing edit, drag/drop, and playlist actions remain available in Songs view.
- [x] Connect visual browsing to current library/playlist, search, facets, and smart rules. Search, facets, sorting, smart-playlist criteria, and playlist-specific visual pages all remain connected to their full filtered result. The playlist page uses ordered list rows while the library uses album cards.
- [x] Add an optional Now Playing panel with larger current artwork and local track information, synchronized with the player. It collapses on demand and has a draggable width control.
- [x] Define shared-library behavior: album and artist browsing reports that shared libraries use Songs view; no misleading local-only album results are shown for remote tracks.

## Data, artwork, and performance

- [x] Define and test album identity using album title and effective Album Artist with Track Artist fallback; preserve Compilations, multi-disc order, blank metadata, Unicode grouping, playlist duplicates, and smart-playlist filters.
- [x] Implement paged artist and album queries over the full filtered result and run them off the UI thread. Superseded requests are ignored but not actively interrupted. Synthetic 100k-track late-page queries took 255 ms; the user's full library is not benchmarked.
- [x] Load embedded covers asynchronously with bounded concurrency, resized thumbnails, placeholders, and a bounded cache. Missing/offline files are handled and browsing never modifies sources. Artwork edits evict affected paths and refresh the current browser; externally changed source files still need a refresh policy.
- [x] Review artist/album query and compilation interactions, embedded control ownership, cancellation, playback queue identity, and error paths. Source review, regression checks, and packaged UI runs passed.

## Verify and deliver

- [x] Add and run tests for album and artist identity/fallback, filters, compilations, Unicode, sorting/paging, smart-playlist rules, duplicate playlist occurrences, player queue behavior, Now Playing synchronization, and artwork-cache invalidation. Full-size performance and actual packaged audio playback remain unverified.
- [x] Launch the final packaged application with a safe isolated fixture. Live checks covered Albums view, artist/album navigation, search, playlist paging, missing-art placeholders, and the Now Playing panel. Actual audio playback, embedded artwork, high-DPI scaling, and large-library layout were not verified with a representative user library.
- [x] Update README and changelog to describe the final behavior and limitations. Review the full change set; no unrelated changes were present.
- [x] Built and verified the versioned 0.3.54 installer against the release source, committed the work, and pushed `main` to `origin`. No ZIP was created; the ZIP builder continues to normalize and verify `/` entry separators. Remaining limits are full-library performance, high-DPI appearance, representative embedded artwork, and packaged audio playback.

---

# WBTunes implementation and continuation plan

Date: 2026-10-26. Status: working Windows 0.1 development preview; **not yet a complete iTunes replacement**.

## Checkpoint instruction

The user asked to continue until the five-hour Codex usage window reaches 50% remaining, then write this detailed plan, push the work to the private repository, and hold for further instructions. After that checkpoint, do not start the next milestone without a new user instruction.

Repository: https://github.com/dgoldwas/WBTunes (confirmed private; default branch main).
Workspace: P:/Codex/WBTunes.
ZIP paths must always use forward slashes.

## Product scope

Replace iTunes for a very large audio collection: importing the existing XML catalog, playlists and folders, smart playlists, browsing, sorting, filtering, grouping, metadata organization, managed audio folders, conversion/import, built-in playback, and persistent play counts. Podcasts, video, television, movies, store/account features, device synchronization, and streaming subscriptions are outside scope.

The user's original iTunes XML, ITL database, and audio were kept unchanged during this work. A separate WBTunes catalog has already been populated. Preserve that boundary in future investigation.

## What exists now

| Area | Current implementation |
| --- | --- |
| Desktop | Native .NET 8 WPF app, light interface, sidebar folder tree, five browser panes, paged virtualized table, persistent player. |
| XML migration | Streams track dictionaries, parameterized transactional SQLite upserts, stable per-library persistent IDs, URL decoding, relevant audio metadata and unknown fields retained. |
| Catalog | 321,031 audio tracks migrated from the real XML. 1,178 non-audio entries excluded. 29 playlists and 3 folders imported. |
| Playlists | Original order and duplicate occurrences; create/rename/delete; add by drag/context menu; occurrence-specific removal and up/down movement; nested imported folders and native folder creation. |
| Smart playlists | Imported membership snapshots and opaque Apple rule data preserved. Native live saved filters support browser/search, minimum rating and maximum plays. |
| Browse/sort | Genre, artist or album artist, album, composer, grouping; search intersects filters. Shift-click compound sorting. Imported title/artist/album/album-artist/composer overrides are honored. |
| Details | Single/batch catalog edits, track/disc/year/rating/compilation/comments and sorting fields. Changed fields only in a batch. Original audio tags are unchanged. |
| Player | FFmpeg decoding into NAudio Windows output; play/pause/resume/stop/seek/volume, previous/next, shuffle, repeat current track. Lightweight ID/occurrence queue across matching pages. |
| History | Imported counts plus local increments, last-played date; stable playback IDs prevent stale callbacks changing the wrong track. Natural completion qualifies after half the duration or four minutes of actual playback, whichever is shorter. |
| Conversion | MP3, AAC, FLAC, ALAC, WAV, AIFF; bitrate/rate/channels/PCM-depth settings validated; source and collision protection; output validation; container tags plus independent catalog metadata preserved; result imported with zero plays. |
| Managed files | Preview artist/album/track destinations, verified copies, collision/path protection, JSONL journal, DB location updates. Optional organized copies on new audio import. Sources retained. |
| Long operations | Background work, progress, cancellation for import/conversion/organization; completed batch work retained. |
| Preferences | Media root, copy-on-import preference, volume, album-artist mode, window size, column visibility/order/width; settings written via temporary file replacement. |
| Packaging | Self-contained Windows x64 release and ZIP. FFmpeg/ffprobe external. ZIP paths verified to use /. |

Reimport is additive. It retains tracks missing from later exports and preserves local metadata/playlist changes and locally accumulated plays. It is not a bidirectional iTunes synchronization protocol.

### Source map

- src/WBTunes.Core/Models.cs: Track, Playlist, TrackQuery, SortTerm, QueueEntry, import result/progress contracts.
- src/WBTunes.Core/LibraryStore.cs: schema, migrations, queries, smart-filter intersection, playlists, edits, history, backups.
- src/WBTunes.Core/ITunesImporter.cs: property-list parsing, migration mapping, media exclusions, raw metadata.
- src/WBTunes.Audio/AudioPlayer.cs: PCM output, decoder lifecycle, seeking, listening eligibility, immutable completion events.
- src/WBTunes.Audio/ConversionService.cs: conversion options, codecs, validation, atomic unique destinations.
- src/WBTunes.Audio/AudioMetadata.cs: ffprobe metadata and audio properties.
- src/WBTunes.Audio/FileOrganizer.cs: planning, naming, validation, copying, hashes, journals.
- src/WBTunes.Audio/MediaTools.cs: executable discovery, safe argument lists, process/cancellation handling.
- src/WBTunes.Desktop/MainWindow.xaml and .xaml.cs: current desktop orchestration and UI.
- src/WBTunes.Desktop/Dialogs.cs: details/options/choice/column dialogs.
- src/WBTunes.Desktop/App.xaml.cs: default data location and --data override.
- src/WBTunes.Cli: headless import/stats helper.
- tests/WBTunes.Checks: 34 core checks.
- src/WBTunes.Audio/Checks: 39 audio checks.
- tests/WBTunes.IntegrationChecks: 17 integration checks with --playback.
- docs/ITUNES-RESEARCH.md and docs/evidence/: REA evidence, type-library/resource investigation, official Apple sources and unknowns.
- docs/VALIDATION.md: actual checks, real migration results and acceptance limits.

## Local state and commands

The original XML is C:/Users/Dan/Music/iTunes/iTunes Music Library.xml (516,836,614 bytes).
The active WBTunes data directory is %LOCALAPPDATA%/WBTunes, normally C:/Users/Dan/AppData/Local/WBTunes.
Its library.db is a separate approximately 441 MiB catalog before later schema changes. WAL size and migrated size can vary.

The local published app is artifacts/WBTunes-0.1.0-win-x64/WBTunes.exe.
The ZIP is artifacts/WBTunes-0.1.0-win-x64.zip.
Generated builds, databases, private XML/music and caches are excluded from Git. The repository contains source, tests, research evidence and documentation.

```powershell
dotnet build WBTunes.sln -c Release
dotnet run --project tests/WBTunes.Checks -c Release
dotnet run --project src/WBTunes.Audio/Checks/WBTunes.Audio.Checks.csproj -c Release -- --playback
dotnet run --project tests/WBTunes.IntegrationChecks -c Release -- --playback
./build.ps1 -Zip
```

The ZIP builder refuses to overwrite an existing archive; preserve/rename an earlier ZIP before rebuilding one. A normal ./build.ps1 refreshes the published folder.

For an isolated desktop catalog: WBTunes.exe --data C:/some/test/folder.
For headless tools: dotnet run --project src/WBTunes.Cli -- stats DATABASE, or import DATABASE XML.

Use SQLite backup through Library settings or LibraryStore.Backup for a live database. Do not copy library.db alone while its WAL is active. Keep a consistent backup before consequential future schema/file operations.

FFmpeg and ffprobe resolve from WBTUNES_FFMPEG/WBTUNES_FFPROBE, tools/ beside the app, the app folder, then PATH. Both are installed on this development machine. They are not part of the ZIP and no Apple libraries are redistributed.

## Evidence and completed validation

REA identified the installed iTunes 12.13.11.1 binary resources and CoreAudioToolbox exports. Read-only inspection of the embedded COM type library established the declared playlist, sorting, conversion and player/history interfaces. Localized resources and Apple's PC documentation corroborate the user-facing contract.

This was not a decompilation of all iTunes code or a runtime trace of its conversion/history internals. Preserve those qualifications when extending the research.

All 90 automated checks passed (34 core, 39 audio, 17 integration). The real XML imported in 96.13 seconds in the independent disposable test; the first sorted 500 rows took about 507 ms. A second import populated the actual new WBTunes database in 87.88 seconds.

Desktop checks observed the full track count, browser and folder tree, an 88-track search, and the 203-track driving playlist matching iTunes. The self-contained release started against the real WBTunes catalog and applied the additive sort-field schema upgrade. Physical listening, endurance and every edit/convert/organize UI path have not been accepted.

## Milestone 1 — make the preview dependable for daily review

Do this before calling WBTunes a replacement.

1. Work from a consistent backup or --data test catalog. Keep the original iTunes library available as the reference.
2. Compare every imported playlist's ordered persistent-ID occurrences with the XML, including duplicates, empty playlists, parent folders and missing files. Audit which Apple built-in lists/folders carry Smart Info so counts do not confuse containers with editable smart playlists.
3. Verify all imported ratings, counts, dates, grouping and explicit sort values. Verify album-artist browsing and compound-sort queue order in the packaged desktop.
4. Exercise details, playlist add/remove/reorder, conversion settings and cancellation with synthetic files and a disposable database through the actual UI. Add regression checks for failures found; do not merely mirror implementation.
5. Perform listening acceptance: start/stop, long playback, rapid next/previous, pause/seek, repeat, shuffle, missing/corrupt files, unplugged devices and device changes. Record environment, output device and any audible interruption.
6. Verify close/reopen and settings persistence. Test malformed preferences, off-screen window recovery, double launch, busy operation handling and startup migration failure.
7. Review failure paths where the app currently marks a whole track locally edited. A later XML import should not silently overwrite an edit, but preserving every field forever after one edit is coarse. Introduce explicit field provenance if richer synchronization is needed.
8. Turn backend conversion errors into useful per-file batch outcomes and preserve successful earlier work. Do not imply that cancelled batches roll back every completed conversion/copy.

Acceptance: repeatable packaged UI scenarios, persistent history with no cross-track increments, original-file hashes unchanged in source-retaining workflows, accurate migration comparison, and documented physical listening results.

## Milestone 2 — full smart-playlist compatibility (highest functional gap)

Current imported smart playlists are snapshots. Do not silently treat their original rules as implemented.

Implementation:

1. Build a bounded decoder for the preserved Smart Info and Smart Criteria binary blobs. Start with the rules actually present in this library. Use read-only copies and controlled small fixtures; corroborate format interpretation with primary implementation sources and controlled exports where needed.
2. Decode into a versioned typed AST: all/any groups; field/operator/value leaves; string, number, date, boolean and playlist references; limits, checked-only, selection order and live-update options. Preserve original bytes independently.
3. Translate supported AST nodes into parameterized SQLite expressions using an allowlist. Browser/search predicates must intersect the complete smart predicate. Never replace mandatory saved criteria with a new browser/search value.
4. Resolve playlist dependencies with library-scoped persistent IDs. Detect cycles, absent references and unsupported operators. Show an explicit reason and retained snapshot for unsupported rules.
5. Handle relative dates against an explicit clock/timezone, with re-evaluation on relevant catalog/history edits and time boundaries.
6. Apply ordered limits after membership selection. Song-count, size and duration limits need their corresponding stored track properties; extend the schema with transactional migrations.
7. Build an editable visual rule dialog with nested all/any groups and a live result count. Round-trip native WBTunes rules through a versioned format. Offer conversion of supported imported rules without discarding their original source.
8. Validate against exported membership for frozen controlled libraries; test nested rules, duplicate references, UTF text, empty values, limits, dependency changes and counts after playback.

Acceptance: every imported smart playlist is either demonstrably equivalent for supported rules or visibly retained as an unsupported snapshot. No false claim of blanket binary-rule parity.

## Milestone 3 — ongoing managed folders and audio tags

Current organization copies files; it does not automatically rename/move managed files after edits.

Implementation:

1. Represent file ownership explicitly: referenced outside root, copied/owned under managed root, unavailable/offline. Store source origin, current location, identity/hash and operation status.
2. Separate preferences for copy-on-import and keep-owned-folders-organized. Retain the current preview/copy migration mode.
3. Introduce an operation journal with states such as planned, copied, verified, catalog-committed and cleanup-complete. Include track ID, source/destination, hashes, operation ID and error. JSONL already exists, but startup recovery and DB coordination remain to be built.
4. For metadata changes, compute deterministic destinations using album artist, compilation, album, disc and track. Reuse path sanitation/root checks; test UNC roots, case-only changes, long paths, reserved names, collisions and cross-volume moves.
5. Write/verify the destination before switching the catalog location. Retire an old owned file only after a durable catalog commit and a recoverable backup/trash policy. Never remove outside-root originals as incidental cleanup.
6. Add tag writing as an explicit, tested operation using a maintained tag library or atomic FFmpeg remux where suitable. Preserve audio packets, cover art and unknown supported tags. Store catalog metadata independently where a container cannot encode it.
7. Coordinate tag writes, file renames and DB edits through one service rather than scattered UI handlers. Playback of a file currently being renamed/written must be handled deliberately.
8. On startup, recover/reconcile interrupted operations without guessing. Display pending/error work and offer a concrete repair/retry path.
9. Add root relocation mapping for moved drives and missing files. Suggest matches using stored path suffix/size/hash metadata; require unambiguous mapping before catalog updates.

Acceptance: metadata edits update owned paths correctly, simulated interruption is recoverable at every journal phase, no source data loss, and repeated operations are idempotent.

## Milestone 4 — large-library browsing and grouping parity

1. Replace page-local visual grouping with a database-backed grouped query/virtualization model. Group headers need whole-result counts and predictable boundaries across page loads.
2. Support multiple selected values within a browser category: OR within a category, AND between categories. Keep contextual facets and smart-rule intersection.
3. Add locale-aware Unicode collation/search and test explicit overrides, punctuation, accented names and article prefixes. SQLite NOCASE currently folds ASCII only; matching iTunes order requires evidence and an explicit collation policy.
4. Benchmark search/facet latency on the actual 321k-track catalog. Consider FTS5/token indexes, sort-expression indexes, keyset pagination, cancellable superseded queries and cached facets. Measure cold/warm latency and memory before choosing a change.
5. Persist view-specific filters, sorting, grouping, browser visibility and splitter sizes. Existing column/window preferences are a starting point.
6. Improve empty/unknown values, row selection feedback, keyboard navigation, list truncation tooltips, column menus and responsive sizing.
7. Add artwork/album views only after the dense organization workflow is accepted; they are optional presentation features, not a substitute for the table/browser.

Acceptance: fast predictable interaction at full scale, correct cross-page grouping and selection, and display/queue order consistent with all sort and filter rules.

## Milestone 5 — imports, conversion jobs and playback polish

- Add folder import with cancellation, explicit recursion/reparse-point handling, incremental probing, duplicate identity checks and a per-file summary. Current UI adds selected files or imports XML.
- Persist named conversion presets and a queue/job list. Validate settings before selecting output or starting a batch; expose actual source and output properties and successful/failed items.
- Audit artwork and metadata across all supported containers. Track/disc totals, sort-tag key mappings, ReplayGain and container limitations need deliberate round-trip tests.
- Add editable upcoming queue, shuffle without immediate repeat, previous-history behavior, queue persistence and configurable output device. Current shuffle chooses randomly; repeat repeats the current track.
- Preserve skip counts/bookmarks/resume behavior if required by the audio-only workflow. Existing imports retain skip counts but the player does not fully implement these behaviors.
- Add graceful recovery when one queued item is missing/unsupported instead of stopping the entire listening workflow.
- Offer safe library interchange: WBTunes backup/restore, M3U8 export and then iTunes-compatible XML export if required. Define snapshot versus live smart-rule semantics clearly.

## Milestone 6 — architecture, distribution and release readiness

1. Extract desktop business workflows from MainWindow into testable services/view models. Keep a single owner for cancellation, jobs, playlist occurrence selection, queue generations and file/catalog transactions.
2. Add a formal schema version and migration history. Back up before meaningful upgrades and test rollback/old-version behavior.
3. Add structured local diagnostics with rotation and useful error context; avoid collecting private metadata unnecessarily. Keep data entirely local unless an explicit feature requires otherwise.
4. Review third-party notices and the decision to bundle or externally install FFmpeg. If bundled later, include the precise build's required notices/license and corresponding source route. No Apple binaries/assets should be included.
5. Build a signed installer or clearly versioned portable distribution, define update/data-preservation behavior, and keep a local build procedure. ZIP entries must remain forward-slash paths.
6. Add checks for clean-machine startup, missing codecs, runtime packaging, Windows scaling/accessibility, large library startup and recovery from corrupt/missing data.
7. Publish a private review release only when requested/authorized. Current source push does not imply a public release or a production-ready replacement.

## Suggested next authorized work

Begin with Milestone 1 acceptance and migration comparison, then implement the actual imported smart rules and recoverable ongoing folder management. Those two areas are the clearest blockers to retiring iTunes for this user's workflow. Use measured usability findings to choose the next browsing improvements.

Do not delete iTunes, its library, or the original audio as part of the handoff. Do not start any further development after the requested push-and-hold checkpoint until the user responds.

## Follow-up note: multiple-track artwork

When editing multiple selected audio tracks, show their artwork in Edit Details if every selected track has the same embedded artwork. Preserve the mixed-artwork state when they differ, and do not change any files unless the user explicitly edits artwork.
