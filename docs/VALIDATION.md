# Validation — 2026-10-26

WBTunes 0.1 development preview, Windows x64, .NET SDK 8.0.427, installed FFmpeg 9.0.1.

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
