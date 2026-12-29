# Third-party components

WBTunes is an independently developed application. Apple and iTunes are trademarks of Apple Inc. No Apple binaries, artwork, icons, or program code are included.

The application uses Microsoft .NET 8 / Windows Desktop (MIT), Microsoft.Data.Sqlite 8 and SQLitePCLRaw (MIT / Apache-2.0; SQLite itself is public domain), and NAudio 2.2.1 (MIT). Dependency versions and transitive packages can be listed with `dotnet list src/WBTunes.Desktop package --include-transitive`.

NAudio: https://github.com/naudio/NAudio/blob/master/license.txt
Microsoft .NET: https://github.com/dotnet/runtime/blob/main/LICENSE.TXT
Microsoft.Data.Sqlite: https://github.com/dotnet/efcore/blob/main/LICENSE.txt
SQLitePCLRaw: https://github.com/ericsink/SQLitePCL.raw/blob/master/LICENSE.TXT

This distribution includes FFmpeg and ffprobe from the BtbN LGPL shared Windows build, release `autobuild-2026-10-27-18-38`, FFmpeg revision `g86444dd368`. Its LGPL v3 license is included at `tools/FFmpeg-LICENSE.txt`; the exact build configuration and upstream source references are included at `tools/FFmpeg-BUILD.txt`. The build is dynamically linked to its accompanying DLLs in `tools/`. Upstream project: https://github.com/FFmpeg/FFmpeg. The unchanged build and its source code: https://github.com/dgoldwas/ffmpeg-builds/releases/tag/ffmpeg-N-128121-g86444dd368-win64-lgpl-shared. Build project: https://github.com/BtbN/FFmpeg-Builds. See https://ffmpeg.org/legal.html and the included license for terms.

## iTunes smart-playlist format research

The smart rule decoder uses format information from [itunes_smartplaylist](https://github.com/cvzi/itunes_smartplaylist).

MIT License

Copyright (c) cuzi 2018

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
