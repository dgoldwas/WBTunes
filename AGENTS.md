When packaging a zip file always use / rather than \\ for directory structure.

Version numbering: `YYYY.MM.DD.##` (release date plus a two-digit build number for that day, starting at `01`), as in our other apps. Set it only in `<Version>` in `src/WBTunes.Desktop/WBTunes.Desktop.csproj` and bump it for every release build; `build.ps1` and `build-installer.ps1` read it from there and check that the published executable reports it. `build-installer.ps1 -Install` installs the result through a UAC prompt and refuses while WBTunes is running.

## Agent skills

### Issue tracker

Issues and specs live in GitHub Issues. See `docs/agents/issue-tracker.md`.

### Triage labels

Use the five canonical labels documented in `docs/agents/triage-labels.md`.

### Domain docs

This is a single-context repo. See `docs/agents/domain.md`.
