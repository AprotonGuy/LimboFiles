# LIMBOFILES — Temporary File Vault & Creative Asset Viewer

A Windows holding area for files between "downloaded" and "decided where it belongs".
Files live in `%LOCALAPPDATA%\LIMBOFILES\Vault`, never in Desktop, Documents or Downloads.

## Build, test, run

```powershell
dotnet build LimboFiles.sln
dotnet test tests/LimboFiles.Tests
dotnet run --project src/LimboFiles.App
```

Requires the .NET 10 SDK. When the repo sits on a network share, `Directory.Build.props`
puts `bin/obj` in `%USERPROFILE%\LIMBOFILES-dev-build\` (Windows won't run executables from the share).

## Installer

```powershell
powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

Creates `%USERPROFILE%\LIMBOFILES-dev-build\setup\LIMBOFILES-Setup` (+ zip). Hand that folder/zip to a user: they double-click
**Install LIMBOFILES.cmd** (per-user, no admin). Uninstall via Settings → Apps; stored files are kept. See `installer/README-INSTALL.txt`.

## Customising the look

- Colours: `src/LimboFiles.App/Themes/Tokens.Dark.xaml` and `Tokens.Light.xaml` (same keys in both).
- Control styles: `src/LimboFiles.App/Themes/LimboTheme.xaml`.
- App icon: replace `src/LimboFiles.App/Assets/LIMBOFILES.ico`.
## Layout

| Project | Role |
|---|---|
| `src/LimboFiles.Core` | Vault, SQLite metadata, import/delete/recovery. No UI code; fully tested. |
| `src/LimboFiles.App` | WPF desktop app (MVVM). All colours/styles: `Themes/LimboTheme.xaml`. |
| `tests/LimboFiles.Tests` | xUnit tests; each runs in a throwaway vault under `%TEMP%`. |

## Storage

```
%LOCALAPPDATA%\LIMBOFILES\
  Database\limbofiles.db   SQLite metadata (WAL)
  Vault\{id}\original\     the stored file or folder (read-only)
  Staging\                 in-progress imports
  Thumbnails\              thumbnail cache (regenerable)
  Settings\                settings
  Logs\                    daily logs (14 days)
```

For testing, set `LIMBOFILES_VAULT_ROOT` to point the app at a different vault folder.

Progress and known issues: [docs/PROGRESS.md](docs/PROGRESS.md), [docs/KNOWN_ISSUES.md](docs/KNOWN_ISSUES.md).
