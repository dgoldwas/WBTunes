# Checks the version rule in check-version.ps1 against a throwaway changelog.
$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot '..\check-version.ps1'
$changelog = [IO.Path]::GetTempFileName()
try {
    Set-Content -LiteralPath $changelog -Encoding utf8 -Value '# Update log', '## 2026.12.30.10 - x', '## 2026.12.30.9 - x', '## 2026.12.29.1 - x', '## 2026.12.28.01 - x'
    $cases = [ordered]@{
        '2026.12.29.1' = $true; '2026.12.29.2' = $true; '2026.12.28.2' = $true; '2026.12.30.10' = $true; '2026.12.30.11' = $true; '2026.12.31.1' = $true
        # Padded, missing or zero daily number; not a date; the same as or older than another release of that day.
        '2026.12.31.01' = $false; '2026.12.28.01' = $false; '2026.12.31' = $false; '2026.12.31.' = $false; '2026.12.31.0' = $false; '' = $false
        '2026.12.1.1' = $false; '2026.13.01.1' = $false; '2026.12.31.1.1' = $false; '2026.12.28.1' = $false; '2026.12.30.8' = $false
    }
    foreach ($case in $cases.GetEnumerator()) {
        $reason = ''; try { & $script -Version $case.Key -Changelog $changelog } catch { $reason = $_.Exception.Message }
        if (($reason -eq '') -ne $case.Value) { throw "'$($case.Key)' should be $(if ($case.Value) { 'accepted' } else { 'refused' }). $reason" }
        Write-Output "PASS '$($case.Key)' $(if ($case.Value) { 'accepted' } else { "refused: $reason" })"
    }
}
finally { Remove-Item -LiteralPath $changelog }
