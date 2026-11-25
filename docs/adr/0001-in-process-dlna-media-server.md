# 0001. In-process, hand-written DLNA media server

Date: 2026-11-25. Status: accepted.

## Context

WBTunes should let network players browse and play the library over DLNA/UPnP. The devices that matter are an NVIDIA Shield (Kodi or VLC as the client) and an Onkyo receiver's built-in network music client. Very little of the library is ALAC.

WBTunes already has two servers written directly on `TcpListener`: `ShareServer` (HTTP with byte ranges) and `HomeShareServer`.

## Decision

- WBTunes is a DLNA **media server** for audio only. It does not act as a renderer or a control point.
- The server is written in `WBTunes.Audio` on `TcpListener` and a UDP multicast socket, with no new package. `HttpListener` needs an administrator URL reservation to listen beyond localhost, Kestrel adds the ASP.NET runtime to the self-contained installer, and the .NET UPnP server libraries are unmaintained or cover discovery only.
- The server runs inside the desktop app and stops when the app closes. There is no tray mode, service or headless command.
- It is off by default and answers only clients on the computer's local subnets, because DLNA has no authentication. URLs carry track IDs, never file paths.
- Object IDs are stateless: `t<trackId>` for tracks, the lowest track ID of the group for albums, artists and genres, and `p<playlistId>.<position>` for playlist entries.
- Files are served in their original format. Transcoding is deferred until a format a target device can't play turns out to matter.
- Plays over DLNA do not change play counts: renderers prefetch and re-request ranges, so playing to the end can't be told reliably.

## Consequences

- No new dependency or installer growth; the HTTP request and range code is shared with `ShareServer`.
- Device-specific quirks are ours to handle. They are added per device, starting with the Onkyo receiver, behind a profile keyed on the client's User-Agent.
- An album's or artist's ID changes if its lowest-numbered track is removed; clients re-browse.
- The installer adds a private-profile Windows Firewall rule for `WBTunes.exe` and removes it on uninstall.
