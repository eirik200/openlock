# OpenLock

Free, open-source mod picker for Deadlock, for Windows and Linux. Users switch mods on, pick colors and sounds, press Apply; OpenLock builds or downloads each mod and drops it into the game's `addons` folder. "Remove all" and "Undo last change" put things back.

The engine was recovered from the 0.1.0 release binary (MIT, see `LICENSE`) by decompiling it with ILSpy and tidying the output; a rebuild of that code decompiled back to the same logic. Since then the WinForms/WebView2 window was replaced with Photino so it runs on Linux too, and the UI was redesigned. Keep the MIT notice.

## Layout

- `OpenLock.csproj`: .NET 10, `net10.0`, Photino.NET for the window. A publish drops native `.pdb` files (libSkiaSharp.pdb alone is 89 MB).
- `src/`
  - `Program.cs`: entry point. `--selftest [gameDir] [--net]` runs the self-test in the console instead of opening the window. A failure to open the window goes to `Startup.Failed`.
  - `Startup.cs`: what the player sees when the window can't open (WebKitGTK or WebView2 missing): a plain message on the console, in a message box (Windows) or zenity/kdialog (Linux), and in `error.log` in the data dir.
  - `AppWindow.cs`: the Photino window. Serves `ui/` from embedded resources at `app://localhost/` and answers the UI's messages. WebView2 on Windows, WebKitGTK 4.1 on Linux.
  - `Game.cs`: finds Deadlock and patches `gameinfo.gi`. `Find()` searches Steam roots (Windows: HKCU/HKLM registry, Program Files, fixed drives; Linux: `~/.local/share/Steam`, `$XDG_DATA_HOME/Steam`, `~/.steam/*`, Flatpak, Snap, `~/Games`, and every mounted disk from `/proc/self/mounts`, which covers Steam Deck SD cards), each root's libraries from `libraryfolders.vdf`, and the install folder named in `appmanifest_1422450.acf`. `Resolve(picked)` turns any folder in or just above Deadlock (game, citadel, addons, common, steamapps, a library, a Steam folder) into the Deadlock folder; `NotDeadlock` is the message when it isn't one. Also reads the build id.
  - `Installer.cs`: plan / apply / remove all / undo. State, history and cache live in the data dir.
  - `Mods.cs`: the mod catalog (13 mods) and how each one is built.
  - `Formats.cs`: Source 2 file surgery: solid-color BC7/BC3 textures, Panorama stylesheet `@define` edits, PCM16 sound swaps, resource block rebuilding.
  - `Synth.cs`: the 13 synthesized sounds (pure math, no third-party audio).
  - `SelfTest.cs`: builds every generated mod from the real game files and runs the installer against a scratch copy of the game folder. `GameSelfTest.cs` is its first part: game detection on fake Steam trees in a temp folder (needs no real game).
  - `BuildContext.cs`, and the small records `ModDef`, `Option`, `Choice`, `Wanted`, `Installed`, `State`, `PlanStep`.
- `ui/`: `index.html`, `app.css`, `app.js` (plain JS, no build step), embedded into the assembly.
- `tests/`: `ui-test.js` + `run-ui-test.sh`, a click-through of the real window against a scratch game folder. The script then runs `ui-test-firstrun.js` (empty home, drives hidden with `bwrap`: the "Deadlock not found" screen) and `ui-test-autofind.js` (fake Steam folder with `libraryfolders.vdf`, no remembered folder: found on startup).
- `packaging/linux/`: `make-package.sh` builds `OpenLock-linux-x64.tar.gz` (binary, `install.sh`, icon); `install.sh` puts the app in `~/.local/opt/OpenLock` and adds a menu entry (`--uninstall` removes it).
- `tools/preview/`: runs the UI in a normal browser with a fake host (`mock-host.js`, `fixture.json` = the real catalog) and screenshots every state (`shoot.mjs`). `npm install` in `tools/` once.
- `.github/workflows/build.yml`: builds win-x64 and linux-x64 single-file apps on every push and PR; the Linux leg also builds the tar.gz with `make-package.sh` (icon from `assets/icon-256.png`) and test-installs it into a temp home; a `v*` tag publishes a release with `OpenLock.exe` and `OpenLock-linux-x64.tar.gz`.
- `OpenLock-0.1.0.zip`: the original release, kept as reference, not in git. `.design/` is local design scratch, not in git.

## How it works

- **UI bridge.** JS sends `JSON.stringify({id, cmd, ...})` with `window.external.sendMessage`; C# replies `{id, ok, result}` or `{id, ok:false, error}`, and pushes `{event:"progress", text}` while working (`window.external.receiveMessage`). Strings only. Commands: `init`, `status`, `findGame` (search the Steam folders again), `pickGame` (folder picker, then `Game.Resolve`), `plan`, `apply`, `removeAll`, `undo`, `openAddons`, `openUrl` (https only). One change runs at a time.
- **Mod sources.** `generated`: built on Apply from the user's own `game/citadel/pak01_dir.vpk` (hero color, soul orbs, health bars, 6 sound mods), so nothing from Valve ships with the app. `gamebanana`: downloaded from the author's GameBanana page (API v11), cached as `cache/gb_<fileId>.zip`; the zip must hold exactly one `.vpk`.
- **Install slots.** Each mod becomes `pak50_dir.vpk`…`pak99_dir.vpk` in `game/citadel/addons`. Lower numbers win in Deadlock, so other managers' mods keep priority. A slot is never taken if a foreign file sits there.
- **Ownership.** `state.json` stores each written file's SHA-256 and a key `buildId|modId|options`. OpenLock only changes or deletes files whose hash still matches. A build id change marks generated mods "outdated".
- **gameinfo.gi.** Adds `Game citadel/addons` before `Game citadel` (plus `Mod`/`Write` lines if missing), saves `gameinfo.gi.openlock-backup`. Steam resets the file on game updates; the next Apply re-patches.
- **Undo.** Every Apply / Remove all snapshots the current OpenLock files + state into `history/<timestamp>/`; the last 12 are kept.
- **Data dir.** `%LOCALAPPDATA%\OpenLock` on Windows, `~/.local/share/OpenLock` on Linux, or `$OPENLOCK_DATA` if set: `settings.json`, `gamedir.txt`, `state.json`, `history/`, `cache/`, `WebView2/`.
- **Env switches.** `OPENLOCK_DEVTOOLS=1` turns on dev tools and Photino logging. `OPENLOCK_UITEST=<file>` injects that script into the page and lets it close the app with `call('testDone', {failures, log})`; used by the UI test only.

## Build and test

```
dotnet build -c Release
bin/Release/net10.0/OpenLock --selftest [gameDir] [--net]
dotnet publish -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist/linux-x64
tests/run-ui-test.sh <Deadlock folder>
node tools/preview/shoot.mjs --out shots
```

- The self-test reads the real game files and writes only to a temp folder. `--net` also downloads two small GameBanana mods.
- `run-ui-test.sh` builds a scratch game folder (archive symlinks, a copied `gameinfo.gi` with mods off, a foreign `pak50`), clicks through apply / undo / remove all in the real window and checks the foreign mod survives. It needs a display. On a KDE Wayland machine without one in reach, run it inside `dbus-run-session -- kwin_wayland --virtual --no-lockscreen --exit-with-session <script>`.
- `shoot.mjs` scenarios: `fresh`, `installed`, `pending`, `outdated`, `modsoff`, `notfound`, plus `slow`, `fail=1`, `wrongfolder=1` and `autofind=1` URL switches (the last two act on the folder picker and Find Deadlock). Hooks the tests rely on: `#card-<id> [data-role=switch]`, `[data-role=pick-game]`, `#btnApply`, `#btnUndo`, `#btnRemoveAll`, `#btnAddons`, `dialog#review` (`#reviewOk`, `#reviewCancel`), `dialog#confirm` (`#confirmOk`), `#busy`, `#busyText`, `#toast`.
- Never point a test at a real `addons` folder or `gameinfo.gi`. Use the self-test's scratch folder or `run-ui-test.sh`.

## Known gaps

- Nullable warnings come from the decompile (lost `?` annotations); harmless, clean up when touching a file.
- Hardcoded game paths in `Mods.cs` (sound file names, `unit_status_v2.vcss_c`, orb materials) break when Valve renames them; the self-test catches that.
- Neither build is code-signed. Linux needs WebKitGTK 4.1 installed (see README); without it `Startup` shows the install commands. On Windows, Photino's native code tries to download the WebView2 runtime itself when it is missing; `Startup` covers the case where that fails. Not tested on real Windows or a real Steam Deck.
