# iTunes organization research for WBTunes

Investigation date: 2026-10-26. Target: installed Windows iTunes 12.13.11.1. Scope: audio library organization, playlists, searching/browsing/sorting/grouping, managed files, conversion, and playback history. Movies, television, podcasts, store/account integration, and device synchronization are outside the requested product scope.

## Evidence and its limits

This investigation combines REA's read-only shipped-artifact analysis, the installed application's metadata/resources, the existing library XML, direct observation of the iTunes library window, and Apple's current PC user guide. It does **not** claim that iTunes machine code was decompiled or that conversion/play-count internals were dynamically traced.

| Source | Identity / result | What it establishes |
| --- | --- | --- |
| REA PE resource inventory | `ev_14a0da616733a2f894c9ada6546de44a8b5cd4f1eb9f64578f17753680b9d560`; [saved Evidence](evidence/rea-0.json) | Complete bounded resource-table inventory: 244 resources / 497 examined entries; embedded COM type library and its exact byte range. Opaque resource payloads are not behavioral traces. |
| iTunes executable | `C:\Program Files\iTunes\iTunes.exe`; SHA-256 `c69e719cd3f2f9374e71c954a6de87002b6988af65129943983a2f17490dd73c` | Exact installed binary identity. |
| Embedded COM type library | Offset `38271744`, length `67364`, SHA-256 `2e24c6608c4e1f016bc19575d17b40c94de844125ca598623680ed76889d617c` | Declared track, playlist, player, encoder and conversion API contracts. Supplementary [metadata JSON](evidence/itunes-typelib.json) was read with `LoadTypeLibEx(REGKIND_NONE)` using [this script](evidence/InspectTypeLibrary.ps1), without registration or creating a live iTunes COM instance. |
| REA CoreAudioToolbox export inventory | `ev_95b9b2724a8516d215306d18469f81260ac27c7f936def7a4f64fad8df20d915`; [summary Evidence](evidence/rea-1.json) | Complete PE inventory of 178 exports, including `AudioConverterNew`, `AudioConverterFillComplexBuffer`, `AudioFileOpenURL`, `AudioFormatGetProperty`, and `ExtAudioFileCreateWithURL`. Exports do not prove that iTunes called them in an observed conversion. |
| CoreAudioToolbox identity | `C:\Program Files\iTunes\CoreAudioToolbox.dll`; SHA-256 `81fb32b38aa02f421909c3d94fc3b81b9ab8f87a62ab73758f8b3a667bb46134` | Exact codec-library identity. WBTunes does not depend on or redistribute this Apple library. |
| Installed English resources | [selected localized strings, sort prefixes, and column metadata](evidence/itunes-localized-resources.json) includes each source file's hash | Static corroboration of Groupings, Column Browser, Use Album Artists, five encoders, consolidation, organization-related rename prompts, and custom sorting fields. Strings are labels/contracts, not proof a code path executed. |
| iTunes window | Parent investigation observed the running library window with Genre / Artist / Album browser panes, nested playlist folders, track table, and transport | Direct UI appearance at the time of observation; no original track was played, edited, converted, moved, or deleted for this observation. |

This follow-up identified the same installed binary with REA `open_binary` (the call returned the SHA-256 recorded above). REA's live native UI capture returned `capability_unavailable` because the connected provider was `native-macos` on this Windows host. The Windows live screenshots in this pass therefore come from Computer Use, not REA. A right-click on an iTunes track-table header showed a direct checklist of column names with checkmarks for visible columns, plus “Auto Size Column” and “Auto Size All Columns”. The browser displayed a “Compilations” artist-bucket row. Apple's [PC guide to compilation metadata](https://support.apple.com/en-kw/guide/itunes/itns27620/windows) specifies `View > Column Browser > Group Compilations` to list a multi-artist album together rather than exposing every track performer; this is distinct from the “Use Album Artists” browser option.

## Follow-up: Windows UI and shipped binary

REA `inspect_pe_imports` examined the installed iTunes executable (SHA-256 `c69e719cd3f2f9374e71c954a6de87002b6988af65129943983a2f17490dd73c`), Evidence `ev_f241c79c582d78ad58ee7176397efc8ece0b52e230a7149d006b4883de3f4791`. Its complete bounded table contains 71 DLL descriptors and 2,473 imports, including CFNetwork. These are static declarations, not evidence of a running sort, sharing session, or protocol. The earlier Windows UI investigation and resources remain the basis for the comparison; Home Sharing and full preferences parity remain open work. WBTunes implements header-click sorting with visible direction arrows; Shift-click adds sort keys as a WBTunes feature, not a confirmed iTunes behavior.

## Song information dialog follow-up

REA PE-resource inventory `ev_14a0da616733a2f894c9ada6546de44a8b5cd4f1eb9f64578f17753680b9d560` identifies the installed binary and its embedded type library. Its `IITTrack` declarations include editable track/disc totals and BPM, but a static type library does not establish the dialog layout. On Windows the iTunes 12.13.11.1 Song Info dialog was directly observed without saving edits: tabs are Details, Artwork, Lyrics, Options, Sorting and File. Details includes song, artist, album, album artist, composer, show-composer checkbox, grouping, genre, year, track and disc numbers and totals, compilation, rating, BPM, play-count reset, and comments. Sorting pairs each display value with a sort-as value. Options includes media kind, start/stop, resume position, skip shuffle, volume adjustment, and equalizer. File displays additional codec and file properties.

WBTunes now groups supported details and sorting fields, saves track/disc totals, and offers staged artwork and single-track lyrics edits. BPM, the Options tab, show-composer, play-count reset, and several technical File fields remain unimplemented; the dialog is not yet field-for-field equivalent to iTunes. Exact behavior for every iTunes media type and multi-song dialog was not observed.

## Recently Added follow-up

Investigation date: 2026-11-08, iTunes 12.13.11.1. REA 6.8.0 has no Windows native-UI provider (its UI capture is macOS-only), so the layout comes from a user-supplied screenshot of the running window (not kept here, because it showed a personal library); the menu options and bucket definitions come from the installed `iTunes.Resources/en.lproj/Localizable.strings`.

- **Location.** "Recently Added" is the first item in the sidebar's Library section, above Artists, Albums, Songs, Genres and Downloaded.
- **Layout.** A full-width album grid, one tile per album: square artwork, album title, then artist, both on single truncated lines. Albums without artwork show a gray placeholder with a music note. There is no added date on the tiles.
- **Grouping.** Albums are divided into bold, left-aligned section headers named for relative date ranges, not calendar years. The screenshot shows "This Month" followed by "Last 3 Months". Each section starts a new row, so a short section leaves the rest of its row empty.
- **Bucket definitions.** The string table's own comments define the date-range labels: This Week (last 7 days), This Month (last 30 days), Last 3 Months, Last 6 Months, Last Year, and This Year (the rest of the current year). The buckets are rolling windows rather than calendar months, and each album appears once, in the newest bucket that contains it. "Today" and "Yesterday" are commented "Used for Most Recents header in Grid View". Which buckets actually appear depends on how old the library's additions are; only "This Month" and "Last 3 Months" were seen.
- **Range control.** The View menu has a "Recently Added" submenu with None, This Month, Last 3 Months, Last 6 Months and Last Year, which sets how far back the view reaches. The menu also has "Show Recently Added" and "Hide Recently Added" commands. "Show More", "Show Less" and "Show %S More" strings appear beside a "Recently Added" label, suggesting a shortened, expandable shelf elsewhere (for example in the library selector).
- **Order and album date (user-confirmed).** Within a section albums are newest first. An album's added date is when its first track was added; tracks added to it later do not move it.
- **Not established.** The exact boundaries of each bucket.

WBTunes' Recently Added mode (`VisualAlbumsWindow`) already sorts by each album's earliest `date_added`, newest first, which matches iTunes. It shows one undivided, paged grid with "Added <date>" on each card, and has no date-range sections or range limit.

## Organization model

The useful model is a catalog of tracks plus ordered playlist memberships and a separate folder hierarchy. A playlist refers to catalog tracks; it does not need its own audio-file copies. A playlist folder contains playlists and folders, rather than individual songs. Removing the container is distinct from deleting a song or its physical file. Apple's [playlist-folder guide](https://support.apple.com/en-euro/guide/itunes/itns3140/windows) documents those distinctions. The embedded `IITUserPlaylist` interface independently exposes `Parent`, `CreatePlaylist`, `CreateFolder`, and `Smart`.

WBTunes therefore uses its own database and stable track identities, retains playlist item order and repeated occurrences, and imports parent persistent IDs as a tree. XML is the migration input; the original `.itl` database remains owned by iTunes. Apple's [XML export guide](https://support.apple.com/en-euro/guide/itunes/itns2998/windows) confirms that exports contain catalog/playlist information, not the audio itself. An import must retain missing-file entries and distinguish them from playable local files.

### Browsing, search, and grouping

The column browser provides up to five facets: Genre, Composer, Grouping, Artist, and Album. Each selection narrows the track set, and facets operate within the current library/playlist context. This is separate from text search and table sort. Apple's [column-browser guide](https://support.apple.com/guide/itunes/find-a-song-with-the-column-browser-itns72c6bc8b/windows) confirms the five categories and successive narrowing.

`Grouping` is user metadata, often used to associate movements or a work. It must not be discarded or confused with visually grouping table rows. Artist and Album Artist are also distinct: per-track performers can vary while Album Artist keeps an album together. Apple's [song-information guide](https://support.apple.com/en-euro/guide/itunes/itns2937/windows) documents grouping, compilations, album artists, batch edits, and custom sorting.

For parity, `Use Album Artists` uses the Album Artist value and falls back to Track Artist when Album Artist is blank. `Group Compilations` omits compilation performers as individual artist-browser entries and exposes one selectable `Compilations` bucket. The source audio's Compilation flag is part of that behavior. The artist-bucket count is the number of visible entries, including the Compilations bucket when present.

The shipped type library declares `SortName`, `SortArtist`, `SortAlbum`, `SortAlbumArtist`, and `SortComposer` independently of display text. The installed English `SortPrefixes.plist` lists `the `, `a `, and `an `. This establishes available sorting metadata; exact locale collation, punctuation ordering, and every compound iTunes sort have not been reproduced or tested. A replacement must honor explicit sorting overrides without rewriting the visible title/artist.

### Built-in list rules

iTunes defines its built-in lists with rules WBTunes can now decode. Field numbers and mask values come from [itunes_smartplaylist](https://github.com/cvzi/itunes_smartplaylist), which marks the composite masks as guesses, so their meaning was checked on 2026-11-04 against the saved membership in a real library of 322,258 tracks:

| Rule | Decoded as | Evidence |
| --- | --- | --- |
| Field `0x3C`, mask `0x1021B1` | Media kind is music | With the next rule, `Music` held all 320,891 tracks that are not movies, TV shows, podcasts or audiobooks. |
| Field `0x3C`, not mask `0x208004` or `0x20A004` | Not a podcast or iTunes U item | All 316 tracks in no built-in list were podcasts. WBTunes does not import podcasts, so this always holds in its catalog. Bits `0x2000` and `0x8000` remain unexplained. |
| Field `0x85`, value `1` | Location is on this computer | `Music` minus `Downloaded` was exactly the 17 tracks with Track Type `Remote`. The 5 `File` tracks with no Location stayed in `Downloaded`, so the test is Track Type and not whether a path exists. |

Each mask is recognized only in the exact form observed; any other value, including the iCloud location `0x10`, leaves the playlist as a saved snapshot and names the unsupported value. The editor offers every iTunes limit order, but importing a limit selected by anything but random is still unsupported: this library has no example to check its direction byte against.

Built-in lists and folders stay saved snapshots with their rules viewable but not editable. The `Music` and `Audiobooks` saved lists are what WBTunes uses to classify imported tracks, so they cannot themselves become live. In this library the three smart folders hold the playlist-reference rules, and one of those references (`DD21386B5A36176A`, in `__iPod Transfer`) points at a playlist that is not in the export.

### Random limits

iTunes keeps a random selection until its songs stop matching or the user refreshes it. WBTunes stores a per-playlist seed and pick list in `smart_limit_seeds` and `smart_limit_picks`. Reads never write: saved picks rank first, so they hold their place, and the seed orders the songs that fill any freed room. Those filler songs are not added to the pick list, so a newly matching song can occasionally take a filler's place, but never a saved pick's. Refresh Selection picks a new seed and saves new picks. Other limit orders, such as most recently added, are re-evaluated live. The Playlist Order column numbers a live smart playlist in this generated order, or by artist and album when it has no limit; browser filters do not renumber it.

### Smart playlists

An iTunes smart playlist has rule-defined membership. Apple's [smart-playlist guide](https://support.apple.com/en-lamr/guide/itunes/itns3001/windows) describes nested conditions, any/all combinations, limits, checked-item filtering, and live updating. These are richer than a saved text search.

Migration must preserve both exported membership and original opaque rule data when an exact decoder is unavailable. An imported snapshot must be visibly identified: continuing to display the exported tracks is useful, but it is not an implementation of the original live rules. WBTunes-native saved filters can update dynamically using supported database predicates, including rating/play-count ranges and exact text matches on title, artist, album artist, album, genre, composer, and grouping. Full decoding of imported Apple binary criteria, nested logic, relative date rules, playlist dependencies, time/size limits, and iTunes ordering/selection policies remain separate parity work.

## Managed folders and imports

iTunes has two separate controls: keeping its Media folder organized by album/artist, and copying newly added files into that folder. Changing the media root affects new imports; existing files remain at their old locations until consolidation. These distinctions are documented in Apple's [Advanced preferences](https://support.apple.com/en-in/guide/itunes/itns34268177/windows) and [file-location guide](https://support.apple.com/en-au/guide/itunes/itns2999/windows).

The installed localized strings also contain prompts about moving and renaming existing files when applying the organization preference. Exact filename truncation, Windows sanitization, collision suffixes, compilation layout, multidisc naming, and the behavior for every outside-root file remain unverified implementation details.

WBTunes' initial file service uses a chosen media root and an artist/album/track naming plan. The plan is previewed, collision-safe, and journaled. Applying it creates verified copies and changes WBTunes' catalog locations, while retaining the source files. This is a deliberate initial migration policy, and is less destructive than iTunes' automatic move/rename behavior. It must not be described as full automatic managed-folder parity until metadata-edit renames, cleanup/recovery, and ongoing folder ownership are implemented and accepted.

## Audio conversion

iTunes exposes a selected encoder and asynchronous conversion entry points (`CurrentEncoder`, `ConvertFiles2`, `ConvertTracks2`, and `ConvertOperationStatus`). The installed strings include AAC, MP3, AIFF, WAV, and Apple Lossless encoder names. Apple's [import settings](https://support.apple.com/en-za/guide/itunes/itns2965/windows) documents these formats and encoding settings.

The user-facing conversion contract is to create an additional file/library track while keeping the original. Converting already lossy audio to another lossy format can reduce quality. Apple's [PC conversion guide](https://support.apple.com/en-mt/guide/itunes/itns2972/windows) documents both points and the restriction on older protected purchases.

WBTunes uses FFmpeg/FFprobe as its independent codec backend. Its conversion profile names should be explicit; choosing AAC in WBTunes does not imply byte-identical output to Apple's AAC encoder. Source preservation, unique output names, cancellation cleanup, metadata transfer, output validation, and import of the resulting file are the required workflow. Container tag/artwork support varies, especially for WAV/AIFF; catalog metadata can be preserved separately even where embedded tags do not round-trip. DRM decryption is outside this implementation.

## Playback and history

The shipped `IITTrack` contract declares `PlayedCount` and `PlayedDate`; `IITFileOrCDTrack` adds skip history and bookmarks. `IiTunes` declares play/pause/stop/seek, volume, current playlist/track, and millisecond player position. This proves that history is track state separate from file location and table appearance.

The exact iTunes threshold for incrementing play count was not established by this read-only investigation. WBTunes should explicitly document its own rule, test count persistence and guard against double increments on stop/seek/next. Imported counts and last-played dates must survive reimport and application restart; later local plays must not be replaced by an older XML export.

## Parity checklist and remaining evidence

| Requested area | Investigation status | Replacement acceptance requirement |
| --- | --- | --- |
| Existing XML catalog | Structure/API established; real-library import validation reported separately by the engine checks | Streaming import, stable IDs, transactions, missing-path retention, relevant metadata preservation and repeatable reimport. |
| Standard playlists and folders | Declared API plus documented semantics and observed tree | Ordered/repeated memberships, nested folders, creation/editing/reordering and persistence. |
| Smart playlists | Documented rich rules; exact binary rule evaluator unresolved | Preserve original data and membership; mark snapshots; incrementally implement and test rule parity. |
| Sort/filter/browser/grouping | Five facets and custom sorting established; locale/compound order only partly known | Context-sensitive facets/search, overrides, album/disc/track ordering, correct pagination and group boundaries. |
| Managed folders | User-facing options established; exact filename algorithms unresolved | Separate copying and organization preferences, preview/journal, collision handling, metadata-edit updates, restart recovery. |
| Audio conversion/import | Declared interfaces, encoder resources and documented copy semantics established | Actual profile conversions, source retention, tags, cancellation/failure behavior, verified output and catalog integration. |
| Built-in player/play count | API contract established; exact iTunes count threshold unresolved | Playback/seek/queue controls, completion rule, no double counting, persistent local history, missing/unsupported-file errors. |

Build output and automated test success establish only the scenarios actually checked. Physical listening, device-specific output, large-library interactive latency, uncommon containers/tags, and full iTunes behavioral parity require acceptance testing. The initial application should be presented as a working foundation with named gaps, rather than a completed drop-in replacement.


## Playlist hierarchy and order follow-up

REA `inspect_pe_resources` reconfirmed the installed iTunes executable identity and resource inventory (`ev_14a0da616733a2f894c9ada6546de44a8b5cd4f1eb9f64578f17753680b9d560`). This static inventory does not establish drag behavior. Prior Windows UI observation showed nested playlist folders, and the documented iTunes folder model distinguishes containers from their playlists. WBTunes supports dragging a playlist or folder into another folder and dragging track occurrences to reorder a regular playlist when sorted by Playlist Order. Exact iTunes drag indicators and every edge case were not independently observed.
