# Frequently asked questions

Answers to the questions people ask most about WBTunes. The full guide is in the [README](../README.md); inside WBTunes, press **F1** or choose **Help → WBTunes Help** for both.

## Setting up

### What is WBTunes?

A music-library manager for Windows. It keeps your songs, playlists, smart playlists, ratings and play counts in its own fast database, plays them, edits their tags and artwork, converts them, and keeps the files organized. It is made for people with an iTunes library who want to leave iTunes behind on Windows. iTunes doesn't need to be installed.

### Which versions of Windows does it run on?

Windows 10 or 11, 64-bit. The installer includes FFmpeg, and installs the Microsoft .NET 8 Desktop Runtime, which WBTunes needs, if it isn't on the computer yet (downloading it from Microsoft needs an internet connection). The portable zip needs nothing installed. There is no Mac version.

### How do I bring my iTunes library across?

In iTunes, choose **File → Library → Export Library…** to save an XML file, or use the `iTunes Library.xml` iTunes keeps beside its library if **Share iTunes Library XML with other applications** is on. In WBTunes, choose **File → Import external iTunes/WBTunes XML…**. Songs, playlists and folders come across with their ratings, play counts, dates and IDs. The audio files stay where they are.

### Can I import again after more changes in iTunes?

Yes. Importing again adds what's new and keeps what you've changed in WBTunes since, including play counts. Songs missing from the newer export are kept, not removed.

### Do my smart playlists come across?

Most do, as live rules you can edit. Rules WBTunes can't translate keep the songs they held at the time of the export, and the import log in `Music/WBTunes/Import Logs` lists them.

### Which audio formats can it play?

MP3, AAC and ALAC (`.m4a`), FLAC, WAV, AIFF, Ogg Vorbis, Opus, WMA, APE, WavPack, Musepack and more. Anything FFmpeg can decode will play. Copy-protected iTunes Store songs (`.m4p`) can't be played or converted.

### Where is my library kept?

In your Windows Music folder, under `WBTunes`: the database, settings, backups and logs. Songs you add are copied to `Music/WBTunes/Media` unless you change that in **Edit → Preferences → Files**. Uninstalling WBTunes leaves all of it in place.

### How do I back up my library?

Use **Edit → Preferences → Advanced → Back up library database**. Copying the database file while WBTunes is open can miss recent changes. Back up your audio files as you normally would; the database holds the catalog, not the music.

## Adding and organizing music

### How do I add music?

Drag files or folders from Explorer onto the window, onto the library or onto a playlist. Or use **File → Add audio files…** or **Import audio folder…**. Folders are searched all the way down, and songs already in the library aren't added twice.

### How do I edit, convert or play several albums at once?

Select the albums in the column browser with Ctrl or Shift, then right-click one of them. The commands act on every song listed for those albums, so you don't have to select the songs too. This works in the other columns as well, such as Genre and Artist. If the browser is hidden, turn on **View → Column browser**.

### How do I copy songs or an album to a folder or USB drive?

Drag them from WBTunes to the desktop or a folder in Explorer. Select several songs to copy them together, or drag an album's cover from Albums to take the whole album. From a Home Sharing library, drag selected songs or an album in the column browser directly to the folder. You don't need to import the songs first. The originals stay in place.

### Will WBTunes move or rename my files?

Only files in its own media folder, and only when you change the details they're named after (artist, album, title, track number) or ask it to organize them. Songs imported from an iTunes XML stay where they are. **Library → Consolidate Library…** copies everything into the media folder if you'd like it all in one place, checking each copy before the old file is removed.

### Several albums are in the same folder. Can WBTunes separate them?

Yes. iTunes cut long folder names short, so albums whose names start alike often share one. Right-click any of those albums and choose **Clean Up Album Folders…**. WBTunes shows where each file will go, then gives every album its own folder and restores full file names. To do this for all of them at once, and restore every other folder name iTunes cut short, choose **Library → Clean Up All Album Folders…**. Your playlists, ratings and play counts stay the same.

### Why is a song in my library twice?

iTunes sometimes listed one audio file as two songs, and importing its library brings both along. Choose **Library → Find Duplicate Entries…** to merge them. Play counts are added together, playlists keep the song, and the audio file isn't touched. Separate copies of a song in different files aren't included.

### Does editing a song change the file?

Get Info (**Ctrl+I**) writes title, artist, album, artwork and the other common tags into the file itself, so other players see the change. Ratings, play counts and play dates are kept in WBTunes' database only.

### My library has grown much bigger than the music in it. Why?

Select songs or right-click an album and choose **Find Missing Artwork** to check just those files. Preview the cover before adding it. Images fit within 800 × 800 pixels.

Large album covers embedded in every song add up quickly. **Library → Artwork Cleanup…** finds covers larger than any screen needs and makes them smaller, keeping a copy of each original.

### How do I find something quickly?

Start typing anywhere in the window (or press **Ctrl+K**) to open floating search, which finds artists, albums, songs and playlists as you type. **Enter** shows the result; **Ctrl+Enter** plays it.

## Playing music

### When does a play count go up?

When a song plays all the way to the end. Skipping to the next song, stopping, or starting another song doesn't count. To fix a count by hand, select songs and choose **Song → Play count**, or right-click them.

### What's the Now Playing view?

Press **F11**, or click the cover in the player, for a full-window view of the song that's playing: a big cover, the waveform to seek with, and everything queued around it. **Esc** goes back to the library and the music keeps playing.

### Does WBTunes remember where I stopped in an audiobook?

Yes. An audiobook picks up where you left it. Press **Previous** to start it from the beginning.

## Sharing and other apps

### Can I play my library on my TV or another device?

Yes, with the DLNA media server. Turn it on in **Edit → Preferences → Sharing**, and players on your home network, such as Kodi or VLC on an NVIDIA Shield, Windows Media Player or a networked receiver, can browse the library and play it while WBTunes is open. Only devices on your own private network are answered.

### How do I listen to my library on another computer?

Install WBTunes on both and use **Sharing → Home Sharing…**: start sharing on the computer with the music, copy the connection code, and paste it on the other one. You can browse and play the shared library, and drag songs across to copy them. Home Sharing is a preview, tested so far on a local network.

### How do I send an album to a friend?

Right-click the album or songs and choose **Share…** (**Ctrl+Shift+S**). WBTunes zips them and copies a download link to the clipboard. The link reaches your computer through Tailscale Funnel, so Tailscale must be installed and signed in, and it works while WBTunes is open. **Sharing → Active Shares…** shows download counts, sets a password, or stops a share.

### Can RadioStudio, or another app that reads iTunes libraries, use WBTunes?

Yes. WBTunes keeps `WBTunes Library.xml`, an iTunes-style library file, up to date in `Music/WBTunes`. Point the other app at it. Changes made to that file directly are overwritten; make them in WBTunes.

## Updates and help

### How do I update WBTunes?

WBTunes checks for a new version shortly after it opens and every six hours. When there is one, **Update Available** appears at the bottom of the sidebar; click it to download and install it. **Help → Check for Updates…** checks straight away. No GitHub account is needed.

### What changed in the latest version?

**Help → What's new** opens the [list of changes](../CHANGELOG.md) for each version.

### I found a bug, or something's missing. Where do I say so?

**Help → Report a problem…** opens a new issue on GitHub with your WBTunes and Windows versions filled in. Say what happened, what you expected, and how to make it happen again.

### Is WBTunes free?

Yes. It's open source under the [MIT License](../LICENSE), made by [Warm Butter Design](https://warmbutter.com). Use it, change it and share it freely.
