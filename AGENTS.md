When packaging a zip file always use / rather than \\ for directory structure.

Version numbering: `YYYY.MM.DD.#` (release date plus the count of that day's releases, starting at `1` with no zero padding: `2026.12.29.1`, then `.2`, … `.10`), as in our other apps. Tags are `v` plus the version, and installer names use it as is. Releases up to `2026.12.28.01` were padded to two digits; leave their names, tags and changelog headings alone. The updater treats `.1` and `.01` as the same version, so on a day that already has a padded release keep counting (`.01` is followed by `.2`); `check-version.ps1` enforces all this for a new version, against the tags and changelog headings. A version that is already released, padded or not, can be built again, so builds and local installers work between releases without a bump. Set it only in `<Version>` in `src/WBTunes.Desktop/WBTunes.Desktop.csproj` and bump it for every release build; `build.ps1` and `build-installer.ps1` read it from there and check that the published executable reports it. `build-installer.ps1 -Install` installs the result through a UAC prompt and refuses while WBTunes is running.

## Agent skills

### Issue tracker

Issues and specs live in GitHub Issues. See `docs/agents/issue-tracker.md`.

### Triage labels

Use the five canonical labels documented in `docs/agents/triage-labels.md`.

### Domain docs

This is a single-context repo. See `docs/agents/domain.md`.

## Spelling

Use American spelling everywhere: interface text, messages, the README and docs, the changelog, comments and new code (color, favorite, catalog, license, organize, recognize, center, gray, canceled, behavior). Don't rename existing identifiers, settings keys, file names, database fields or command-line options just to change their spelling, because saved data and scripts depend on them; if one has to change, keep the old name working.

## Install files

Keep only the newest build of each install file on disk. `prune-installers.ps1` removes older Setup files, portable zips and unpacked build folders from `artifacts` after each successful build; preview it with `-WhatIf`. When adding a new kind of versioned build output, add it to that script. Published GitHub releases are separate and stay.

## Testing never appears on Dan's screen

Tests must never put a window on Dan's screen, take focus, play sound through the speakers, or use the mouse, keyboard or clipboard. Run real-app tests on a separate hidden Windows desktop or without windows, and report anything that could not be tested that way. Python's subprocess ignores STARTUPINFO.lpDesktop: start the program with CreateProcessW and lpDesktop set, and confirm from inside the started program that it runs on the hidden desktop. (Dan, 2026-12-29)
