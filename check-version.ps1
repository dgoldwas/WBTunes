# Stops a build whose version isn't YYYY.MM.DD.#: the release date, then the count of that day's releases, from 1 with no
# leading zero (2026.12.29.1, then .2, ... .10). Releases up to 2026.12.28.01 padded the count to two digits; they keep their
# names, and .1 and .01 are the same version to the updater, so a day that has a .01 goes on with .2.
param([Parameter(Mandatory)][AllowEmptyString()][string]$Version, [string]$Changelog = (Join-Path $PSScriptRoot 'CHANGELOG.md'))
$ErrorActionPreference = 'Stop'
$date = [datetime]::MinValue
if ($Version -notmatch '^([0-9]{4}\.[0-9]{2}\.[0-9]{2})\.([1-9][0-9]*)\z' -or
    ![datetime]::TryParseExact($Matches[1], 'yyyy.MM.dd', [Globalization.CultureInfo]::InvariantCulture, 'None', [ref]$date)) {
    throw "The version must be YYYY.MM.DD.# (the day's release count, from 1 with no leading zero, like 2026.12.29.1); found '$Version'."
}
$day = $Matches[1]; $count = [int]$Matches[2]
# Every release has a heading in the changelog. Its own heading is there too, written the same way.
$last = Get-Content -LiteralPath $Changelog -Encoding UTF8 |
    ForEach-Object { if ($_ -match '^## ([0-9.]+)' -and $Matches[1] -ne $Version -and $Matches[1] -match "^$([regex]::Escape($day))\.([0-9]+)\z") { [int]$Matches[1] } } |
    Measure-Object -Maximum
if ($last.Count -and $last.Maximum -ge $count) { throw "$Version isn't newer than that day's earlier releases in the changelog; the next one is $day.$($last.Maximum + 1)." }
