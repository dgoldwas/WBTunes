# Product

<!-- impeccable:product-schema 1 -->

## Platform

windows

## Users

WBTunes is currently for its creator, who wants a better iTunes alternative on Windows. It may serve other users later.

## Product Purpose

WBTunes is a native Windows music-library manager for browsing, organizing, editing, converting, and playing a personal audio library. Its goal is to be faster and more optimized on Windows than iTunes; that comparative performance has not been established as a measured result.

## Positioning

The intended distinction is a Windows-focused alternative to iTunes, with performance and optimization for Windows as goals. Do not present superiority to iTunes as proven without comparative evidence.

## Operating Context

WBTunes runs as a Windows desktop app. It manages a local SQLite catalog and local audio files, imports and exports iTunes-style XML, and uses FFmpeg/FFprobe for audio metadata and conversion. Home Sharing is a preview feature; separate-computer and firewall behavior still need verification.

## Capabilities and Constraints

- The app supports library browsing and search, playlists, metadata and artwork editing, playback, conversion, managed-file organization, and iTunes XML interoperability.
- iTunes installation is not required.
- This is not a claim of full iTunes feature parity. See `README.md` and `docs/ITUNES-RESEARCH.md` for known limits.
- The desktop project targets .NET 8 and WPF on Windows.

## Brand Commitments

The product name is WBTunes. Existing icon and artwork assets are in `src/WBTunes.Desktop/Assets/`.

## Evidence on Hand

- Product workflows and known limitations: `README.md`.
- iTunes compatibility research: `docs/ITUNES-RESEARCH.md`.
- Existing product icon and artwork: `src/WBTunes.Desktop/Assets/`.
- No comparative performance benchmark against iTunes is documented here.

## Product Principles

- Prioritize Windows desktop workflows.
- Keep library and media operations safe and understandable.
- Preserve useful iTunes XML interoperability without requiring iTunes.
- Treat performance superiority as a goal until measured against iTunes.
