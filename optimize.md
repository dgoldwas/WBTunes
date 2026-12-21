# WBTunes performance backlog

This backlog records the performance audit of `main` at `465b741`. It is ordered by expected impact on everyday use. Each item can be implemented and measured independently.

## Baseline

The audit used Release builds and a disposable SQLite backup of the local catalog. The catalog held 321,677 tracks, including 321,464 music tracks. The timings below measure individual operations on that copy. Allocation figures count bytes allocated during an operation and do not measure peak memory. All 162 core checks and the desktop check suite passed. End-to-end desktop interaction latency, physical playback, and network-share throughput were outside the measured scope.

## Idle memory follow-up, December 21, 2026

A Debug desktop check used an isolated database with 120,000 synthetic tracks, 800 artists, 6,000 albums and no embedded art. It built the floating search index, searched, visited Albums and returned to Songs. The check called the idle cleanup directly in the updated build and requested garbage collection at each measurement in both builds. The application leaves collection to .NET. The figures below are single samples in MiB. Working set includes shared pages and will vary with Windows memory pressure.

| After returning to Songs | Previous | Updated |
|---|---:|---:|
| Live managed memory | 43.1 | 11.8 |
| Process private bytes | 191.2 | 171.7 |
| Working set | 336.1 | 300.9 |

The index added about 23 MiB of live managed memory in this sample. Building it took 292 ms in the updated build. The first use of floating search pays that cost in the background. SQLite rows now feed the index directly. Closing search or hiding Albums starts a ten-minute timer. When it expires, WBTunes releases the search and gallery caches for those views that are still closed. The playback queue remains available when the Now Playing window closes.

Cached thumbnails release the original compressed image after decoding. The shared Songs and Discover artwork cache also limits its decoded images to about eight million pixels. The sample above excludes the savings for libraries with embedded artwork.

## 1. Reduce library refresh work

Tracked by [issue #10](https://github.com/dgoldwas/WBTunes/issues/10). Shipped in 2026.11.17.01.

Loading a 500-song page took **4–10 ms**, while the music summary took **76–89 ms**. Uncached Genre, Album Artist, and Album facets each took **58–116 ms** across the runs. Refresh queried facets when the Column Browser was hidden and could refresh the song grid behind the album view. To decide whether to display “Compilations,” it computed a full summary in **84–226 ms**. A one-row lookup with the same compilation filter took **1–17 ms**.

A later Release comparison on the same 321,677-track copy timed `RefreshAsync` after one warm-up. Each figure is the median of five refreshes, except the reopen and cold samples noted below. The dispatcher was idle between samples.

| Refresh | Before | After |
|---|---:|---:|
| Songs and Column Browser visible, after a play | 249 ms | 124 ms |
| Column Browser hidden | 242 ms | 104 ms |
| Song grid and Column Browser hidden | 243 ms | 56 ms |
| Both panes reopened, then warm | 240 ms | 95 ms |

The first refresh after clearing the facet cache was **381 ms** before and **431 ms** after, one sample each. That is the cost of building the browser, and it is no longer paid while the browser is hidden. Reopening a warm browser took **207 ms** before and **95 ms** after. Core checks passed (164), and the desktop checks passed, including a hidden album filter surviving the return to Songs.

- Hidden song-grid and browser work waits until that pane is visible again. An active album filter is kept while the browser is hidden and the current facet choices load when Songs returns.
- The local compilation check is a cancellable existence query, cached with the same filter and catalog dependencies as the artist facet.
- The timings above cover a visible refresh after playback, each pane hidden, and reopening the browser. Paging and filter-change latency were not timed separately. Desktop checks cover the album filter, selection, and the return to Songs.

[Library refresh entry point](src/WBTunes.Desktop/MainWindow.xaml.cs#L335)

## 2. Reuse album grouping across view changes

The Albums view now keeps the two most recent sets of groups and four ordered lists. The grouping key includes the library version, filters, and compilation setting. Changing the sort or Recently Added range can reuse those groups. A newer gallery request cancels the previous query and its artwork requests.

In a December 21, 2026 Debug integration run on 100,000 synthetic tracks, grouping took 88.5 ms. Sorting the cached groups by album and returning 61 albums at offset 4,900 took 1.7 ms. These are separate operations measured on the same catalog. The timings exclude card layout and artwork decoding.

Discover keeps its shelves across visits on the same day. A change to album data, playback history, or compilation grouping refreshes the summaries. A new day or artwork edit refreshes the displayed shelves without requiring a new summary.

### Original baseline

Uncached album grouping took **734–900 ms** for 13,739 album groups. The album cache key includes the sort and Recently Added cutoff, so a miss for either reruns grouping. Superseded queries can keep running after a newer request starts. Discover's separate album summary took **753–963 ms** and is a useful baseline if its refresh becomes a priority.

- Cache grouped results before applying the album sort and Recently Added cutoff. Key the grouped results by the filters and library changes that affect membership.
- Cancel superseded database work and associate each result with its request. Preserve compilation grouping, case-insensitive album identity, first-added dates, ordering, counts, and paging.
- Measure the first load, an unseen sort or date range on the same filtered library, and rapid filter changes.

[Album view](src/WBTunes.Desktop/VisualAlbumsWindow.cs#L151) · [Album queries](src/WBTunes.Core/LibraryStore.cs#L890) · [Discover refresh](src/WBTunes.Desktop/DiscoverView.cs#L40)

## 3. Create Now Playing rows on demand

Implemented for local playback. The full playback sequence stays in memory. The desktop list creates and retains rows by position as they are accessed. Shared playback still uses the metadata already supplied with its page.

A focused Debug check on December 21, 2026 used 321,464 repeated entries and started at index 300,000. One synchronous queue refresh dropped from 39.7 ms and 50,423,416 allocated bytes to 1.1 ms and 19,408 bytes on the UI thread. This excludes loading the playback sequence, layout, and asynchronous metadata reads. The desktop check covers duplicate positions, scrolling to the top, and returning to the current song.

### Original baseline

The full music queue contained 321,464 entries. Materializing it took **127–242 ms** and allocated about **20 MiB**. Now Playing then built a model for every entry on the UI thread in **117–146 ms**, allocating another **48 MiB**. The list already virtualizes visual controls and fetches track details near the viewport.

- Keep the full queue and create row models as the list needs them. Keep row identity tied to queue position so duplicate playlist occurrences remain separately selectable.
- Measure stage opening time and allocations with the full queue. Verify jumping to a distant row, scrolling in both directions, and following and selecting the current track during playback.

[Queue query](src/WBTunes.Core/LibraryStore.cs#L1024) · [Now Playing queue construction](src/WBTunes.Desktop/MainWindow.xaml.cs#L2371)

## 4. Cancel stale floating searches and avoid unnecessary index rebuilds

Search cancellation is implemented for typing, index replacement, and closing the overlay. A focused desktop check exercised rapid typing against 100,000 synthetic songs. The index now depends on the fields read by ReadSearchRows and the compilation preference. Playlist and settings writes leave it intact. Play counts still affect ranking. The integration checks cover title, year, play, playlist, and setting changes. End-to-end typing latency has not been measured.

### Original baseline

Individual Ctrl+K searches took **21–76 ms**. Each keystroke can start a search, and obsolete results are discarded after the scan completes. Loading and building the full index took **1.02 s** and allocated about **184 MiB**. The index can rebuild on any database change when floating search opens.

- Cancel searches superseded by typing, a newer index, or closing the overlay. Keep the latest results responsive during rapid typing.
- Narrow index invalidation to changes affecting indexed rows, compilation grouping, or play-count ranking. Preserve accent folding, cross-field matching, ranking, and exact result counts.
- Measure rapid typing and compare index rebuild behavior after a metadata edit, a play-count update, and a database write unrelated to indexed rows.

The separate Songs search already uses SQLite's trigram full-text index for eligible terms. Its summary query took **3–5 ms** for `beatles` and `beatles abbey`. The one-character fallback `a` took **182–211 ms**. Preserve the current matching rules while reducing repeated work.

[Floating search](src/WBTunes.Desktop/JumpOverlay.cs#L242) · [Index refresh](src/WBTunes.Desktop/MainWindow.xaml.cs#L2678) · [Songs search filtering](src/WBTunes.Core/LibraryStore.cs#L434)

## 5. Profile and reduce XML export cost

A full **373 MB** export took **9.4–9.8 seconds** and allocated roughly **1 GiB** cumulatively. Closing can wait for this work when the existing XML snapshot needs updating.

- Profile the per-track database reads, protected-flag lookup, path-to-URI conversion, and XML writing before choosing a change.
- Preserve stable track and playlist IDs, RadioStudio compatibility, smart-playlist membership, and atomic publication.
- Compare elapsed time and allocations on the same copied catalog. Verify equivalent export contents apart from expected snapshot metadata and confirm that shutdown reuses a fresh export.

[XML writer](src/WBTunes.Core/LibraryXmlExport.cs#L64) · [Shutdown export](src/WBTunes.Desktop/MainWindow.xaml.cs#L3418)

## Verification for each change

Repeat the relevant measurement before and after on the same Release build configuration and catalog, with comparable cache conditions. Run the core and desktop checks sequentially. For UI changes, also exercise the affected interaction in the desktop app with a large catalog.
