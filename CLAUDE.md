# OpenLock

Free, open-source mod picker for Deadlock, for Windows and Linux. Users switch mods on, pick colors and sounds, press Apply; OpenLock builds or downloads each mod and drops it into the game's `addons` folder. "Remove all" and "Undo last change" put things back.

The engine was recovered from the 0.1.0 release binary (MIT, see `LICENSE`) by decompiling it with ILSpy and tidying the output; a rebuild of that code decompiled back to the same logic. Since then the WinForms/WebView2 window was replaced with Photino so it runs on Linux too, and the UI was redesigned. Keep the MIT notice.

## Layout

- `OpenLock.csproj`: .NET 10, `net10.0`, Photino.NET for the window, ValveResourceFormat (VRF) + ValvePak 7 + ValveKeyValue for game files, TinyBCSharp for BC texture blocks. A publish drops native `.pdb` files (libSkiaSharp.pdb alone is 89 MB).
- `src/`
  - `Program.cs`: entry point. `--selftest [gameDir] [--net]` runs the self-test in the console instead of opening the window. A failure to open the window goes to `Startup.Failed`. Dev flags: `--dump-fixture <file>` writes the real catalog and sound list (for `tools/preview/fixture.json`); `--export-previews <dir> [gameDir]` exports Abrams, Haze and Forge plus `heroes.json` into `<dir>/previews/` (for `tools/preview`).
  - `Startup.cs`: what the player sees when the window can't open (WebKitGTK, libnotify or WebView2 missing): a plain message on the console, in a message box (Windows) or zenity/kdialog (Linux), and in `error.log` in the data dir.
  - `AppWindow.cs`: the Photino window. Serves `ui/` from embedded resources at `app://localhost/` (on Windows `http://localhost/`, because WebView2 stays blank for a page with a custom scheme) and answers the UI's messages. `Serve` also maps `previews/...` to files in the cache dir (see Previews). Writes the embedded icon to the data dir for the window icon. WebView2 on Windows, WebKitGTK 4.1 on Linux.
  - `Game.cs`: finds Deadlock and patches `gameinfo.gi`. `Find()` searches Steam roots (Windows: HKCU/HKLM registry, Program Files, fixed drives; Linux: `~/.local/share/Steam`, `$XDG_DATA_HOME/Steam`, `~/.steam/*`, Flatpak, Snap, `~/Games`, and every mounted disk from `/proc/self/mounts`, which covers Steam Deck SD cards), each root's libraries from `libraryfolders.vdf`, and the install folder named in `appmanifest_1422450.acf`. `Resolve(picked)` turns any folder in or just above Deadlock (game, citadel, addons, common, steamapps, a library, a Steam folder) into the Deadlock folder; `NotDeadlock` is the message when it isn't one. Also reads the build id.
  - `Installer.cs`: plan / apply / remove all / undo. State, history and cache live in the data dir.
  - `Updater.cs`: OpenLock updating itself (see below); `UpdaterSelfTest.cs` tests it against a pretend release.
  - `Mods.cs`: the mod catalog (13 mods) and how each one is built.
  - `Formats.cs`: Source 2 file surgery: solid-color BC7/BC3 textures, Panorama stylesheet `@define` edits, PCM16 sound swaps, material parameter edits (`SetMaterialParams`), resource block rebuilding.
  - `Recolor.cs`: the detail-keeping hero texture recolor (see below).
  - `Previews.cs`: hero list and glTF export for the 3D preview (see below).
  - `Synth.cs`: the 13 synthesized sounds (pure math, no third-party audio).
  - `SelfTest.cs`: builds every generated mod from the real game files and runs the installer against a scratch copy of the game folder. `GameSelfTest.cs` is its first part: game detection on fake Steam trees in a temp folder (needs no real game).
  - `BuildContext.cs`, and the small records `ModDef`, `Option`, `Choice`, `Wanted`, `Installed`, `State`, `PlanStep`.
- `ui/`: `index.html`, `app.css`, `app.js` (plain JS, no build step), `preview3d.js`, `vendor/three.js`. All embedded into the assembly.
  - Themes: every color in `app.css` is a variable. The dark set appears twice, under `:root[data-theme="dark"]` and inside `@media (prefers-color-scheme: dark)` (no `light-dark()`, for older WebKitGTK); keep the two blocks identical. Dark is the default (`data-theme="dark"` on `<html>`). The top-bar button cycles Dark / Light / System and stores the choice in `localStorage` (`openlock.theme`); a small script in `index.html` applies it before the CSS loads, so there is no flash. System means no `data-theme`, so the media query decides.
  - `vendor/three.js` is three.js r187 plus GLTFLoader and SkeletonUtils, bundled by `tools/build-three.mjs` with esbuild into one classic script, global `OL3D`. Rebuild with `cd tools && npm install && node build-three.mjs`; don't edit it by hand.
- `assets/`: app icon files (`icon.svg`, `icon.ico`, PNGs 16 to 512); `icon.ico` is the exe icon, `icon-256.png` the window and Linux menu icon. `docs/`: `logo.svg`, `logo-dark.svg`, `social-preview.png`. The social preview is uploaded by hand in the GitHub repo settings; changing the file here doesn't update it.
- `tests/`: `ui-test.js` + `run-ui-test.sh`, a click-through of the real window against a scratch game folder. The script then runs `ui-test-firstrun.js` (empty home, drives hidden with `bwrap`: the "Deadlock not found" screen) and `ui-test-autofind.js` (fake Steam folder with `libraryfolders.vdf`, no remembered folder: found on startup).
- `packaging/linux/`: `make-package.sh` builds `OpenLock-linux-x64.tar.gz` (binary, `install.sh`, icon); `install.sh` puts the app in `~/.local/opt/OpenLock` and adds a menu entry (`--uninstall` removes it).
- `tools/preview/`: runs the UI in a normal browser with a fake host (`mock-host.js`, `fixture.json` = the real catalog) and screenshots every state (`shoot.mjs`). `npm install` in `tools/` once. `serve.mjs` serves `/previews/...` and `/__preview/models.json` from `tools/preview/cache/` (gitignored, made by `--export-previews`); `mock-host.js` answers `heroes` and `heroModel` from it. Without that cache the hero card shows a "couldn't load" note instead of a model.
- `.github/workflows/build.yml`: builds win-x64 and linux-x64 single-file apps on every push and PR; the Linux leg also builds the tar.gz with `make-package.sh` (icon from `assets/icon-256.png`) and test-installs it into a temp home; a `v*` tag publishes a release with `OpenLock.exe` and `OpenLock-linux-x64.tar.gz`.
- `OpenLock-0.1.0.zip`: the original release, kept as reference, not in git. `.design/` is local design scratch, not in git.

## How it works

- **UI bridge.** JS sends `JSON.stringify({id, cmd, ...})` with `window.external.sendMessage`; C# replies `{id, ok, result}` or `{id, ok:false, error}`, and pushes `{event:"progress", text}` while working (`window.external.receiveMessage`). Strings only. Commands: `init`, `status`, `findGame` (search the Steam folders again), `pickGame` (folder picker, then `Game.Resolve`), `plan`, `apply`, `removeAll`, `undo`, `openAddons`, `heroes`, `heroModel`, `checkUpdate`, `installUpdate`, `openUrl` (https only). One change runs at a time.
- **Mod sources.** `generated`: built on Apply from the user's own `game/citadel/pak01_dir.vpk` (hero color, soul orbs, health bars, 6 sound mods), so nothing from Valve ships with the app. `gamebanana`: downloaded from the author's GameBanana page (API v11), cached as `cache/gb_<fileId>.zip`; the zip must hold exactly one `.vpk`.
- **Install slots.** Each mod becomes `pak50_dir.vpk`…`pak99_dir.vpk` in `game/citadel/addons`. Lower numbers win in Deadlock, so other managers' mods keep priority. A slot is never taken if a foreign file sits there.
- **Ownership.** `state.json` stores each written file's SHA-256 and a key `buildId|modId[.recipe]|options` (`Installer.KeyStart` + options). OpenLock only changes or deletes files whose hash still matches. A new build id marks generated mods "outdated", and so does a new `Mods.Recipe(id)`: raise that number whenever a mod's output changes for the same options, or people who update OpenLock keep the old file.
- **gameinfo.gi.** Adds `Game citadel/addons` before `Game citadel` (plus `Mod`/`Write` lines if missing), saves `gameinfo.gi.openlock-backup`. Steam resets the file on game updates; the next Apply re-patches.
- **state.json.** Written through a temp file; the copy before each save stays as `state.json.prev`. If it doesn't parse, `Load` keeps it as `state.json.bad`, carries on from `.prev` (or from nothing), rewrites a good `state.json` and puts a message in `status.notice` (the page toasts it at startup). Ownership is by file hash, so a lost or stale state only makes OpenLock leave more files alone (they count as other mods).
- **Undo.** Every Apply / Remove all snapshots the current OpenLock files + state into `history/<timestamp>/`; the last 12 are kept.
- **Data dir.** `%LOCALAPPDATA%\OpenLock` on Windows, `~/.local/share/OpenLock` on Linux, or `$OPENLOCK_DATA` if set: `settings.json`, `gamedir.txt`, `state.json`, `history/`, `cache/` (mod downloads and `cache/previews/`), `WebView2/`.
- **Env switches.** `OPENLOCK_UPDATE_FEED=<url>` makes the updater read a pretend release (tests only). `OPENLOCK_DEVTOOLS=1` turns on dev tools and Photino logging. `OPENLOCK_UITEST=<file>` injects that script into the page and lets it close the app with `call('testDone', {failures, log})`; used by the UI test only.

### Updating itself (`Updater.cs`)

- After start the page calls `checkUpdate`: `releases/latest` of the repo on GitHub, compared with `Program.Version` (from the tag). A newer one is downloaded to `<data dir>/update/` and must match the SHA-256 `digest` GitHub lists for the file. Only links under this repo's `releases/download/` are accepted. No answer from GitHub stays silent; 404 means nothing is released yet.
- The program file is never replaced while it runs (.NET still reads code from it). `installUpdate` unpacks the download and closes the window, `HandOver` starts the new version from the data folder with `--finish-update <program> <pid>`, and that one waits for the old one to exit, copies itself next to the program, renames it over it and starts it with `--updated`. If that fails the old version is still whole; it starts again and shows `update-failed.txt` once.
- `Ready: false` means the player gets a link instead: the folder isn't writable, the checksum is missing or wrong, or the release has no file for this system. A build from source (no single file) never checks.
- The release files must keep their names (`OpenLock.exe`, `OpenLock-linux-x64.tar.gz` with `OpenLock-linux-x64/OpenLock` in it), or older versions can't update.
- **A `v*` tag reaches every player by itself.** Only tag what has been tried in the game.
- `#updateBand` shows the restart question, or else the mods that need a rebuild (state `outdated`).

### Hero color mod (`hero_color`)

- Options: `color`, `look` (`detail` default | `flat`), `glow` (`off` | `soft` | `strong`; default soft).
- Targets come from `Mods.HeroColorTargets`, which returns `HeroTargets(Textures, Materials, Masks, Surfaces, WhiteMask)`: every `g_tColor` texture of a `models/heroes*` material, minus textures any see-through material (hair, glass) also uses; the materials that use the kept textures; and those materials' own glow masks and normal/roughness textures, minus any that a material we don't recolor also uses. The preview's tinted-material list uses the same function, so the card and the mod agree.
- `flat`: every target texture becomes one solid BC7 color. `detail`: each texture goes through `Recolor.Texture`; any it returns null for (or that the game doesn't ship) get the solid texture. Detail reads the pak under a lock and recolors in parallel (`Parallel.For`); pak reads happen inside the lock, so keep them there. The detail build is big (about 250 MB; the self-test prints the real size).
- Every target material also gets neutral color settings (`g_vAlbedoContrastSaturationBrightness1` and `g_vColorTint1` = 1,1,1,0), because many heroes darken or shift their texture there, and an evenly matte surface: `Recolor.Matte` sets the blue channel (roughness) of the normal/roughness texture to `MatteLevel` (240) and leaves red/green (surface direction) alone. Some prints exist only as shiny patches in that channel (Calico's trousers). It returns null when under 1% of the pixels are shinier than 225. The material system has no roughness parameter, so the texture itself has to be rewritten.
- `glow`: `GlowScale` 0 / 0.4 (soft) / 0.85 (strong). Above 0, every targeted material gets `F_SELF_ILLUM=1`, `g_flSelfIllumScale1=<scale>`, `g_flSelfIllumAlbedoFactor1=1`, `g_vSelfIllumTint1=(1,1,1,0)`, `g_vSelfIllumFresnelMaskTint1=(1,1,1,0)` through `Formats.SetMaterialParams`, and each material's own glow mask file is replaced with the game's all-white default mask. Without that only the parts the game lights up itself would glow (1% of Calico, nothing on Abrams' head). The page has its own copy of the numbers (`GLOW` in `ui/app.js`); keep both in step.
- `Recolor.cs`: decodes the first stored size at or under 512 px straight from the file's BC7 blocks with TinyBCSharp. Do not switch this to VRF's `GenerateBitmap`: decoding through VRF in-process was followed by native heap crashes in the later glTF export (2 of 6 runs, 0 of 6 without it). Each pixel becomes the chosen color at its brightness: `Floor` (0.5) for the darkest, the full color at the 95th-percentile brightness (`BrightScale`). Smaller sizes are halved from the recolored image, then everything is encoded as BC7 mode 6 (even alpha) or mode 5; surface blocks also try mode 5 with red in the separate channel and keep whichever decodes closer. The VTEX header is patched (reflectivity, width, height, mip count) and the BC3 fallback image in the header is recolored too. It returns null (solid color instead) for non-BC7, compressed or unexpected layouts, textures under 8 px, and textures with no stored size at or under 512 px.
- `Recolor.Floor` must match `FLOOR` in `ui/preview3d.js`, `Recolor.MatteLevel` its roughness, and the brightness formula there must mirror `Recolor.Shade`/`BrightScale`, or the preview stops matching the mod.

### Sounds

- Each sound option has a second option `<key>Volume` (`quiet` | `normal` | `loud`), scaled by `Synth.Level` (0.25 / 0.5 / 1.0). Wall jump defaults to loud because the game plays it quietly. The page has its own copy (`LEVELS` in `ui/app.js`); keep both in step. The page gets the full-scale WAVs and applies level times the preview slider, which never affects the mod.

### 3D preview (`Previews.cs`, `ui/preview3d.js`)

- Hero list: `scripts/heroes.vdata_c` from the pak (skips disabled, in-development, `gen_man` stand-in models and heroes whose model file is missing), English names from `game/citadel/resource/localization/citadel_gc_hero_names/citadel_gc_hero_names_english.txt`. If that file is missing the name falls back to the internal one (`hero_forge` becomes "Forge"). Cached in memory per game folder + build id.
- Export: `GltfModelExporter` from VRF with our own `IFileLoader` (`PakLoader`), because VRF's `GameFileLoader` doesn't build against ValvePak 7. It tries idle clips in order (`out_of_combat_stand_idle`, `hideout_stand_idle`, `weapon_stand_idle`, `primary_stand_idle`) and falls back to the bind pose (`Animated=false`). The collision mesh is deleted; textures are shrunk to 512 px. Only the meshes in the model's default mesh groups are exported (`DefaultMeshes`): 23 of 42 heroes carry parts the game normally hides (Calico's shadow form, Viscous' ball, spare faces).
- `HeroModel.Tint` maps each tinted material name to its brightness scale (0 = solid color), from `Recolor.BrightScaleOf`.
- Cache: `<data dir>/cache/previews/<buildId>/<hero>/` with `model.glb`, PNGs and `meta.json`. Folders of other build ids are deleted on export; a hero is re-exported when `meta.json` is unreadable, has no `Tint`, was made with another `ExportFormat` (raise it when the export changes), or its `model.glb` is gone. `meta.json` is written last, through a temp file. Deleting old build folders is best-effort (a locked file is skipped).
- `Gate` (a semaphore) makes `Heroes` and `ExportHero` run one at a time: the exporter must not run twice at once, and two requests for one hero must not race on its folder.
- `ServedFile` maps `previews/...` to a file under the previews root and returns null for anything that escapes it (the self-test checks this).
- `preview3d.js` (global `Preview3D`): the hero card shows the real model twice, default and recolored. The recolor is a shader patch (`onBeforeCompile`) that mirrors `Recolor.cs`; glow is emissive from the tinted color; `look: flat` turns the detail off. The soul orb card draws spheres in the game's own default colors (ally `#2DEC9F`, enemy `#FF8433`). Without WebGL the cards keep a plain well and say so. The hero picker is filled by the `heroes` command and remembers the choice in `localStorage` key `openlock.previewHero` (default Abrams, `hero_atlas`).

## Build and test

```
dotnet build -c Release
bin/Release/net10.0/OpenLock --selftest [gameDir] [--net]
dotnet publish -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist/linux-x64
tests/run-ui-test.sh <Deadlock folder> [OpenLock.dll] [main|firstrun|autofind]
tests/update-test.py <published single-file OpenLock>
node tools/preview/shoot.mjs --out shots
bin/Release/net10.0/OpenLock --export-previews tools/preview/cache [gameDir]
cd tools && node build-three.mjs
```

- The self-test reads the real game files and writes only to a temp folder. `--net` also downloads two small GameBanana mods. Sections: block helpers, `gameinfo.gi`, every generated mod (including hero glow, which reads the materials back, and the detailed recolor, which decodes the output with TinyBCSharp and checks hue, brightness spread, alpha, the smallest size and the fallback image, and the matte surfaces), sound levels, preview files (hero list, Abrams export, idle pose, tint list, hidden parts, re-export, path escape), game detection on fake folder trees (`GameSelfTest.cs`), then the installer flow.
- `run-ui-test.sh` builds a scratch game folder (archive symlinks, a symlink to `game/citadel/resource` for the hero names, a copied `gameinfo.gi` with mods off, a foreign `pak50`), waits for the hero preview and checks the picker lists 20+ heroes, then clicks through apply / undo / remove all and checks the foreign mod survives. It needs a display. The last argument runs one of the three tests, so they can run side by side with the self-test. On a KDE Wayland machine without one in reach, run it inside `dbus-run-session -- kwin_wayland --virtual --no-lockscreen --exit-with-session <script>`.
- `update-test.py` lets a real single-file build update itself from a server on this computer, through the window, and checks the file, the restart and the cleanup. GitHub runs it on Windows and Linux for every push; it needs no game.
- `shoot.mjs` scenarios: `fresh`, `installed`, `pending`, `outdated`, `modsoff`, `notfound`, plus `slow`, `fail=1`, `wrongfolder=1` and `autofind=1` URL switches (the last two act on the folder picker and Find Deadlock), and `update=1` or `2` for the update bar. Hooks the tests rely on: `#card-<id> [data-role=switch]`, `[data-role=pick-game]`, `#btnApply`, `#btnUndo`, `#btnRemoveAll`, `#btnAddons`, `dialog#review` (`#reviewOk`, `#reviewCancel`), `dialog#confirm` (`#confirmOk`), `#busy`, `#busyText`, `#toast`, `#hero-preview` (the picker), `[data-preview=hero_color]` (the 3D well, gets class `loading`).
- Never point a test at a real `addons` folder or `gameinfo.gi`. Use the self-test's scratch folder or `run-ui-test.sh`.

## Known gaps

- The detailed recolor and glow were seen working in the real game on 2026-12-21, in the version before the whole-body glow, neutral color settings and matte surfaces. Those three and the sound levels are only checked at file level so far.
- Not yet verified: the 3D hero preview on Windows. GitHub's build opens the window there, but has no Deadlock.
- Nullable warnings come from the decompile (lost `?` annotations); harmless, clean up when touching a file.
- Hardcoded game paths in `Mods.cs` and `Previews.cs` (sound file names, `unit_status_v2.vcss_c`, orb materials, `scripts/heroes.vdata_c`, the hero names file, idle clip names, `models/heroes` material paths) break when Valve renames them; the self-test catches that.
- Neither build is code-signed. Linux needs WebKitGTK 4.1 and libnotify installed (Photino links to both; see README); without it `Startup` shows the install commands. On Windows, Photino's native code tries to download the WebView2 runtime itself when it is missing; `Startup` covers the case where that fails. Not tested on real Windows or a real Steam Deck.
