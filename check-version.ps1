# Stops a build whose new version isn't YYYY.MM.DD.#: the release date, then the count of that day's releases, from 1 with no
# leading zero (2026.12.29.1, then .2, ... .10). A version that is already released can always be built again, so builds keep
# working between releases. Releases up to 2026.12.28.01 padded the count to two digits; they keep their names, and .1 and .01
# are the same version to the updater, so a day that has a .01 goes on with .2.
param([Parameter(Mandatory)][AllowEmptyString()][string]$Version, [string]$Changelog = (Join-Path $PSScriptRoot 'CHANGELOG.md'), [string[]]$Tags)
$ErrorActionPreference = 'Stop'
if (!$PSBoundParameters.ContainsKey('Tags') -and (Get-Command git -ErrorAction SilentlyContinue)) {
    # Without a repository there are no tags; Windows PowerShell 5.1 would treat git saying so as an error under 'Stop'.
    $ErrorActionPreference = 'Continue'
    $Tags = @(& git -C $PSScriptRoot tag --list 'v*' 2>$null)
    $ErrorActionPreference = 'Stop'
}
$headings = @(Get-Content -LiteralPath $Changelog -Encoding UTF8 | ForEach-Object { if ($_ -match '^## ([0-9.]+)') { $Matches[1] } })
if ($Version -and $Tags -contains "v$Version") { return }
# A copy of the source without its tags still knows the padded releases, all of them in the past, by their changelog headings.
if ($Version -match '^[0-9]{4}(\.[0-9]{2}){3}\z' -and $headings -contains $Version -and [version]$Version -le [version]'2026.12.28.01') { return }
$date = [datetime]::MinValue
if ($Version -notmatch '^([0-9]{4}\.[0-9]{2}\.[0-9]{2})\.([1-9][0-9]*)\z' -or
    ![datetime]::TryParseExact($Matches[1], 'yyyy.MM.dd', [Globalization.CultureInfo]::InvariantCulture, 'None', [ref]$date)) {
    throw "A new version must be YYYY.MM.DD.# (the day's release count, from 1 with no leading zero, like 2026.12.29.1); found '$Version'. If it is already released, get its tag with: git fetch --tags"
}
$day = $Matches[1]; $count = [int]$Matches[2]
# The version's own changelog heading, written the same way, doesn't count as an earlier release.
$last = @($Tags -replace '^v') + $headings |
    ForEach-Object { if ($_ -ne $Version -and $_ -match "^$([regex]::Escape($day))\.([0-9]+)\z") { [int]$Matches[1] } } |
    Measure-Object -Maximum
if ($last.Count -and $last.Maximum -ge $count) { throw "$Version isn't newer than that day's earlier releases; the next one is $day.$($last.Maximum + 1)." }
