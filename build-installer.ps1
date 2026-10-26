param([string]$Compiler = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")
$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath $Compiler)) { throw "Inno Setup compiler not found: $Compiler" }
& (Join-Path $PSScriptRoot 'build.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
& $Compiler (Join-Path $PSScriptRoot 'installer\WBTunes.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed' }
