# OpenLock

A free, open-source mod picker for [Deadlock](https://store.steampowered.com/app/1422450/Deadlock/). Switch mods on, pick colors and sounds, press **Apply**. Remove everything again with one click.

![OpenLock](docs/screenshot.png)

## What it can do

| Mod | What it does | Where it comes from |
|---|---|---|
| Hero color | One solid color of your choice on every hero model | Built from your game files |
| Soul orbs | Orbs in one color, or a separate color for enemy orbs | Built from your game files |
| Health bars | Your colors for ally and enemy health bars | Built from your game files |
| Hit sounds | 13 sounds for body shots and headshots, any pair (169 combos) | OpenLock's own synthesized sounds |
| Level up, wall jump, wooden crates, heavy crates, golden statues | Pick one of the 13 sounds for each | OpenLock's own synthesized sounds |
| Map textures | Flat, low-noise surfaces | [Potato Lock](https://gamebanana.com/mods/692484) by abuzitin2000 |
| Night sky | Starry aurora sky | [Aurora Night Sky](https://gamebanana.com/mods/708938) by credible0844 |
| Vindicta scope | Clean scope without the black border | [Cleaner Vindicta Scope](https://gamebanana.com/mods/672151) by NickyNoo |
| No screen shake | No camera shake from abilities and boss deaths | [NoCameraShake](https://gamebanana.com/mods/735742) by Null . |

You can play any sound in the app before you apply it.

## Install

### Windows

1. Download `OpenLock.exe` from the [releases page](../../releases).
2. Run it. The exe isn't code-signed, so Windows may show "Windows protected your PC": click **More info**, then **Run anyway**. It finds Deadlock in your Steam libraries by itself (or press **Find Deadlock** or **Change** to pick the folder).
3. Switch mods on, press **Apply**, check the list, press **Apply** again.
4. Start Deadlock (restart it if it was running).

Needs Windows 10 or 11 (64-bit). The window uses Microsoft Edge WebView2, which Windows 11 includes and Windows 10 gets with Edge.

### Linux

1. Download `OpenLock-linux-x64.tar.gz` from the [releases page](../../releases) and unpack it: `tar xzf OpenLock-linux-x64.tar.gz`.
2. Install WebKitGTK 4.1 if you don't have it (most desktops do): `webkit2gtk-4.1` on Arch, `libwebkit2gtk-4.1-0` on Debian and Ubuntu, `webkit2gtk4.1` on Fedora.
3. Run `./OpenLock`. It finds Deadlock in the usual Steam folders (`~/.local/share/Steam`, `~/.steam`, Flatpak and Snap Steam) and every Steam library listed there.
4. Switch mods on, press **Apply**, then start Deadlock through Steam as usual. Proton reads the mods from the same `addons` folder.

## How it works

- Mods go into `Deadlock/game/citadel/addons` as `pak50_dir.vpk` to `pak99_dir.vpk`. Lower numbers win in Deadlock, so mods from other managers keep priority.
- OpenLock adds the `Game citadel/addons` line to `gameinfo.gi` (other mod managers add the same line) and keeps a copy as `gameinfo.gi.openlock-backup`. Steam resets this file on every game update. OpenLock notices and switches it back on at the next Apply.
- It remembers a SHA-256 hash of every file it wrote and only ever changes or deletes those files. Your other mods stay as they are.
- **Undo last change** puts back what was installed before the last Apply or Remove all. The last 12 changes are kept.
- Generated mods are rebuilt from your own game files on Apply, so OpenLock ships nothing from Valve. After a game update their cards say "Game updated: Apply to rebuild".
- GameBanana mods are downloaded straight from their authors' GameBanana pages when you apply them. OpenLock never re-hosts other people's work. Please like their mods there.

Settings, download cache and undo history live in `%LOCALAPPDATA%\OpenLock` on Windows and `~/.local/share/OpenLock` on Linux.

If anything goes wrong, **Remove all** takes every OpenLock file out. Steam's *Verify integrity of game files* also restores `gameinfo.gi`.

### How the generated mods are made

- **Hero color:** every hero material's color texture (`g_tColor`) is replaced with a 4x4 solid-color texture, cloned from one of the game's own default textures. Materials that are see-through (hair cards, glass, feathers) are skipped, because a solid texture would turn them into rectangles.
- **Soul orbs:** the same trick on the orb materials' color textures.
- **Health bars:** the `TeamFriendColor` and `TeamEnemyColor` definitions in `panorama/styles/unit_status_v2.vcss_c`.
- **Sounds:** the game's sound files for that event are swapped for 16-bit PCM audio that OpenLock synthesizes from math (`src/Synth.cs`), so there is no third-party audio to license.

Source 2 files are read and written with [ValveResourceFormat](https://github.com/ValveResourceFormat/ValveResourceFormat) and [ValvePak](https://github.com/ValveResourceFormat/ValvePak).

## Known limits

- Hero color leaves see-through parts (some hair, glass) in their normal colors.
- Soul orbs: the orb changes color, its glow trail keeps the game's colors.
- Hit sounds change the sound of *your* hits only, not of getting hit.
- Valve allows asset mods today. Color and visibility mods could be treated differently in the future. Use them at your own risk.

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and, on Linux, WebKitGTK 4.1. Both platforms build from the same code.

```
dotnet build -c Release
dotnet bin/Release/net10.0/OpenLock.dll                       # start the app
dotnet bin/Release/net10.0/OpenLock.dll --selftest [Deadlock folder] [--net]
tests/run-ui-test.sh <Deadlock folder>                        # Linux: clicks through the real window
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist/win-x64
dotnet publish -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist/linux-x64
```

- The self-test builds every generated mod from your game files and checks them, then runs the installer against a scratch copy of the game folder. `--net` also downloads the two small GameBanana mods.
- The UI test opens the real window against a scratch copy of the game folder and presses Apply, Undo and Remove all.
- Neither test touches your real `addons` folder or `gameinfo.gi`.

Working on the UI: `node tools/preview/serve.mjs` runs it in your browser with a fake game behind it, and `node tools/preview/shoot.mjs --out shots` screenshots every state (run `npm install` in `tools/` once).

## License

MIT. See [LICENSE](LICENSE). Mods downloaded from GameBanana keep their authors' terms.

OpenLock is a fan project and is not affiliated with Valve.
