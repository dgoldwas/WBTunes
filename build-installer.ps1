param([string]$Compiler = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", [switch]$Install)
$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath $Compiler)) { throw "Inno Setup compiler not found: $Compiler" }
# build.ps1 -Installer publishes the framework-dependent payload, checks its version and prints the publish folder last.
& (Join-Path $PSScriptRoot 'build.ps1') -Installer | ForEach-Object { Write-Host $_; $publishRoot = "$_" }
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
$version = Get-Content -LiteralPath (Join-Path $publishRoot 'VERSION.txt') -Raw
if ($version -notmatch '^\d{4}\.\d{2}\.\d{2}\.\d{2}$') { throw "Unexpected version '$version'." }
& $Compiler "/DAppVersion=$version" "/DPayloadRoot=$publishRoot" (Join-Path $PSScriptRoot 'installer\WBTunes.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed' }
$setup = Join-Path $PSScriptRoot "artifacts\WBTunes-$version-Setup.exe"
Write-Output "Built $setup (SHA-256 $((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash))."

if ($Install) {
    # Setup elevates through UAC. Closing WBTunes runs its final library export, so let the user close it.
    if (Get-Process -Name 'WBTunes' -ErrorAction SilentlyContinue) { throw "WBTunes is running. Close it, then run: $setup" }
    $process = Start-Process -FilePath $setup -ArgumentList '/SILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Verb RunAs -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Setup exited with code $($process.ExitCode)." }
    $installed = Join-Path $env:ProgramFiles 'WarmButter\WBTunes\WBTunes.exe'
    if ((Get-Item -LiteralPath $installed).VersionInfo.ProductVersion -ne $version) { throw "Installed WBTunes.exe does not report version $version." }
    Write-Output "Installed WBTunes $version to $(Split-Path $installed)."
}

# Keep only the newest installer on disk.
& (Join-Path $PSScriptRoot 'prune-installers.ps1') -JustBuilt $setup
