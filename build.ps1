# -Installer publishes the installer's payload instead of the portable folder: framework-dependent, so it runs on the
# machine-wide .NET 8 Desktop Runtime that Setup installs when it is missing and every installed Warm Butter .NET app
# shares. The portable folder and zip stay self-contained, so they run without installing anything.
param([switch]$Zip, [switch]$Installer)
$ErrorActionPreference = 'Stop'
$projectRoot = $PSScriptRoot
# The desktop project's <Version> is the only place the version is set: YYYY.MM.DD.# (release date, then the count of that day's releases, from 1 with no leading zero).
$project = Join-Path $projectRoot 'src\WBTunes.Desktop\WBTunes.Desktop.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
& (Join-Path $projectRoot 'check-version.ps1') -Version "$version"
if ($Zip -and $Installer) { throw 'The zip is the portable, self-contained build; build it without -Installer.' }
if ($Installer) {
  $publishRoot = Join-Path $projectRoot "artifacts\WBTunes-$version-win-x64-installer"
  # Start empty, so no file from an earlier (self-contained) publish ends up in the installer.
  if (Test-Path -LiteralPath $publishRoot) { Remove-Item -LiteralPath $publishRoot -Recurse -Force }
  & dotnet publish $project -c Release -r win-x64 --self-contained false -o $publishRoot
  if ($LASTEXITCODE -ne 0) { throw 'Release publish failed' }
  if ((Test-Path -LiteralPath (Join-Path $publishRoot 'coreclr.dll')) -or (Test-Path -LiteralPath (Join-Path $publishRoot 'PresentationCore.dll'))) { throw 'The installer payload contains the .NET runtime; it must be framework-dependent.' }
} else {
  $publishRoot = Join-Path $projectRoot "artifacts\WBTunes-$version-win-x64"
  & dotnet publish $project -c Release -r win-x64 --self-contained true -o $publishRoot
  if ($LASTEXITCODE -ne 0) { throw 'Release publish failed' }
}
if ((Get-Item -LiteralPath (Join-Path $publishRoot 'WBTunes.exe')).VersionInfo.ProductVersion -ne $version) { throw "The published WBTunes.exe does not report version $version." }
$cliProject = Join-Path $projectRoot 'src\WBTunes.Cli\WBTunes.Cli.csproj'
$cliSelfContained = if ($Installer) { 'false' } else { 'true' }
& dotnet publish $cliProject -c Release -r win-x64 --self-contained $cliSelfContained -o $publishRoot
if ($LASTEXITCODE -ne 0) { throw 'WBTunes CLI publish failed' }
Set-Content -LiteralPath (Join-Path $publishRoot 'VERSION.txt') -Value $version -NoNewline

# Pinned LGPL shared Windows FFmpeg build used by WBTunes audio conversion.
$ffmpegRelease = 'autobuild-2026-10-27-18-38'
$ffmpegArchiveName = 'ffmpeg-N-128121-g86444dd368-win64-lgpl-shared.zip'
$ffmpegSha256 = '73df3df691df61cdfc5cd3ae14f20da8d7aa2016c959df98ddb9bacfbe0fe7af'
$cacheRoot = Join-Path $projectRoot "artifacts\.cache\ffmpeg-$ffmpegRelease"
$archivePath = Join-Path $cacheRoot $ffmpegArchiveName
$extractRoot = Join-Path $cacheRoot 'extracted'
$ffmpegRoot = Join-Path $extractRoot 'ffmpeg-N-128121-g86444dd368-win64-lgpl-shared'
New-Item -ItemType Directory -Path $cacheRoot -Force | Out-Null
if (!(Test-Path -LiteralPath $archivePath)) {
  $ffmpegUrl = "https://github.com/dgoldwas/ffmpeg-builds/releases/download/ffmpeg-N-128121-g86444dd368-win64-lgpl-shared/$ffmpegArchiveName"
  Invoke-WebRequest -Uri $ffmpegUrl -OutFile $archivePath
}
$actualSha256 = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actualSha256 -ne $ffmpegSha256) { throw "FFmpeg archive checksum mismatch. Expected $ffmpegSha256; got $actualSha256." }
if (!(Test-Path -LiteralPath (Join-Path $ffmpegRoot 'bin\ffmpeg.exe'))) {
  Expand-Archive -LiteralPath $archivePath -DestinationPath $extractRoot -Force
}
$ffmpegExe = Join-Path $ffmpegRoot 'bin\ffmpeg.exe'
$ffprobeExe = Join-Path $ffmpegRoot 'bin\ffprobe.exe'
$toolsRoot = Join-Path $publishRoot 'tools'
New-Item -ItemType Directory -Path $toolsRoot -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $ffmpegRoot 'bin') -File | Where-Object { $_.Extension -eq '.dll' -or $_.Name -in @('ffmpeg.exe', 'ffprobe.exe') } | ForEach-Object {
  Copy-Item -LiteralPath $_.FullName -Destination $toolsRoot -Force
}
Copy-Item -LiteralPath (Join-Path $ffmpegRoot 'LICENSE.txt') -Destination (Join-Path $toolsRoot 'FFmpeg-LICENSE.txt') -Force
# FFmpeg writes its banner to stderr; Windows PowerShell 5.1 treats redirected stderr as errors under 'Stop'.
$ErrorActionPreference = 'Continue'
$versionText = (& $ffmpegExe -version 2>&1 | ForEach-Object { "$_" } | Select-Object -First 1) -join "`n"
$buildConfig = (& $ffmpegExe -buildconf 2>&1 | ForEach-Object { "$_" } | Out-String)
$ErrorActionPreference = 'Stop'
if ($LASTEXITCODE -ne 0) { throw 'FFmpeg build information could not be read' }
@(
  $versionText
  "Build source: https://github.com/dgoldwas/ffmpeg-builds/releases/tag/ffmpeg-N-128121-g86444dd368-win64-lgpl-shared"
  'FFmpeg source: https://github.com/FFmpeg/FFmpeg/tree/86444dd36834875f274f57705762c5448379d644'
  "FFmpeg archive SHA-256: $ffmpegSha256"
  'Build configuration:'
  $buildConfig
) | Set-Content -LiteralPath (Join-Path $toolsRoot 'FFmpeg-BUILD.txt') -Encoding utf8

Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination $publishRoot
Copy-Item -LiteralPath (Join-Path $projectRoot 'CHANGELOG.md') -Destination $publishRoot
Copy-Item -LiteralPath (Join-Path $projectRoot 'THIRD-PARTY-NOTICES.md') -Destination $publishRoot
Copy-Item -LiteralPath (Join-Path $projectRoot 'LICENSE') -Destination (Join-Path $publishRoot 'LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $projectRoot 'docs') -Destination $publishRoot -Recurse -Force
if ($Zip) {
  # ZipFile lives in a separate assembly on Windows PowerShell 5.1, which also lacks Path.GetRelativePath.
  Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
  $entryRoot = (Resolve-Path -LiteralPath $publishRoot).Path.TrimEnd('\') + '\'
  $zipPath = Join-Path $projectRoot "artifacts\WBTunes-$version-win-x64.zip"
  if (Test-Path -LiteralPath $zipPath) { throw 'Archive already exists; rename it before building another.' }
  $archive = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
  try {
    Get-ChildItem -LiteralPath $publishRoot -Recurse -File | ForEach-Object {
      $entry = $_.FullName.Substring($entryRoot.Length).Replace('\', '/')
      [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $_.FullName, $entry, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
  } finally { $archive.Dispose() }
  $verify = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
  try { if (@($verify.Entries | Where-Object { $_.FullName.Contains('\') }).Count -ne 0) { throw 'Archive contains backslash paths' } } finally { $verify.Dispose() }
}
# build-installer.ps1 does this itself once Setup is built.
if (!$Installer) { & (Join-Path $PSScriptRoot 'prune-installers.ps1') -JustBuilt $publishRoot }
Write-Output $publishRoot
