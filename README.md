<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/logo-dark.svg">
    <img src="docs/logo.svg" alt="OpenLock" width="320">
  </picture>
</p>

**OpenLock is a free mod picker for [Deadlock](https://store.steampowered.com/app/1422450/Deadlock/). Switch mods on, pick colors and sounds, press Apply.** It works on Windows and Linux (including the Steam Deck in desktop mode).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshot-dark.png">
    <img src="docs/screenshot.png" alt="The OpenLock window with the hero, soul orb and health bar color pickers" width="900">
  </picture>
</p>

## Download and run

Get the latest version from the [Releases page](https://github.com/eirik200/openlock/releases/latest).

### Windows

1. Download `OpenLock.exe`.
2. Double-click it. Windows may say "Windows protected your PC" because the file isn't signed. Click **More info**, then **Run anyway**.
3. OpenLock finds Deadlock by itself. Switch mods on, press **Apply**, check the list, press **Apply** again. Then start Deadlock (restart it if it was running).

Needs Windows 10 or 11, 64-bit.

### Linux and Steam Deck

1. Download `OpenLock-linux-x64.tar.gz` and unpack it (right-click, **Extract here**, or `tar xzf OpenLock-linux-x64.tar.gz`).
2. Open the new `OpenLock-linux-x64` folder and run `./install.sh`. This adds OpenLock to your app menu. You can also skip it and just run `./OpenLock`.
3. Start **OpenLock** from the menu. It finds Deadlock by itself. Switch mods on, press **Apply**, check the list, press **Apply** again. Then start Deadlock through Steam as usual.

On the Steam Deck, do this in desktop mode (press the **Steam** button, choose **Power**, then **Switch to Desktop**) and use Konsole for step 2. Deadlock runs through Proton there, and Proton reads the mods from the same `addons` folder. I haven't tested OpenLock on a Steam Deck yet.

Needs WebKitGTK 4.1 and libnotify to draw its window. Most desktops have both. If OpenLock tells you one is missing, see [Troubleshooting](#troubleshooting).

## What the mods do

| Mod | What it does | Where it comes from |
|---|---|---|
| Hero color | Recolors every hero. Keep each model's shape and folds (the default, about 250 MB on disk) or use one flat color. Glow can be none, soft or strong, and covers the whole hero. | Built from your game files |
| Soul orbs | Orbs in one color, or a separate color for enemy orbs | Built from your game files |
| Health bars | Your colors for ally and enemy health bars | Built from your game files |
| Hit sounds | 13 sounds for body shots and headshots, any pair (169 combos) | OpenLock's own synthesized sounds |
| Level up, wall jump, wooden crates, heavy crates, golden statues | Pick one of the 13 sounds for each | OpenLock's own synthesized sounds |
| Map textures | Flat, low-noise surfaces | [Potato Lock](https://gamebanana.com/mods/692484) by abuzitin2000 |
| Night sky | Starry aurora sky | [Aurora Night Sky](https://gamebanana.com/mods/708938) by credible0844 |
| Vindicta scope | A plain thin cross in the scope; can also move the charge circle to the bottom left | [Cleaner Vindicta Scope](https://gamebanana.com/mods/672151) by NickyNoo |
| No screen shake | No camera shake from abilities and boss deaths | [NoCameraShake](https://gamebanana.com/mods/735742) by Null . |

Every sound has its own in-game volume: quiet, normal or loud. You can play any sound in the app before you apply it. The **Preview volume** slider only changes how loud OpenLock plays them, not the game.

## Updates

OpenLock looks for a new version when it starts and downloads it in the background. When it is ready, a bar at the top asks you to restart. Press **Restart OpenLock** and it comes back as the new version, with your mods and settings as they were. If a mod should be made again, because Deadlock changed or the new OpenLock makes it better, the bar offers **Rebuild**.

Every download is checked against the checksum GitHub lists for it before it is used. If OpenLock sits in a folder it can't write to, it shows you the download page instead.

## Is this safe? Will I get banned?

What OpenLock does:

- It only adds files to `Deadlock/game/citadel/addons` and one line to `gameinfo.gi` that tells the game to read that folder. Other mod managers do the same.
- It changes the look and sound on **your** PC only. Nobody else sees your colors. It doesn't touch the game's program files or its network traffic.
- It only goes online for three things: to look for a new OpenLock on GitHub when it starts, to download the GameBanana mods you pick, and to open a link you click.
- It never touches other mods. It keeps a SHA-256 hash of every file it wrote and only changes or deletes those. Your other mods stay as they are.
- It saves a copy of `gameinfo.gi` as `gameinfo.gi.openlock-backup` before changing it.
- **Remove all** and **Undo last change** put things back. If something still looks wrong, Steam's *Verify integrity of game files* restores `gameinfo.gi`.

What I can't promise: whether Valve will ever punish mods. I couldn't find a rule from Valve about Deadlock mods, so I won't tell you they are allowed or safe. Color and visibility mods could be treated differently in the future. Use them at your own risk. Valve describes how its anti-cheat works in the [VAC FAQ](https://help.steampowered.com/en/faqs/view/571A-97DA-70E9-FF74). Mods that change gameplay are a different matter from cosmetic ones, and OpenLock only has cosmetic ones.

## Troubleshooting

**"Deadlock not found."** OpenLock looks in all your Steam libraries on every drive (including Flatpak and Snap Steam on Linux). If it still can't find the game, press **Find Deadlock** and pick the folder. Not sure which? In Steam, right-click Deadlock, choose **Manage**, then **Browse local files**. Any folder inside or just above the Deadlock folder works: OpenLock works out the right one. Deadlock is usually in:

- Windows: `C:\Program Files (x86)\Steam\steamapps\common\Deadlock`
- Linux and Steam Deck: `~/.local/share/Steam/steamapps/common/Deadlock`. The Flatpak version of Steam keeps it under `~/.var/app/com.valvesoftware.Steam/.local/share/Steam`. A Steam library on an SD card or another drive has its own `steamapps/common/Deadlock`.

**My mods disappeared after a game update.** Steam resets `gameinfo.gi` on every update. Open OpenLock and press **Apply** again (the button may say **Fix & Apply**). Mods built from your game files say "Needs rebuild" and are rebuilt then.

**OpenLock says WebKitGTK or libnotify is missing (Linux).** Install them, then start OpenLock again:

- Arch, Manjaro: `sudo pacman -S webkit2gtk-4.1 libnotify`
- Debian, Ubuntu: `sudo apt install libwebkit2gtk-4.1-0 libnotify4`
- Fedora: `sudo dnf install webkit2gtk4.1 libnotify`
- openSUSE: `sudo zypper install libwebkit2gtk-4_1-0 libnotify4`

The Steam Deck's system partition is read-only, so installing packages there is awkward. If you need to, ask on the [issues page](https://github.com/eirik200/openlock/issues) and say which SteamOS version you have.

**The window doesn't open on Windows.** OpenLock needs the Microsoft Edge WebView2 runtime. Windows 11 has it, and so does Windows 10 with a recent Edge. If it is missing, OpenLock shows a message with the download page: [WebView2 Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/).

**Any other startup problem.** OpenLock writes what went wrong to `error.log` in its data folder (see below), next to the message you see.

**Windows says "Windows protected your PC".** That is SmartScreen. It shows for any program that isn't code-signed. Click **More info**, then **Run anyway**. The code is all in this repository if you want to check it or build it yourself.

**An error while applying, like "Can't write pak51_dir.vpk".** Close Deadlock and press Apply again.

## Uninstall

1. Open OpenLock and press **Remove all**. This deletes every file OpenLock installed. Your other mods stay.
2. Remove the program:
   - Windows: delete `OpenLock.exe`.
   - Linux: run `./install.sh --uninstall` from the unpacked folder, or delete the folder if you never ran `install.sh`.
3. Optional: delete the data folder (settings, downloads, undo history): `%LOCALAPPDATA%\OpenLock` on Windows, `~/.local/share/OpenLock` on Linux.

Remove all leaves the one `Game citadel/addons` line in `gameinfo.gi`. It is harmless with an empty addons folder. To put the file back exactly as the game ships it, use Steam's *Verify integrity of game files*.

## How it works

- Mods go into `Deadlock/game/citadel/addons` as `pak50_dir.vpk` to `pak99_dir.vpk`. Lower numbers win in Deadlock, so mods from other managers keep priority.
- OpenLock adds the `Game citadel/addons` line to `gameinfo.gi` and keeps the backup mentioned above. Steam resets this file on every game update. OpenLock notices and switches it back on at the next Apply.
- **Undo last change** puts back what was installed before the last Apply or Remove all. The last 12 changes are kept.
- Generated mods are rebuilt from your own game files on Apply, so OpenLock ships nothing from Valve. After a game update, or when a new OpenLock builds a mod better, their cards say "Needs rebuild" and OpenLock offers to do it.
- GameBanana mods are downloaded straight from their authors' GameBanana pages when you apply them. OpenLock never re-hosts other people's work. Please like their mods there.
- The 3D hero previews are made on your own PC from your own game files, the first time you look at a hero. Nothing from the game is included in OpenLock or sent anywhere.

Settings, download cache and undo history live in `%LOCALAPPDATA%\OpenLock` on Windows and `~/.local/share/OpenLock` on Linux.

### How the generated mods are made

- **Hero color:** every hero material's color texture (`g_tColor`) is recolored. The default keeps each texture's own detail and only changes its color. The flat option replaces it with a 4x4 solid-color texture cloned from one of the game's own default textures. Shininess is evened out, so prints that only show as shiny patches (like the one on Calico's trousers) disappear while the folds stay. The game's own color corrections on those materials are reset, so the color you pick is the color you get. Glow turns on self-illumination on the hero materials. Materials that are see-through (hair cards, glass, feathers) are skipped, because a solid texture would turn them into rectangles.
- **Soul orbs:** the same trick on the orb materials' color textures.
- **Health bars:** the `TeamFriendColor` and `TeamEnemyColor` definitions in `panorama/styles/unit_status_v2.vcss_c`.
- **Sounds:** the game's sound files for that event are swapped for 16-bit PCM audio that OpenLock synthesizes from math (`src/Synth.cs`), so there is no third-party audio to license.

### Known limits

- Hero color leaves see-through parts (some hair, glass) in their normal colors.
- Soul orbs: the orb changes color, its glow trail keeps the game's colors.
- Hit sounds change the sound of *your* hits only, not of getting hit.

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and, on Linux, WebKitGTK 4.1 and libnotify. Both platforms build from the same code.

```
dotnet build -c Release
dotnet bin/Release/net10.0/OpenLock.dll                       # start the app
dotnet bin/Release/net10.0/OpenLock.dll --selftest [Deadlock folder] [--net]
tests/run-ui-test.sh <Deadlock folder>                        # Linux: clicks through the real window
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist/win-x64
dotnet publish -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist/linux-x64
packaging/linux/make-package.sh dist/linux-x64/OpenLock assets/icon-256.png dist   # the Linux tar.gz
```

- The self-test finds the game in fake Steam folders (Windows paths, Flatpak, Snap, SD card and so on), builds every generated mod from your game files and checks them, then runs the installer against a scratch copy of the game folder. `--net` also downloads the two small GameBanana mods.
- The UI test opens the real window against a scratch copy of the game folder and presses Apply, Undo and Remove all. It also checks the first-run screen and finding the game on startup.
- Neither test touches your real `addons` folder or `gameinfo.gi`.

Working on the UI: `node tools/preview/serve.mjs` runs it in your browser with a fake game behind it, and `node tools/preview/shoot.mjs --out shots` screenshots every state (run `npm install` in `tools/` once).

## Contributing

Bug reports and pull requests are welcome on the [issues page](https://github.com/eirik200/openlock/issues). Keep changes small, run the self-test, and say which system you tested on. `CLAUDE.md` describes the code layout.

## Credits and licenses

OpenLock is MIT licensed. See [LICENSE](LICENSE). Mods downloaded from GameBanana keep their authors' terms.

OpenLock uses these libraries:

| Library | What for | License |
|---|---|---|
| [Photino.NET](https://github.com/tryphotino/photino.NET) | The window (WebView2 on Windows, WebKitGTK on Linux) | Apache-2.0 |
| [ValveResourceFormat](https://github.com/ValveResourceFormat/ValveResourceFormat) | Reading and writing Source 2 files | MIT |
| [ValvePak](https://github.com/ValveResourceFormat/ValvePak) | Reading and writing `.vpk` archives | MIT |
| [ValveKeyValue](https://github.com/ValveResourceFormat/ValveKeyValue) | Reading Valve's text formats | MIT |
| [TinyBCSharp](https://github.com/jandk/TinyBCSharp) | Reading block-compressed textures | MIT |
| [System.IO.Hashing](https://www.nuget.org/packages/System.IO.Hashing) | Checksums | MIT |
| [three.js](https://threejs.org) | The 3D hero preview (bundled in `ui/vendor/three.js`) | MIT |

These libraries bring in a few more of their own. Their licenses are on NuGet.

The hero previews are made on your own PC from your own game files. OpenLock doesn't contain or redistribute anything from the game.

OpenLock is a fan project and is not affiliated with Valve.
