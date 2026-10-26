# Third-party components

WBTunes is an independently developed application. Apple and iTunes are trademarks of Apple Inc. No Apple binaries, artwork, icons, or program code are included.

The application uses Microsoft .NET 8 / Windows Desktop (MIT), Microsoft.Data.Sqlite 8 and SQLitePCLRaw (MIT / Apache-2.0; SQLite itself is public domain), and NAudio 2.2.1 (MIT). Dependency versions and transitive packages can be listed with `dotnet list src/WBTunes.Desktop package --include-transitive`.

NAudio: https://github.com/naudio/NAudio/blob/master/license.txt
Microsoft .NET: https://github.com/dotnet/runtime/blob/main/LICENSE.TXT
Microsoft.Data.Sqlite: https://github.com/dotnet/efcore/blob/main/LICENSE.txt
SQLitePCLRaw: https://github.com/ericsink/SQLitePCL.raw/blob/master/LICENSE.TXT

FFmpeg and ffprobe are external programs and are not included in this distribution. Install or supply an appropriate FFmpeg build separately; its license depends on the build configuration. WBTunes invokes the local programs without uploading audio. See https://ffmpeg.org/legal.html and the license accompanying your FFmpeg distribution.
