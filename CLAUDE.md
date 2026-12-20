# OpenLock

Free, open-source mod picker for Deadlock. Users switch mods on, pick colors and sounds, press Apply; OpenLock builds or downloads each mod and drops it into the game's `addons` folder. "Remove all" and "Undo last change" put things back.

The source here was recovered from the 0.1.0 release binary (MIT, see `LICENSE`) by decompiling it with ILSpy and tidying the decompiler output. A rebuild decompiles back to the same code, so behavior matches 0.1.0. Keep the MIT notice.

## Layout

- `OpenLock.csproj`: .NET 10, WinForms, x64. `EnableWindowsTargeting` lets the Windows build compile on Linux.
- `src/`
  - `Program.cs`: entry point. `--selftest [gameDir] [--net]` runs the self-test in the console instead of opening the window.
  - `MainForm.cs`: the window. A WebView2 control serves `ui/` from embedded resources under the fake host `https://openlock.app/` and answers the UI's messages.
  - `Game.cs`: finds Deadlock (Steam registry key + `libraryfolders.vdf`), reads the build id from `appmanifest_1422450.acf`, patches `gameinfo.gi`.
  - `Installer.cs`: plan / apply / remove all / undo. State, history and cache live in the data dir.
  - `Mods.cs`: the mod catalog (13 mods) and how each one is built.
  - `Formats.cs`: Source 2 file surgery: solid-color BC7/BC3 textures, Panorama stylesheet `@define` edits, PCM16 sound swaps, resource block rebuilding.
  - `Synth.cs`: the 13 synthesized sounds (pure math, no third-party audio).
  - `SelfTest.cs`: builds every generated mod from the real game files and runs the installer against a scratch copy of the game folder.
  - `BuildContext.cs`, and the small records `ModDef`, `Option`, `Choice`, `Wanted`, `Installed`, `State`, `PlanStep`.
- `ui/`: `index.html`, `app.css`, `app.js` (plain JS, no build step), embedded into the assembly.
- `OpenLock-0.1.0.zip`: the original release, kept as reference, not in git.

## How it works

- **UI bridge.** JS posts `{id, cmd, ...}` with `window.chrome.webview.postMessage`; C# replies `{id, ok, result}` or `{id, ok:false, error}`, and pushes `{event:"progress", text}` while working. Commands: `init`, `status`, `pickGame`, `plan`, `apply`, `removeAll`, `undo`, `openAddons`, `openUrl`.
- **Mod sources.** `generated`: built on Apply from the user's own `game/citadel/pak01_dir.vpk` (hero color, soul orbs, health bars, 6 sound mods), so nothing from Valve ships with the app. `gamebanana`: downloaded from the author's GameBanana page (API v11), cached as `cache/gb_<fileId>.zip`; the zip must hold exactly one `.vpk`.
- **Install slots.** Each mod becomes `pak50_dir.vpk`…`pak99_dir.vpk` in `game/citadel/addons`. Lower numbers win in Deadlock, so other managers' mods keep priority. A slot is never taken if a foreign file sits there.
- **Ownership.** `state.json` stores each written file's SHA-256 and a key `buildId|modId|options`. OpenLock only changes or deletes files whose hash still matches. A build id change marks generated mods "outdated".
- **gameinfo.gi.** Adds `Game citadel/addons` before `Game citadel` (plus `Mod`/`Write` lines if missing), saves `gameinfo.gi.openlock-backup`. Steam resets the file on game updates; the next Apply re-patches.
- **Undo.** Every Apply / Remove all snapshots the current OpenLock files + state into `history/<timestamp>/`; the last 12 are kept.
- **Data dir.** `%LOCALAPPDATA%\OpenLock`, or `$OPENLOCK_DATA` if set: `settings.json`, `gamedir.txt`, `state.json`, `history/`, `cache/`, `WebView2/`.

## Build and test

```
dotnet build -c Release                       # Windows exe, builds on Windows or Linux
bin/Release/net10.0-windows/OpenLock.exe --selftest [gameDir] [--net]
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

- The self-test reads the real game files and writes only to a temp folder. `--net` also downloads two small GameBanana mods.
- Everything except the window is plain .NET and already runs on Linux: compiling `src/*.cs` without `MainForm.cs` and `Program.cs` into a `net10.0` console app and calling `SelfTest.Run` passes all checks against a Proton install of Deadlock (verified on build 27545739).
- Never point a test at a real `addons` folder or `gameinfo.gi`. Use the self-test's scratch folder or a copy.

## Windows-only parts (what a Linux port has to replace)

- `MainForm.cs`: WinForms + WebView2 window, `FolderBrowserDialog`, `explorer.exe` for "Open addons folder".
- `Game.Find()`: reads Steam's path from the Windows registry. On Linux Steam lives in `~/.local/share/Steam`, `~/.steam/steam` or the Flatpak path `~/.var/app/com.valvesoftware.Steam/.local/share/Steam`; Deadlock runs through Proton but its files and mod folders are the same.
- `Program.cs`: `AttachConsole` from kernel32 for `--selftest` output.
- `ui/app.js`: talks to `window.chrome.webview`, which only exists inside WebView2.

## Known gaps

- `README.md` mentions `tests/ui-e2e.mjs` and `docs/screenshot.png`; neither was in the release, so they don't exist yet.
- Nullable warnings come from the decompile (lost `?` annotations); harmless, clean up when touching a file.
- Hardcoded game paths in `Mods.cs` (sound file names, `unit_status_v2.vcss_c`, orb materials) break when Valve renames them; the self-test catches that.
