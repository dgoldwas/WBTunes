param([switch]$Zip)
$ErrorActionPreference = 'Stop'
$projectRoot = $PSScriptRoot
$publishRoot = Join-Path $projectRoot 'artifacts\WBTunes-0.3.35-win-x64'
& dotnet publish (Join-Path $projectRoot 'src\WBTunes.Desktop\WBTunes.Desktop.csproj') -c Release -r win-x64 --self-contained true -o $publishRoot
if ($LASTEXITCODE -ne 0) { throw 'Release publish failed' }
Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination $publishRoot
Copy-Item -LiteralPath (Join-Path $projectRoot 'THIRD-PARTY-NOTICES.md') -Destination $publishRoot
Copy-Item -LiteralPath (Join-Path $projectRoot 'docs') -Destination $publishRoot -Recurse -Force
if ($Zip) {
  Add-Type -AssemblyName System.IO.Compression
  $archivePath = Join-Path $projectRoot 'artifacts\WBTunes-0.3.35-win-x64.zip'
  if (Test-Path -LiteralPath $archivePath) { throw 'Archive already exists; rename it before building another.' }
  $archive = [System.IO.Compression.ZipFile]::Open($archivePath, [System.IO.Compression.ZipArchiveMode]::Create)
  try {
    Get-ChildItem -LiteralPath $publishRoot -Recurse -File | ForEach-Object {
      $entry = [System.IO.Path]::GetRelativePath($publishRoot, $_.FullName).Replace('\', '/')
      [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $_.FullName, $entry, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
  } finally { $archive.Dispose() }
  $verify = [System.IO.Compression.ZipFile]::OpenRead($archivePath)
  try { if (@($verify.Entries | Where-Object { $_.FullName.Contains('\') }).Count -ne 0) { throw 'Archive contains backslash paths' } } finally { $verify.Dispose() }
}
Write-Output $publishRoot
