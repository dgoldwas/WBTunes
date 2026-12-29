# Update log

## 2026.12.29.2 — 2026-12-29

- **Saving artwork, lyrics and song details no longer fails because another program briefly has the file open**, such as a virus scanner or a backup. WBTunes waits a moment and tries again. If the file stays in use, WBTunes says so and leaves the song as it was.
- **Your list of shared files is safe when another program has it open.** WBTunes could start an empty list, and the next share then replaced every earlier link and password. Now it waits a moment, and if it still can't read the list, it tells you and leaves it alone. Choose **Sharing → Active Shares** to try again; the shared links don't work until then.

## 2026.12.29.1 — 2026-12-29

- **WBTunes no longer forgets window places or settings when another program briefly holds its settings file.** Antivirus or backup software can do that for a moment. WBTunes now waits up to two seconds for the file when it opens.
- **If the settings file still can't be read, WBTunes says so and leaves it alone.** It opens with the standard settings and shows one warning. Changes to settings, play positions and views aren't saved until you restart WBTunes, so your own settings are still there next time.

## 2026.12.28.5 — 2026-12-28

- **Everything about updates is in one window.** A failed check, a running or failed download and the question to install now look like the "Update available" window. They used to be separate boxes and notices, or nothing at all.
- **Check for Updates** shows that it is checking when that takes longer than half a second, and you can cancel it. If the check fails, it says why and what to do.
- **You can follow or cancel an update's download.** Click the button at the bottom of the sidebar while it downloads.
- **You can check for updates and download one while WBTunes is working on your library.** **Install now** waits until that work is done. A stray Enter or Space when the update is ready no longer closes WBTunes.

## 2026.12.28.4 — 2026-12-28

- **Right-click in the column browser.** Select one or several albums, artists, genres or other entries and right-click them to play, shuffle, queue, edit, convert or remove all their songs, or add them to a playlist. The commands act on every song listed for the selection, not only the 500 on the page.
- **Right-clicking an entry in the column browser now selects it**, so the song list shows its songs. If it is already part of a selection, the whole selection is kept.
- **Very large selections work.** Choosing more than about 1,000 albums or other entries in the column browser at once no longer fails.

## 2026.12.28.3 — 2026-12-28

- **The menu bar has the right-click commands too.** A new **Song** menu plays, queues and adds songs or albums to playlists, changes play counts and removes from the library. Cut, Copy, Paste and artwork are in **Edit**, file commands in **File**, column commands in **View**, and playlist commands in **Playlists**.
- **Commands that can't be used are grayed out**, in the menu bar and in the right-click menus. Point at one to see why.
- **The menu name File** no longer loses the edge of its last letter at 125% display scaling.

## 2026.12.28.2 — 2026-12-28

- **A new top bar.** The app's name and the open playlist or view are at the top, with a gear for Preferences beside the window buttons. The menus have their own row below. Preferences is still in the **Edit** menu and on Ctrl+, too.
- **One click leaves a playlist.** Click Songs, Albums, Recently Added or Discover while a playlist or shared library is open and it opens right away. The sidebar highlights only what is open, and a different playlist or library starts at the top of its list.
- **Convert…** is in the **File** menu as well as the right-click menu. It converts the selected songs, or the selected albums in the album view.
- **Conversion settings** has a new design. It shows only the options that apply to the chosen format, and tells you how many songs you are converting and what you will get. It opens with the preset you last chose, even after a restart.

## 2026.12.28.01 — 2026-12-28

- **Windows remember where you left them.** The main window, Preferences, Help, Home Sharing and every other window you can resize reopen at the same position and size, and maximized if they were. A window that would open off screen, or on a monitor that is gone, moves to where you can see it. A damaged saved position no longer resets your other settings.
- **Preferences** has its tabs down the left side instead of across the top.
- **The main panels** have rounder corners.

## 2026.12.27.01 — 2026-12-27

- **Clean Up Album Folders** no longer stops at the first 500 songs. When every song on the page is selected, it now includes the albums on the pages after it. The preview still lists every move before anything changes.
- **Clean Up All Album Folders** also restores the full names of folders iTunes cut short, even when they hold a single album.
- **Right-click an album in the column browser** and choose **Show in Explorer** to open its folder. Your filters stay as they are.
- **Copy as Path** in a song's right-click menu copies the full path of its file, in quotes as Explorer does. With several songs selected, each path is on its own line.

## 2026.12.26.02 — 2026-12-26

- **Clean Up All Album Folders** in the **Library** menu finds every folder in your managed folder that holds more than one album and separates them all from one preview. It ignores the current selection and filters. If you cancel, WBTunes finishes the folder it is on and then stops; run it again to continue with the rest.
- **Find Duplicate Entries** in the **Library** menu finds songs that are in your library more than once but share one audio file, and merges them. The song's plays and skips are added up, and it stays in every playlist. Entries whose details differ are listed but not selected. Audio files aren't changed, and importing your iTunes library again won't bring the extra entries back.

## 2026.12.26.01 — 2026-12-26

- **Clean Up Album Folders** separates albums that iTunes put in the same folder because it cut long folder names short. Right-click an album, or several selected albums, or choose **Library → Clean Up Album Folders**. Each album gets its own folder, and file names get their full titles back. You see where every file will go before anything moves, and you can leave the other albums in the folder alone. Each copy is verified before the old file is removed. Playlists, ratings, and play counts are unchanged.

## 2026.12.25.08 — 2026-12-25

- **Drag songs from Home Sharing** to the desktop or a folder in Explorer without importing them first. Drag selected songs from a shared library or the Home Sharing window, or drag a column-browser selection. WBTunes verifies each copy and leaves both libraries unchanged.

## 2026.12.25.07 — 2026-12-25

- **Select multiple albums** in Albums, Recently Added, and Spectrum. Choose **Select** and click covers, Ctrl-click individual albums, or Shift-click a range. Checkmarks and a count show your selection. Press Esc to clear it.
- **Right-click a selected album** to find missing artwork, play, queue, copy, share, edit, or add the group to a playlist. Selections carry across grid pages.

## 2026.12.25.06 — 2026-12-25

- **Find Missing Artwork** now tries the iTunes album catalog when MusicBrainz or Cover Art Archive is unavailable or has no cover. Searches handle composer names written last name first and alternate season labels.
- **Compare covers** with Previous and Next before saving. The preview shows the release title and, when available, the track count to help distinguish editions.

## 2026.12.25.05 — 2026-12-25

- **Refresh missing artwork** in Spectrum rechecks embedded covers for albums with missing or unreadable artwork while keeping working thumbnails cached. It includes offscreen albums that match your filters. Clear filters first to check the whole library. Leave Spectrum to pause and return to resume.

## 2026.12.25.04 — 2026-12-25

- **Album navigation.** The Back button stays beside the album title as you scroll and returns you to your place in the gallery. The mouse wheel now scrolls the album page even over the tracklist.
- **Tracklists.** Songs flow down columns as the window widens. Disc labels, aligned track numbers, prominent titles, artist names, and durations make long albums easier to browse.
- **Artwork.** WBTunes can now display JPEG covers with damaged EXIF metadata without changing the music files. If Spectrum still shows a placeholder, right-click the album and choose **Refresh cover color**.
- **File → Quit** closes WBTunes and saves the library, just like Alt+F4.

## 2026.12.25.03 — 2026-12-25

- **Find Missing Artwork** checks only selected songs or the album you open. Right-click an album or selected songs, or choose **Library → Find Missing Artwork**. With no selection or open album, no scan runs. Covers still fit within 800 × 800 pixels.
- **Simpler menus.** File now contains imports. Playlists, Library, and Sharing have their own menus. The separate **Library → Artwork Cleanup** command still checks the whole library for oversized covers.

## 2026.12.25.02 — 2026-12-25

- **Add missing artwork.** Choose **File → Add Missing Artwork** to find albums with missing covers. Preview a cover from MusicBrainz and Cover Art Archive, choose a local image, or reuse another song’s cover from the same album. WBTunes fits the image within 800 × 800 pixels and adds it only to songs without artwork.

## 2026.12.25.01 — 2026-12-25

- **Spectrum.** Open Albums and choose Spectrum to browse covers by color. Jump to a shade, zoom with Ctrl+wheel, and play an album from its cover. The first scan pauses when you leave and saves thumbnails locally for future visits.

## 2026.12.24.01 — 2026-12-24

- **Drag songs out to a folder.** Drag selected songs, a whole album from Albums, Recently Added or Discover, or a column-browser selection to a folder in Explorer or to the desktop to copy the audio files there. Files are always copied, never moved, so the library stays as it is.
- **Upgrading an older per-user copy.** Setup and WBTunes point desktop and taskbar shortcuts that still open the old copy in `%LOCALAPPDATA%\Programs\WBTunes` at the installed one, and move a recognized old copy to `%LOCALAPPDATA%\WarmButter\Previous installations`.
- **Updates.** After installing an update, WBTunes checks that the installed version is the expected one before reporting success.

## 2026.12.21.01 — 2026-12-21

- **Lower idle memory use.** Floating search builds its index on first use. You can keep typing while it loads. WBTunes releases unused search and album caches after ten minutes and limits how much artwork it keeps in memory.
- **Faster browsing.** Changing album sorts or Recently Added ranges reuses album groups. Discover keeps its shelves between visits, and playlist or settings changes no longer force a full search index rebuild.
- **Now Playing.** Large queues load rows as you browse. Choose **Show current** to return to the playing song after scrolling away.
- **Songs.** Right-click a column heading to switch between nine compact columns and 17 detailed columns. Existing layouts are preserved.
- **Windows setup.** The Start menu shortcut now appears in the WarmButter folder.

## 2026.12.07.02 — 2026-12-07

- **Select every song in a list, not just the 500 on the page.** After **Ctrl+A**, a **Select all N songs** link appears at the bottom of the list whenever the search, album, composer, playlist or filter holds more than one page. Edit details, Find and replace, Convert, Organize, Add to playlist, Copy, play counts and Remove then act on all of them. It stays on while you page through the list or after an edit, and ends when you click a song, change the search or filters, or choose **Select only this page**. Writing tags to many files shows a progress bar.

## 2026.12.07.01 — 2026-12-07

- **Batch audio ingest.** `WBTunes.Cli.exe ingest` recursively imports a folder into the library, organizes the audio, and adds converted copies. It retains the input files, skips completed conversions on reruns, and reports results in JSON for automation.
- Folder imports report skipped non-audio files separately from import failures.

## 2026.12.02.03 — 2026-12-02

- **A cleaner smart playlist editor.** The rules sit in a rounded card, and a nested group is a shaded panel inside it instead of a box drawn in white lines. All/any is a two-way switch, and the boxes in each rule line up in columns, with the value taking the rest of the row and its unit (m:ss, MB, kbps) beside it. **Add rule** and **Add group** sit at the bottom of each group; a rule is removed with ✕ and a group with the trash icon. The limit has its own section, and the note about random picks shows only while a random limit is on. The editor uses the same frameless window as WBTunes' other dialogs. How rules work, and saved smart playlists, are unchanged.

## 2026.12.02.02 — 2026-12-02

- The AAC VBR quality choices in **Convert…** were labeled backwards: 1 said "Higher quality / larger files" but makes the smallest files. They now read 1 · Smallest files through 5 · Highest quality / largest files. The setting itself, and saved presets, are unchanged.
- The help text and README no longer describe the AAC VBR preset as averaging 192 kbps in average-bitrate mode. It is quality-based VBR at quality 2, roughly 165–180 kbps on typical music.

## 2026.12.02.01 — 2026-12-02

- **A much smaller installer.** WBTunes now runs on the Microsoft .NET 8 Desktop Runtime installed once for all Warm Butter apps, instead of carrying its own copy. If the runtime isn't on the computer yet, Setup downloads it from Microsoft and installs it first; this needs an internet connection the first time. Updating removes the old built-in runtime files from the WBTunes folder. WBTunes keeps its own FFmpeg in `tools`, and the portable zip still includes everything it needs.

## 2026.12.01.01 — 2026-12-01

- **Help inside WBTunes.** **Help → WBTunes Help** (**F1**) opens the guide and a new list of frequently asked questions, by topic, with a search box that finds and marks every mention. It's built into WBTunes, so it works without the internet, and says the same as the GitHub page. **Help → Frequently asked questions** and **Keyboard shortcuts** open it at those topics.
- **A Help menu.** Besides Help, it has **Report a problem…**, which opens a new GitHub issue with your WBTunes and Windows versions filled in, **What's new**, **WBTunes on GitHub**, the **Warm Butter Design website** and **About WBTunes**. **Check for Updates…** has moved here from the Edit menu.
- **FAQ** ([docs/FAQ.md](docs/FAQ.md)), a getting-started section and a table of keyboard shortcuts in the README.
- **MIT License.** WBTunes is open source under the [MIT License](LICENSE), made by [Warm Butter Design](https://warmbutter.com); the license is installed beside the program as `LICENSE.txt`, and the installer names Warm Butter Design as the publisher.
- A new library is named after your Windows account, such as "Sam's Library". It was always "Dan's Library". A name you have already chosen is kept.
- **Checking for updates needs no GitHub sign-in.** WBTunes' releases are public now. A GitHub token or CLI sign-in is still used when there is one, and dropped if GitHub turns it down. When a check fails, the message says whether GitHub couldn't be reached or is limiting how often it can be asked.

## 2026.11.27.01 — 2026-11-27

- New app icon in the Warm Butter style shared with QuickResize and FrameGrabber: a gold record sleeve with a vinyl record, in front of two gray sleeves on a dark tile. It appears on the window, the taskbar, the installer and to DLNA players.

## 2026.11.26.01 — 2026-11-26

- **Artwork Cleanup.** **File → Artwork Cleanup…** finds songs whose embedded album cover is larger than needed, over 1,400 pixels or 600 KB, and lists them by album with the space each would save. Optimizing rewrites the chosen covers as JPEGs of at most 1,200 pixels in every song of the album, and the files really do get smaller: the space the old cover took is given back rather than left as padding. Each file is changed through a copy that is checked before it replaces the original, the audio is untouched, other pictures are kept, and a copy of each original cover is kept in `Music/WBTunes/Artwork Backup`. The first check reads every song's cover, which on a library of 300,000 songs takes roughly two hours; it can be canceled and picks up where it stopped, and later checks open only new or changed files.
- Changing an M4A song's artwork in **Get Info** now replaces its cover. It used to add the new picture after the old one, so the old cover was still shown and the file grew with every change. Artwork Cleanup optimizes the cover that is shown in such files.

## 2026.11.25.07 — 2026-11-25

- Information notifications, such as import and folder-scan results, now go away by themselves after 8 to 30 seconds depending on their length, and stay while the pointer is over them. Warnings, and the notification with a new share link, still stay until you close them.
- The "Import your iTunes XML…" hint appears only when the library has no songs at all. It could appear when a search or a column browser selection briefly showed nothing.

## 2026.11.25.06 — 2026-11-25

- On DLNA players, a genre lists its albums alphabetically by title; they were ordered by artist. A genre, artist or composer with more than 500 albums, such as Soundtrack, is split into # and A–Z folders, like the main Albums list.

## 2026.11.25.05 — 2026-11-25

- In the column browser, columns now filter left to right, as in iTunes. Each column is narrowed only by the columns to its left, so picking an album after an album artist keeps that artist selected. If a choice further right is no longer offered after you change a column on its left, it is cleared.
- The library XML notification shows **Saving file…** once the playlists are written, instead of staying on the last playlist count while the file is saved.
- Each library XML update adds a line to `Music/WBTunes/xml-export.log` with how long each step took, including the slowest playlist, so a slow update can be traced to the step responsible. The log keeps the last 200 updates.

## 2026.11.25.04 — 2026-11-25

- The DLNA log (`Music/WBTunes/dlna.log`) now records how each request ended: what a player browsed and what it got back, any error, how long it took, and how much of a song was sent before the player stopped. This is to find out why VLC on the Shield stalled when changing tracks.
- The DLNA media server announces itself only on real network adapters, no longer on Hyper-V or WSL virtual switches. Windows' own background checks of the server are left out of the log unless they fail, and the log keeps up to 10 MB before starting again.

## 2026.11.25.03 — 2026-11-25

- **DLNA media server.** Players on your home network, such as Kodi or VLC on an NVIDIA Shield, VLC or Windows Media Player on a PC, or a networked receiver, can browse WBTunes and play your music with album covers while WBTunes is open. Turn it on in **Preferences → Sharing → DLNA media server**; it's off until you do. Players see Music (Artists, Albums, Genres, Composers, Recently Added), Playlists, Audiobooks and Voice Memos, with long lists split into A–Z folders. Only devices on this computer's own private networks are answered. The installer allows WBTunes through Windows Firewall on private networks for this.

## 2026.11.25.02 — 2026-11-25

- The library XML notification for RadioStudio now shows how far the update has got and about how long is left, such as "Playlists 37 of 112 · about 40 sec left". The estimate uses how fast the last update went, so it is close from the start. While WBTunes waits after launch, it counts down to the update. Closing WBTunes shows the same progress if it has to save a final update.
- WBTunes no longer rewrites the library XML at every launch. If nothing it lists has changed since the last run, it keeps the file, and updates it only if a date-based smart playlist has changed in the meantime. The first launch after this update still rewrites it once.
- In **Song Info**, when a field such as Artist suggests values as you type, **Up** and **Down** move through the suggestions and **Enter** keeps one. The same works in smart playlist rules.
- In the column browser, you can press an album (or artist, genre…) and drag it straight to a playlist without clicking it first. Shift-click and Ctrl-click still select several to drag together.

## 2026.11.25.01 — 2026-11-25

- When adding audio to a playlist, tracks already on it are skipped and a notification explains why. When moving tracks, skipped tracks stay in their original playlist.

## 2026.11.24.02 — 2026-11-24

- The mouse wheel scrolls the song list by whole rows, 4 per notch by default. Change it in **Preferences → General → Scroll speed**.
- The search box shows an **X** to clear the search once you have typed something.
- Large libraries now keep the original iTunes metadata separately so full-library scans read fewer pages. The first launch with an existing library makes a checked backup beside the database, moves the metadata, and compacts the database.

## 2026.11.20.03 — 2026-11-20

- Active Shares and the Home Sharing song list follow dark mode. Their lists were white with dark text whatever the theme, so they were hard to read in dark mode.

## 2026.11.20.02 — 2026-11-20

- Sharing no longer closes WBTunes the first time, when Tailscale asks you in the browser to allow Funnel. WBTunes now opens that page and waits for you to allow it.

## 2026.11.20.01 — 2026-11-20

- **Share** an album or a selection of songs with anyone: right-click and choose **Share…**, or choose **File → Share…** (Ctrl+Shift+S). WBTunes zips the audio files and copies a download link to the clipboard. The link reaches your computer through Tailscale Funnel, so it works while your computer is on and WBTunes is open. The first time, Tailscale may ask you in the browser to allow Funnel.
- **File → Active Shares…** lists what you've shared and how often each has been downloaded. Copy a link again, add a password that people type before downloading, or stop sharing, which ends the link and moves the zip to the Recycle Bin.

## 2026.11.19.01 — 2026-11-19

- While WBTunes is writing the library XML that RadioStudio reads, a notification at the bottom right says so, with a progress bar, so you know to wait before syncing RadioStudio. It appears right after launch, while WBTunes prepares the first update, and whenever an update takes more than a moment. When it finishes, a short message says RadioStudio can sync now.

## 2026.11.17.01 — 2026-11-17

- Faster on a large library while you're looking at Albums, or while the column browser is hidden. WBTunes no longer rebuilds the song list and browser columns you can't see, and it keeps the filters you had set. On a 320,000-song library, a refresh with both hidden takes about 60 ms instead of 240 ms, and refreshing the song list after a song plays takes about 120 ms instead of 250 ms.
- The artist column decides whether to show Compilations with a quick lookup instead of adding up every matching song.

## 2026.11.16.01 — 2026-11-16

- Song Info's Previous song and Next song buttons show their arrows again. They had shown empty boxes since the Glass redesign.

## 2026.11.15.12 — 2026-11-15

- Find and replace in the songs you've selected, or a whole album: press Ctrl+H, or choose Find and replace… from the song list's or an album's right-click menu, or Edit › Find and Replace…. Pick the one field to search (title, artist, album, genre, comments and so on), what to find and what to put in its place; Match case is optional. As you type it says how many songs would change and shows an example. Changing artist or album moves managed files to match, and changing a title renames them, as Song Info does.
- Menus, dropdowns and tooltips are frosted glass, as in WBDAW: nearly opaque, with a lit top edge. Menu rows are a little tighter, and shortcuts and separators are quieter.

## 2026.11.15.10 — 2026-11-15

- Rename a playlist or folder in place: double-click its name, select it and press F2, or choose Rename from its right-click menu. Enter or clicking away saves the new name, and Escape keeps the old one. There's no longer a separate rename window.
- A playlist's right-click menu shows Edit smart playlist rules only for smart playlists.
- Song Info and Edit Songs open where you last left them, at the size you left them.
- Now Playing leaves more room between the cover and song list and the waveform below them.

## 2026.11.15.08 — 2026-11-15

- The player takes three quarters of its row and search the last quarter.
- A small button in the sidebar's top-right corner, beside Library, hides the sidebar; while it's hidden, a button at the start of the player row brings it back. View › Show sidebar still works too.
- The column browser fills its width again after the window or sidebar changes size. It had been left narrower and centered.

## 2026.11.15.05 — 2026-11-15

- A new look, Glass. The window draws its own title bar with File, Edit and View in it, and on Windows 11 the Mica backdrop shows behind the title bar, player and sidebar. Songs and albums sit on one solid card, so lists keep sharp text and scroll as quickly as before. The sidebar runs the full height of the window.
- The player sits above the song list: previous, play and next, then a capsule with the cover, times, the title over its artist and album, shuffle, repeat and Now Playing, with a thin seek line along its bottom, then volume. Together they take two thirds of the row and search the other third; search shows Ctrl K when floating search is on. In a narrow window the times go and volume and search fold down to their icons. Right-click Play for Stop.
- Choose a tint color in Preferences › Appearance: Butter, Graphite, Sky, Mint, Rose, Violet or Coral. It colors Play, the progress line, the playing song and focus rings, and with Tint selected songs on, the selection too. The theme (light or dark) is there as well, and both preview as you choose.
- The view's header names it, says what a playlist holds, and shows each filter in force (the search and every column browser choice) as a chip you can clear with its ×. Play, Shuffle and Edit details sit beside it. Shuffle plays everything in the list in random order.
- Song lists drop the stripes and gridlines; hover and selection carry the rows. A run of selected songs reads as one rounded shape, the playing song gets a speaker in front of its title, and the footer sums up a selection of more than one song.
- The column browser is one quiet block with hairlines between its columns. Its options moved to the … menu, and its own button sits beside Choose columns.
- Menus, tooltips and dropdowns are rounded and opaque; destructive commands such as Remove from library… are red.
- Alerts and questions are cards in the app's own style instead of the gray Windows box. Removing songs asks Cancel, Keep files or Move to Recycle Bin.
- Status messages and finished-job reports appear as toasts at the bottom right; jobs show their progress and Cancel in a toast too.
- The Albums grid has flat cards with rounded covers, and its Sort and Show choices sit in the header beside a List / Grid switch.
- Now Playing follows the light or dark theme, takes its tint from the cover at a lightness that stays readable, and shows the queue in a panel with where you are in it. Its backdrop no longer drifts, so the window stops redrawing while the stage is open.
- Dragging songs shows a small chip with the count, the playlist under the pointer gets a tinted ring, and reordering shows an accent line where the songs will land.
- Playlist folders open as you left them. Before, every folder was expanded each time WBTunes started.
- Faster: switching between Songs, Albums and Discover no longer restyles the whole window, and selecting songs no longer reads the whole selection unless more than one is selected.

## 2026.11.14.03 — 2026-11-14

- WBTunes reopens where you left it, at the same size and on the same monitor, and maximized if it was. Before, it remembered only the size and opened wherever Windows put it.
- The sidebar marks the library you're browsing, local or shared, and the local library lights up while you drag songs it can take over it.
- In Song Info, tabbing or clicking into a field selects its text so typing replaces it, as in iTunes. A second click places the cursor.

## 2026.11.14.02 — 2026-11-14

- Converting a batch of songs is about four times faster on a 12-core PC. WBTunes now converts one song per CPU core at the same time instead of two. Choose how many under Simultaneous conversions in Conversion settings.
- More MP3 settings: constant, variable (V0–V9) or average bitrate, encoder quality from Highest to Very fast, joint or simple stereo, and a lowpass cutoff.
- FLAC compression level, from 0 (fastest) to 8 (smallest).
- Ten built-in conversion presets, including MP3 V0, V2, 320 and 192 kbps, AAC 256 kbps, FLAC level 8 and CD quality, Apple Lossless and CD-quality WAV.
- Conversion settings remember every option from the last conversion, including MP3 V0.
- Removing songs from the library asks with three buttons: Delete and keep files, Delete and remove files, or Cancel.

## 2026.11.14.01 — 2026-11-14

- Imported songs keep accented letters in their tags. A title such as "Cello Étude Suite" was read as "Cello Ã‰tude Suite". Songs imported with garbled tags keep them until they're removed and imported again.
- You can edit the song that's playing. Tag, artwork and lyrics changes are written to its file, and renaming or moving it after an edit works too. Playback carries on from the same place, and a paused song stays paused. Before, the write failed because the file was in use.

## 2026.11.13.02 — 2026-11-13

- Floating search shows the number of albums for each artist instead of the number of songs.
- Faster on large libraries. On a 300,000-song test library: Albums and Recently Added open in about 0.6 s instead of 1.8 s, Discover in about 0.7 s instead of 2 s, and a search containing an accented letter (such as "señor") answers in about 2.5 s instead of 6.5 s.
- Sorting the whole library by date added, time or size shows its first page in about 5 ms instead of 100–150 ms.
- WBTunes opens with one library read instead of two when there is no saved search, browser selection or grouping to restore.
- The column browser keeps its scroll position when the list refreshes without the library having changed, as after each song played.

## 2026.11.10.03 — 2026-11-10

- Faster on large libraries. On a 320,000-song library: the sidebar's playlists load in about half a second instead of three, opening the library is about 0.6 s quicker, an Albums or Recently Added page is read once and then pages instantly, and floating search allocates almost nothing per keystroke.
- The first launch after updating takes a few seconds longer, once, while WBTunes stores each song's bit rate and sample rate where they're quick to read. Bit-rate and sample-rate smart playlists are about ten times faster.
- Playing songs no longer rewrites the library XML. Play counts and play dates reach it with the next export, and RadioStudio's play-count sync exports after applying its plays.
- Temporary files left by an interrupted library XML export are removed by the next export. Each was as large as the library XML.
- Covers for the selected song and the playing song are decoded in the background, so moving through the list and changing songs no longer stutter on large covers.
- Song Info and smart playlist pulldowns suggest values once two letters are typed, then list only values starting with them; the long lists are read only when needed.
- Updated the bundled SQLite from 3.41 to 3.49.

## 2026.11.10.02 — 2026-11-10

- The library XML marks audiobooks and voice memos with a `WBTunes Section` key (`audiobook` or `voice-memo`), so RadioStudio can keep them out of radio and music browsing. Music tracks are unmarked, as before.
- Importing another WBTunes library's XML keeps its sections.

## 2026.11.10.01 — 2026-11-10

- Audiobooks and voice memos now have their own **Audiobooks** and **Voice Memos** sections in the sidebar, shown when the library has some. Songs, Albums, Recently Added, Discover and their shuffles show music only; playlists still show everything they hold.
- On upgrade, tracks in iTunes' Audiobooks list (and `.m4b`, `.aa` and `.aax` files) become audiobooks, and tracks with the genre "Voice Memo" become voice memos. Everything else stays music. Only the library changes; no audio file is touched.
- Get Info has a new **Section** choice to move songs between Music, Audiobooks and Voice Memos. The choice survives an iTunes XML reimport.
- An audiobook picks up where you left it after pausing, stopping, switching songs or closing WBTunes. Press Previous to start it from the beginning.
- Voice Memos lists the newest memos first.
- Smart playlists have a **Section** rule (is / is not Music, Audiobook or Voice Memo), for example to keep audiobooks and memos out of a smart mix.

## 2026.11.09.06 — 2026-11-09

- Fixed the washed-out "Download and install" button in the update dialog; primary buttons now keep readable text when hovered.
- The README now describes every current feature, with the release history kept here.

## 2026.11.09.05 — 2026-11-09

- The installer now installs to `C:\Program Files\WarmButter\WBTunes` and removes the earlier `Program Files\WBTunes` copy.

## 2026.11.09.04 — 2026-11-09

- Drag an album from Albums, Recently Added or Discover onto a playlist to add all its songs. In an open album, select tracks and drag them to a playlist too.
- In the album views, the footer pages through albums (for example "1–60 of 4,321 albums") instead of songs, and no longer shows the playlist count.
- Fixed the Play album button, which was dark text on a dark background, and the "?" that appeared between track title and artist in an album's track list.
- Clicking a playlist from Albums, Recently Added or Discover now opens it as a song list, as it does from Songs.

## 2026.11.09.03 ? 2026-11-09

- Check for Updates now shows a dialog with release notes. Downloads run in the background, and WBTunes asks before closing to install the update.

- Copy tracks from Songs or an album track list with Ctrl+C, and paste them into a regular playlist with Ctrl+V or the playlist?s right-click menu. Select multiple tracks with Ctrl or Shift. Double-click a track in an album to play it.
- Cut tracks from a regular playlist with Ctrl+X and paste them into another playlist. Tracks are removed from the source only when the paste succeeds.

## 2026.11.09.02 ? 2026-11-09

- Drag the bottom of the column browser to resize it. WBTunes remembers its height and restores the last local playlist or library view and its filters when it opens.
- In a regular playlist, select albums in the column browser and press Delete to remove the matching songs from that playlist. Library tracks and audio files remain in place.

## 2026.11.08.03 — 2026-11-08

- The smart playlist editor uses plain units: enter times as 3:30 or 1:05:00 instead of milliseconds, and sizes in MB instead of bytes. Ratings are picked as stars, and Compilation is yes or no. Bit rate and sample rate show kbps and Hz.
- Rule fields are named as in the song list (Time, Size, Plays), and conditions read as in iTunes, such as "is in the last" and "is greater than".
- Rules imported from iTunes keep their exact values until you change them, and a rating between whole stars shows as, for example, "50 of 100".
- A Location rule with no value can no longer be saved.

## 2026.11.08.02 — 2026-11-08

- **Recently Added** now groups albums under headings, as iTunes does: This Week, This Month, Last 3 Months, Last 6 Months and Last Year, then each earlier year. Albums are listed newest first within each heading and are dated by when their first song was added. The new **Show** menu beside Sort limits the view to albums added this month, in the last 3 or 6 months, or in the last year. The added date now appears in each album's tooltip instead of on the card.
- New **Edit > Check for Updates…** checks for a newer WBTunes right away. It offers to install one if there is one, and otherwise tells you you're up to date.

## 2026.11.08.01 — 2026-11-08

- When a newer version of WBTunes has been released, **Update Available** appears at the bottom of the sidebar. Click it to download the update; WBTunes saves your library, closes, installs the update after Windows asks for permission, and opens again. WBTunes checks shortly after it opens and every six hours. If an update doesn't install, WBTunes says so the next time it opens and keeps offering it.

## 2026.11.07.02 — 2026-11-07

- Scrubbing to the end of a song and letting it finish now counts as a play, whether it goes on to the next song or ends the playlist. Skipping with Next or stopping still doesn't count.
- New **Increase play count…** in the song list's right-click menu, beside Reduce play count, adds plays to the selected songs.

## 2026.11.07.01 — 2026-11-07

- New **Discover** view, under Albums in the sidebar, with picks from your whole library based on what you've played and when. Pick up the album you played last, shuffle every song you've never played, or browse shelves of albums: recently played, never played, ones you know but haven't heard in over three years, ones added on today's date in earlier years, and recently added. The picks stay the same all day; **Deal again** draws new ones and **Shuffle these** plays a shelf's albums together. Click an album to open it in the song list, or hover over its cover to play it. WBTunes still opens on your songs or albums, never on Discover.
- When the song list is sorted by album or album artist, each album now appears as a block: a heading with the album, artist, year, number of songs and length, and the album's cover beside its songs. Hover over a cover to play or shuffle the album, or click it to select the album's songs. Covers of short albums shrink to fit, so singles don't leave gaps. Turn this off with **View > Album artwork in song list**.
- The song that's playing is shown in bold in the song list, and its album's heading has a speaker icon.
- Sorting by album keeps albums that share a name apart, such as two different "Greatest Hits", and sorting by album artist lists each album in turn instead of mixing their songs. Playing from a list sorted this way plays each album through. Sorting by album artist is also much faster on a large library. The first launch after updating takes a few extra seconds to prepare this.
- Songs you drag to a new place in a playlist, or move up or down, stay selected afterwards, so you can keep moving them.
- If WBTunes can't save your settings because the settings file is in use or can't be written, a warning now stays at the top of the window until a later save works. Closing WBTunes offers to try again or to close without saving your latest settings.

## 2026.11.06.06 — 2026-11-06

- The Kind column now uses the same wording for every song, so "AAC audio file" no longer appears alongside "AAC". Songs added directly to WBTunes now use iTunes' wording, and songs already in your library are updated the next time it opens. The Kind filter and sorting treat them as the same format.

## 2026.11.06.05 — 2026-11-06

- The song list in Now Playing now shows each song's place on its album in small text under the title, such as "5 of 34", or "Disc 2, Track 5 of 20" on a multi-disc album. Songs whose tags give a track number but no total show "Track 5", and songs with no track number show nothing.

## 2026.11.06.04 — 2026-11-06

- Fixed an error about a frozen color ("Cannot animate the 'Color' property") that could appear in Now Playing when a cover arrived while the song list was already showing, such as on first opening it or after a song with no cover.

## 2026.11.06.03 — 2026-11-06

- Choosing a song in floating search now opens its album in the song list, in track order with the song selected. Choosing an album shows exactly that album, not every album with a similar name. Sorting by a column or clearing the filters works as usual from there.
- Now Playing shows the whole sequence being played, including the songs already heard, with the current song marked and brought into the middle of the list. Scroll to any song and click it to play it.

## 2026.11.06.02 — 2026-11-06

- In floating search, Enter or a click now shows the artist, album or song in your library instead of playing it. A song is also selected in the list. Ctrl+Enter or Ctrl+click plays it, and an artist shuffles.
- Floating search shows more results in each section, and a section with more ends in a "Show all" row that lists them in place, up to 100.

## 2026.11.06.01 — 2026-11-06

- New floating search. Start typing in any view, or press Ctrl+K, and results appear over the app as you type: artists, albums, songs and playlists, with the strongest match first.
- Enter plays the highlighted result: a song plays on through its album, an album plays from the top, and an artist shuffles. Ctrl+Enter shows it in the song list instead, and Esc closes.
- It searches the whole library in memory and shows how long each search took. Accents are optional, and words can span fields, so "beatles abbey" finds the album.
- The highlighted result's cover colors the panel, and your recent picks appear when it opens.
- Turn it off in **Edit > Preferences > General > Use floating search**. Off means no shortcut, no menu entry and no search index in memory.
- Typing while a song is selected in the list now opens floating search rather than editing the song. Use F2 or click the selected song again to edit. With floating search off, typing works as before.

## 2026.11.05.02 — 2026-11-05

- New Now Playing view: a full-window stage for the song you're listening to. Open it by clicking the cover in the player, the expand button beside it, **View > Now Playing**, or F11. Esc takes you back and the music keeps playing.
- The stage takes its color from the cover: a soft backdrop that follows each song, with an accent picked to stay readable. The rest of WBTunes stays monochrome.
- The seek bar on the stage is the song's real waveform, so you can see the quiet parts and the loud parts before you jump to them. Hover for the time; the arrow keys seek 5 seconds.
- Up Next shows the songs coming in the queue. Click one to play it.

## 2026.11.05.01 — 2026-11-05

- Renaming an album, or changing a track or disc number, now moves the audio file in your managed folder automatically.
- Organize files now moves audio that's already inside the chosen folder instead of leaving the original behind. Audio from elsewhere is still copied, and the preview says which will happen.
- Canceling Organize files or moving files part way no longer leaves copies that aren't in the library.
- Fix copying from a shared library wrongly reporting songs as already in your library when the other computer had reused their internal IDs for different songs.
- Saving settings retries when the settings file is briefly busy.

## 2026.11.04.05 — 2026-11-04

- Song Info stays open when you use the previous and next buttons, showing the new song in the same window.
- Pulldowns in Song Info list only values that start with what you've typed.

## 2026.11.04.04 — 2026-11-04

- Pressing Enter while editing in the song list now opens the next song straight away, saving in the background. The list reloads when you finish editing.
- Fix an edit in the song list closing if the list was refreshing when it started.
- Song Info has previous and next buttons that save the current song and step through the song list.

## 2026.11.04.03 — 2026-11-04

- F2 now edits the selected song in the song list.
- Pressing Enter while editing in the song list saves and moves to the same field on the next song.
- Changing a title renames the file in your managed folder, keeping any track number and making long names and special characters safe.
- Smart playlists show a Playlist Order column with the order their rules generate, and new ones sort by it.
- "Move selected occurrence up" and "down" only appear when viewing a regular playlist.

## 2026.11.04.02 — 2026-11-04

- Fix an error when saving a new or edited smart playlist.
- Smart playlist limits can be selected by random, album, artist, genre, name, rating, last played, play count or date added, as in iTunes.
- Random smart playlists now keep their songs across reopening and restarts, replacing only songs that stop matching. Use the new Refresh Selection button to pick new ones.
- Edit Title, Artist and Composer directly in the song list: click the selected song again or press F2.
- The text cursor is now visible in dark mode.
- "Remove selected occurrences from this playlist" only appears when viewing a regular playlist.

## 2026.11.04.01 — 2026-11-04

- Copying from a shared library now asks what to do with tracks already in your library: overwrite them, add a new copy, or keep what you have.
- Tracks copied from a shared library get today's date as Date Added.
- Importing audio that's already inside the managed music folder moves it to its organized location instead of leaving a duplicate behind.
- Selections in the column browser, such as several albums, can be dragged onto a playlist or the library.
- The rules of built-in iTunes playlists and smart folders can now be viewed, including their media kind and "on this computer" conditions, and references to missing playlists are flagged.
- Smart playlist rules can use "media kind" and "location", and dropdowns in the rule editor show readable labels.

## 2026.11.03.02 — 2026-11-03

- The app now shows its full version (for example 2026.11.03.02) instead of dropping the build number.
- The version is set once in the project; the build and installer read it from there.

## 2026.11.03.01 — 2026-11-03

- Closing is faster: the final library export no longer spends about a second on each smart playlist.
- Smart playlists imported from iTunes with "limit to … selected by random" now work live and pick new songs each time they're opened; limits can also be set in the smart playlist editor.
- The smart playlist editor uses a date picker, takes "in the last" periods in weeks, days or hours, and suggests values from the library.
- Built-in iTunes playlists (Music, Audiobooks, Downloaded) keep their imported songs; folders and built-ins explain why they have no rules to edit.

## 0.3.68 — 2026-11-02

- Refreshed interface: roomier playlist sidebar with icons and folder chevrons, a cleaner player bar with search placeholder and field picker, one toolbar with a More menu, and a single status bar.
- Edit artwork directly on the Song Info Artwork tab (choose, drop or remove); shared artwork shows when editing several songs from one album.
- Monochrome color palette with alternating rows and dark title bars in dark mode; browser lists no longer turn white while closing.
- Faster browsing on large libraries: views, totals and browser lists refresh in parallel and use new indexes.
- The library XML export no longer blocks edits or play counts while it runs, and waits for a quiet moment before publishing.

## 0.3.67 — 2026-11-02

- Fix running `build.ps1` under Windows PowerShell 5.1.
- Internal cleanup: audio conversion no longer references the unused Conversion Staging folder.

## 0.3.66 — 2026-10-31

- Automatically organize managed audio into artist or album artist folders after metadata changes; compilations remain under Various Artists.

## 0.3.65 — 2026-10-31

- Fix editing metadata for multiple selected tracks when autocomplete fields are present.

## 0.3.64 — 2026-10-31

- Suggest existing artist, album, album artist, composer, grouping, and genre values while editing metadata.

## 0.3.63 — 2026-10-31

- Show Date Added in local time with both the date and time in the song list.
- Remember Home Sharing connections and restore online libraries automatically after a restart; disconnect and forget a computer when desired.

## 0.3.62 — 2026-10-30

- Improve per-monitor DPI rendering and load album artwork at a resolution suited to the current display scale.

## 0.3.61 — 2026-10-29

- Keep playlists visible when selected artwork is shown by fitting artwork to the available sidebar height.

## 0.3.60 — 2026-10-29

- Make context menus and nested menu items readable in both light and dark themes.

## 0.3.59 — 2026-10-29

- Fix dark mode title bar and menu dropdown colors and checkmarks.

## 0.3.58 — 2026-10-29

- Apply Light or Dark mode across every library view, match the menu bar to the theme, and simplify Albums by removing its view buttons and Now Playing panel.

## 0.3.57 — 2026-10-29

- Move library search beside the player, remove the duplicate library heading, and place the library summary in a bottom status bar.

## 0.3.56 — 2026-10-29

- Use a monochrome accent in the visual library and bring its dark palette to Songs and application dialogs when Dark mode is enabled. Restyle Preferences tabs to match.

## 0.3.55 — 2026-10-29

- Move Songs and Albums into the left sidebar as clean navigation items and add a Recently Added album gallery sorted by each album’s earliest Date Added track.
- Add a Views menu toggle for the column browser; keep it hidden by default in Albums and open the visual library once after upgrading.

## 0.3.54 — 2026-10-29

- Add an embedded Albums view with paged artist and album browsing, search/filter integration, persistent sort/navigation, and album Play/Shuffle actions.
- Use album artist with track artist fallback for visual artist identity and preserve album disc/track order.
- Add a visual playlist page that preserves ordered duplicate occurrences and uses the existing playback queue.
- Page long playlist views in batches of 60 and refresh album covers after artwork edits.
- Add a collapsible, resizable Now Playing panel with larger artwork and synchronized track details.

## 0.3.53 — 2026-10-28

- Reuse a current library XML snapshot when closing, while refreshing changed and time-sensitive playlists.
- Prevent unchanged export registration from repeatedly triggering background exports.

## 0.3.52 — 2026-10-28

- Match every word in a search independently, in any order.
- Buffer and smoothly start audio after seeking, and finish the previous output before starting the new one.

## 0.3.51 — 2026-10-28

- Speed up eligible library searches with a maintained substring index and common sort indexes.
- Cache browser facets and cancel searches superseded by newer input.
- Add a search benchmark command and correct portable ZIP path validation.

## 0.3.50 — 2026-10-28

- Reduce play counts by an entered amount from the track context menu.

## 0.3.49 — 2026-10-28

- Display last-played timestamps in the local time zone.
- Apply RadioStudio listening events in batches before refreshing the XML export.

## 0.3.48 — 2026-10-28

- Allow the XML export to replace a snapshot that RadioStudio is reading.

## 0.3.47 — 2026-10-28

- Show progress while the final library export completes when closing WBTunes.

## 0.3.46 — 2026-10-28

- Avoid repeated full-library scans when assigning RadioStudio export IDs, making the first XML export practical for large libraries.

## 0.3.45 — 2026-10-27

- Added stable phone-compatible track and playlist identities to the library XML export.
- Added a versioned RadioStudio integration contract with idempotent listening receipts and refreshed smart-playlist exports.

## 0.3.44 — 2026-10-27

- Made the sidebar resize grip consistently visible and easier to find in both themes.
- Themed scrollbars, column-browser borders, selection highlights, and dropdown controls for light and dark modes.

## 0.3.43 — 2026-10-27

- Fixed clicking the playback timeline during playback so one click seeks to the selected position.
- Reimport differing regular playlists as labeled duplicates while retaining the existing playlist; repeated imports of the same version do not create more copies.
- Upgrade supported older imported smart-playlist snapshots to editable live rules when the library is reimported. Unsupported rules remain snapshots.
- Widened and highlighted the sidebar resize grip.
