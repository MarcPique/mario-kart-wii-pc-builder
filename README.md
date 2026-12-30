<div align="center">

![Mario Kart Wii PC Builder](docs/hero.svg)

![Windows x64](https://img.shields.io/badge/Windows-x64-1478c8?style=for-the-badge&logo=windows)
![Your own disc](https://img.shields.io/badge/Source-Your%20own%20PAL%20disc-343c4a?style=for-the-badge)
![Retro WFC](https://img.shields.io/badge/Retro%20WFC-Online-27ae60?style=for-the-badge)
[![License](https://img.shields.io/badge/License-GPL--3.0-56a85b?style=for-the-badge)](LICENSE)

### Your Mario Kart Wii disc. Your Windows game.

![Mario Kart Wii online menu](docs/screenshots/online-two-menu.png)

**Choose your PAL disc image → build locally on your PC → play with WiiCompiled Launcher.**

[Releases](https://github.com/DGame97/mario-kart-wii-pc-builder/releases) · [Screenshots](#screenshots) · [Installation](#installation) · [Features](#game-and-runtime-features) · [Build from source](#building-the-installer)

</div>

This fork builds a native Windows version of Mario Kart Wii from **your own PAL RMCP01 disc image**. PC settings are integrated into the game's menus. The public installer does **not** contain the game ROM, a prebuilt game, save files, or console keys.

> **Fork development status:** the WiiCompiled Launcher and Builder changes described below are on the `wiicomplied-launcher-updates` branch and are still being validated by GitHub Actions. This fork has not published its own installer release yet. Check the [Actions page](https://github.com/DGame97/mario-kart-wii-pc-builder/actions) for build status and [Releases](https://github.com/DGame97/mario-kart-wii-pc-builder/releases) for published downloads.

## What's new in this fork

### WiiCompiled Launcher

This fork introduces a dedicated, self-contained Windows Launcher for managing a Mario Kart Wii PC installation.

- **Home dashboard:** detects the selected installation and displays the base game, Retro Rewind content, and PC build status.
- **Game launch options:** launch Retro Rewind or the base game, or choose another compatible game folder.
- **Build verification and repair:** inspect the installed native build and use the existing repair workflow when files or build inputs need attention.
- **Separate update areas:** Retro Rewind content updates and native PC build maintenance are handled as separate tasks.
- **Settings interface:** view and edit audio, graphics, gameplay, controller, and connectivity preferences stored in the runtime's `Config.toml`.
- **Portable-installation handling:** safer detection of older portable layouts and more careful resolution of the configuration file location. The Launcher avoids guessing when an old installation is ambiguous.
- **Diagnostics:** installation status, activity information, and Launcher logs.

The Launcher is published as a self-contained Windows application, so users do not need to install .NET separately.

**Update-channel note:** the Launcher currently manages Retro Rewind content through the official Retro Rewind feed. Automatic self-updating of WiiCompiled Launcher from this fork's GitHub Releases is **not implemented yet**. The Builder's **Add / Update Launcher** button currently installs the Launcher bundled inside that Builder version; it does not yet download the newest Launcher release.

The targeted-patch catalogue is also not configured yet, so the Launcher does not claim that independently downloadable runtime patches are available.

### PC Builder improvements

- **English and Spanish interface:** switch the Builder's interface language independently of the selected in-game language.
- **Automatic build-worker allocation:** estimate a suitable translated C++ compile pool using logical CPU count, total physical memory, and currently available memory.
- **Manual worker override:** retain an explicit worker-count option for users who want to control parallelism themselves.
- **Launcher integration:** install WiiCompiled Launcher during a new build, or add it to a compatible existing installation using **Add / Update Launcher**.
- **Shortcuts:** create a Start Menu shortcut and optionally a desktop shortcut.
- **Existing-installation safety:** adding the Launcher does not rebuild the game or replace `GameData`, `UserData`, `Config.toml`, or Retro Rewind content.

### Runtime and installation improvements

- Shared runtime configuration handling for audio, graphics, gameplay, controller, and connectivity settings.
- Safer TOML updates designed to preserve unrelated settings and existing comments.
- Better handling of portable installations and their `UserData/Config.toml` location.
- More installation, configuration, controller, and portable-layout self-tests.
- Improved controller defaults and automatic player assignment for connected gamepads.

These are development-branch changes, not a claim that a new public release has already passed CI. The fork's first installer release will be published after the workflow and resulting executable have been checked.

## Game and runtime features

| Area | Features |
|---|---|
| Original presentation | Mario Kart Wii window title and icon, with initial preparation performed in the background |
| In-game PC settings | Native in-game options and pause-menu integration |
| Display and graphics | Original Wii, Low, Medium, High, Ultra, and Custom presets; windowed, borderless, and fullscreen modes; V-Sync, bloom, MSAA, anisotropic filtering, sharpening, and 60/120 interpolation options |
| Aspect ratios | 16 formats, including 4:3, 16:9, 21:9, 32:9, 48:9, and Auto |
| Languages | 15 languages, with immediate in-game switching |
| Controllers | Up to four local players, automatic J1–J4 assignment, and in-game reassignment |
| Retro Rewind | Retro Rewind 6.14.3 content, additional tracks, and custom character variants |
| Retro WFC | Online play for one or two local players per PC, with login, friends, and room selection |
| Dolphin texture packs | PNG, DDS, ZIP, and 7z texture files; enable, disable, and reload without restarting |
| My Stuff and save banks | Five original My Stuff modes and confirmed switching between the two save banks without restarting the game process |
| Desktop exit | Native confirmation dialog, with Cancel selected by default |

The game's icon is extracted locally from the banner on the user's own disc. No game image is sent to this project.

## 15 languages without restarting

**Español · English · Français · Deutsch · Italiano · Nederlands · Čeština · Suomi · Русский · Türkçe · Español LA · Català · Galego · Euskara · Andalûh**

Changing the language updates the game's text, Retro Rewind text, and PC options immediately, including menus that are already open. Existing fonts are used. Voice audio and text embedded in images are not translated. Notices sent by the Retro WFC server remain in the language supplied by that server and may be in English.

The existing 1.2.0 localization work includes a catalogue of 92 PC strings per language (1,380 entries total) and 1,543 game-text fragments per language for Catalan, Galician, and Basque. Those three language sets received contextual review after automated translation. Andalûh is an EPA transcription of Spanish. These are unofficial translations and are not certified by native-language reviewers. See [localization scope and checks](docs/LOCALIZATION.md).

## Display and graphics

Available presets are **Original Wii, Low, Medium, High, Ultra, and Custom**. Display modes include windowed, borderless, and fullscreen. Options include internal and window resolution, V-Sync, an FPS counter, bloom, 4x MSAA, anisotropic filtering, sharpening, and 60/120 interpolation.

The 16 aspect-ratio choices are Auto, 4:3, 5:4, 3:2, 16:10, 16:9, 1.85:1, 2:1, 21:9, 43:18 (3440×1440), 64:27 (2560×1080), 32:10, 32:9, 48:9, 1:1, and 9:16.

The full selector is under **Advanced Options → Display → Aspect Ratio**. Auto follows the window size. Fixed formats preserve the selected proportions and use letterboxing where appropriate. The camera adapts to the selected format. Internal resolution has its own page.

Aspect ratio, MSAA, and anisotropic filtering can be changed without restarting. Bloom is applied when a scene loads. The 16 formats and a 32:9 race have been tested on a limited set of hardware; this does not certify every monitor or GPU combination.

## Controllers and local multiplayer

When the game starts or a controller is connected or disconnected, physical gamepads are assigned to **J1, J2, J3, and J4** before the keyboard. Existing device order is preserved and free player slots are filled. **If no gamepad is connected, the keyboard controls J1.**

Under **Advanced Options → Controllers**, select a device and assign it to the desired player. The clear action releases a slot. Manual assignments remain until the controller roster changes or the game is restarted.

The selector recognizes DualSense, DualShock, Xbox, Switch Pro, Joy-Con, and generic Switch controller families. It displays the full detected device name and retains device identity across disconnect/reconnect events. A DualSense Edge over Bluetooth has been tested, along with virtual-controller, four-player, and live connection/disconnection scenarios. Other models and four simultaneous physical controllers still need testing on those devices.

The default face-button layout follows Nintendo's arrangement: A on the right, B at the bottom, X at the top, and Y on the left. For DualSense/DualShock, Circle accepts and accelerates; Cross backs out and brakes; Triangle maps to X; Square maps to Y. Old saved defaults are corrected while explicit custom bindings are preserved.

## Retro Rewind tracks and character variants

The build integrates **Retro Rewind 6.14.3**, including its additional tracks and gameplay changes. To display the full track list, use **Single Player → Settings → Race → Track Selection → All Tracks**. This option is enabled for new settings; existing user settings are preserved.

Custom character variants can also be used in local races. Select a character and press **L/R** to choose a variant before confirming. With the default DualSense mapping, use **L1/R1**. Mario (Fire) has been checked in Grand Prix as well as on the character selection screen. Available variants depend on the installed pack.

## Dolphin texture packs

1. Copy loose **PNG/DDS** textures or **ZIP/7z** archives into <code>UserData/Load/Textures/RMCP01/</code>. The <code>RMC/</code> folder is also supported for packs without a region-specific folder.
2. Keep Dolphin's **<code>tex1_...</code>** filenames and the pack's folder structure. Nested folders are supported.
3. Open **Advanced Options → Texture Packs**, enable textures, and select **Reload**. The folder button opens the relevant location.

ZIP and 7z archives are imported in the background at startup or reload. You do not need to restart the game or install 7-Zip separately. Loose PNG/DDS files take priority over compressed files. The menu displays the import status and texture count; completed imports are cached.

If a texture is missing, damaged, or unsupported, the original texture is used for that part. Disable or remove a pack and reload to return to the originals. Game files are not overwritten, and no texture pack is included or downloaded by this project. RAR archives must be extracted first; encrypted archives are not imported. See [texture-pack folders, compatibility, and limits](docs/TEXTURE-PACKS.md).

## Screenshots

These are screenshots from local tests of the Builder, in-game menus, and races. Screenshots are stored in `docs/screenshots/`.

<p align="center">
  <img src="docs/screenshots/installer.png" width="800" alt="Mario Kart Wii PC Builder installer">
</p>

| Main menu and online | Display and aspect-ratio settings |
|---|---|
| ![Main menu with online and desktop exit](docs/screenshots/online-two-menu.png) | ![Advanced display options](docs/screenshots/advanced-options.png) |
| **Pause menu** | **Settings opened while a race is paused** |
| ![Advanced options in the pause menu](docs/screenshots/pause-menu.png) | ![Settings during a paused race](docs/screenshots/pause-settings.png) |
| **Catalan** | **Galician** |
| ![Catalan language in game](docs/screenshots/language-catalan.png) | ![Galician language in game](docs/screenshots/language-galician.png) |
| **Basque** | **Andalûh** |
| ![Basque language in game](docs/screenshots/language-basque.png) | ![Andalûh transcription in game](docs/screenshots/language-andaluh.png) |
| **Controller assignment** | **Texture-pack management** |
| ![Controller assignment and detected device name](docs/screenshots/controllers.png) | ![Texture-pack settings](docs/screenshots/texture-packs.png) |
| **Custom character selection** | **Custom character in a local race** |
| ![Custom character variant selection](docs/screenshots/custom-character.png) | ![Custom character variant during Grand Prix](docs/screenshots/custom-character-race.png) |
| **Desktop-exit confirmation** | **21:9 aspect ratio** |
| ![Exit confirmation dialog](docs/screenshots/exit-confirmation.png) | ![21:9 aspect-ratio selection](docs/screenshots/aspect-ratios.png) |
| **Catalan game-menu terminology** | **Engine classes and Grand Prix description** |
| ![Catalan game menu](docs/screenshots/catalan-game-menu.png) | ![Engine classes and Grand Prix text](docs/screenshots/catalan-engine-classes.png) |

**32:9 race:** Mario (Fire) in Grand Prix, captured in a 1920×540 test window. This demonstrates camera framing and does not use an HD texture pack.

<p align="center">
  <img src="docs/screenshots/ultrawide-race.png" width="1000" alt="Mario Fire in a 32:9 Grand Prix test window">
</p>

**WiiCompiled Launcher screenshots:** the current gallery predates the new Launcher interface. Add screenshots of its Home, Updates, and Settings pages to `docs/screenshots/` once a validated build is available.

## In-game settings

From the license selection screen, open **Options → Advanced Options**. During a local race, open the pause menu and select **Advanced Options**. No F10 key or floating overlay is required during gameplay.

The lower navigation button cycles through **Display → Graphics Quality → Language → Controllers → Updates → Internal Resolution → Texture Packs → My Stuff → Save Banks**. The 16-format selector is on the first Display page.

**My Stuff** offers five original modes: Disabled, CTGP, Retro Rewind, and two music-only variants. Copy files into <code>UserData/MyStuff/CTGP/</code> or <code>UserData/MyStuff/RetroRewind/</code>, choose the mode, and select Apply from Options. Preparation takes place in the background, and in-flight reads keep their previous content. Files are observed on subsequent loads; the five reserved background themes can also be added during a session. New paths that would alter file indices already used by the game are not supported.

**Save Banks** lets you switch between the two save banks after confirmation, with Cancel selected by default. The game returns to the title screen and reloads the license data in the same process. Use this while the game is not saving. A pending save or invalid bank leaves the current bank unchanged.

## Retro WFC online

Online play is integrated with Retro Rewind 6.14.3 and supports **one or two local players per PC**. Open **Online** from the original game menu. Login, friends, and room selection use native menus in the same game process; the game does not need to close or switch executables. Availability and rules are controlled by [Retro WFC](https://rwfc.net/).

Public rooms are queried at startup and refreshed every **40 seconds**. The room counter shows its status. The Rooms button opens compatible rooms with pagination and availability notices. Worldwide matchmaking and friend rooms are also available.

Login, friend-room creation and closure, and joining Retro and CT rooms have been checked. Other modes and host-transition scenarios need further testing. **Up to four local players offline; up to two local players per PC on Retro WFC.**

## Current limitations

- **Four online players from one PC are not implemented.** The current protocol supports two players per connection.
- A dedicated **CT 200cc** room path is unavailable. The server recognizes `vs_22`, but the integrated selector and region logic do not offer that mode. See [Retro compatibility checks](docs/RETRO-COMPATIBILITY.md).
- My Stuff must preserve existing file indices, so arbitrary new paths cannot be added during a session. Save-bank switching requires the game to be idle and returns to the title screen without restarting the process.
- The game can detect a new Retro Rewind version and leave a local update signal beside `GameData`. WiiCompiled Launcher can use that signal to request an immediate check. The Launcher also checks the feed when opened and, while it remains open, checks weekly. Asset-only updates can be applied when they do not change `Code.pul`. If compiled code changes, the existing installation is preserved and a compatible game rebuild is required. Updates are not applied while the game is running.
- Language review does not certify every inherited translation or every text layout. Controller, GPU, display, and texture-pack testing does not cover every hardware and content combination.
- WiiCompiled Launcher self-updating from this fork's GitHub Releases is not available yet. The Builder currently installs the Launcher version bundled with it.

## Installation

1. Visit the fork's [Releases page](https://github.com/DGame97/mario-kart-wii-pc-builder/releases). A fork-owned installer will be listed there after the first successful and verified release.
2. Select your own **PAL RMCP01** Mario Kart Wii disc image in ISO, WBFS, or RVZ format.
3. Choose an installation folder and select **Build and Install**. The Builder creates the game installation and includes WiiCompiled Launcher.
4. Open **WiiCompiled Launcher** to launch the game, inspect the installation, and manage supported maintenance tasks.

For a compatible existing Recomp installation, use **Add / Update Launcher** and select the folder containing `Mario Kart Wii.exe` and `GameData`. This adds the Launcher and its shortcuts without rebuilding the game or replacing `GameData`, `UserData`, `Config.toml`, or Retro Rewind content. At present, this button uses the Launcher bundled in the Builder.

You do not need to install Python, .NET, Visual Studio, or Dolphin to use the published installer. The Builder includes its own runtime and downloads verified WiiCompiled and Retro Rewind tools. Translation and compilation run on your PC. Your disc image is not uploaded.

**Requirements:** Windows 10/11 x64, an AVX2-capable CPU, a D3D12-compatible GPU, an Internet connection, and **20 GiB of free disk space** for the build. 16 GiB of RAM is recommended. Build time depends on your hardware and the required downloads.

The desktop shortcut launches the selected installation; game data remains in its installation folder. If a file with the same shortcut name already exists on the desktop, the Builder keeps it and uses another name.

## Installation files and saves

~~~text
Your installation/
├── WiiCompiled-Launcher.exe  # launcher, checks, and supported updates
├── Mario Kart Wii.exe        # game executable
├── GameData/                 # game built from your disc
├── UserData/                 # settings, saves, and logs
└── .mkwii-builder/           # local build tools and cache
~~~

To move an installation to another PC, copy **WiiCompiled-Launcher.exe, Mario Kart Wii.exe, GameData, and UserData**, then open WiiCompiled Launcher from that folder. Existing shortcuts retain their original path and may need to be recreated after moving the folder.

Save data: <code>UserData/Saves/RetroWFC/RMCP</code>. Wii data: <code>UserData/NAND</code>. Settings: <code>UserData/Config.toml</code>. Builder-created updates preserve UserData and keep the previous game data as <code>GameData.previous</code>.

The <code>.mkwii-builder</code> folder is not required to play. It contains tools, downloads, and generated sources used only on your PC. To uninstall, close the game, keep UserData if you want to preserve your saves, and remove the installation folder and any desktop shortcut.

## Troubleshooting

- **Incompatible disc image:** the Builder accepts an unmodified PAL RMCP01 image. It checks the game ID and hashes of `main.dol` and `StaticR.rel`.
- **Interrupted download:** run the Builder again. Its cache is retained, and downloads are checked with SHA-256 before use.
- **Non-ASCII folder path:** the Builder creates an ASCII alias for the Windows toolkit. If Windows does not permit it, choose a folder using A–Z letters and numbers.
- **Build failure:** enable **Show Details** and inspect <code>.mkwii-builder/builder.log</code>. Review personal paths before sharing a log.
- **Interrupted update:** if `GameData` is missing and `GameData.previous` exists, close the game and restore the previous folder as `GameData`. Keep or move `GameData.previous` before another update. Never replace UserData with a test profile.

The installer is not Authenticode-signed. A published release will include `SHA256SUMS.txt` so the downloaded executable can be verified.

## Building the installer

The repository retains sources and history from **[WiiCompiled v0.9.3](https://github.com/patchzyy/Wiicompiled/releases/tag/v0.9.3)**, alongside this fork's runtime and Builder changes. Aurora changes are stored in `pc-builder/patches/aurora-main`; other source inputs are obtained from pinned toolkits. The original upstream README is preserved at [docs/UPSTREAM_README.md](docs/UPSTREAM_README.md).

To build the **installer** without a game image:

~~~powershell
python -m unittest discover -s pc-builder/tests -v
python pc-builder/build_installer.py
~~~

Maintainers need Python 3 and .NET SDK 10. The output is <code>pc-builder/dist/MKWii-PC-Builder.exe</code>. Versions and hashes are recorded in [pins.json](pc-builder/worker/pins.json). The payload is assembled from an allow-listed source manifest and does not copy files from a game installation.

Command-line example:

~~~powershell
.\MKWii-PC-Builder.exe --iso "D:\My disc.iso" --install-dir "D:\Mario Kart Wii PC"
~~~

The `--self-test` option checks the embedded runtime. Other options include `--no-desktop`, `--desktop-dir`, `--cache-dir`, `--language es`, and `--jobs 4`.

## Credits and licensing

WiiCompiled / **patchzyy**, Retro Rewind / Retro WFC, MelgMKW / Pulsar, Aurora, and the authors of the libraries used by this project. Development was assisted by **Codex (OpenAI, GPT-6)**, with local builds and testing. See [third-party notices](pc-builder/THIRD-PARTY-NOTICES.md).

**Unofficial fan project. Mario Kart Wii and its trademarks belong to Nintendo.** This fork's code is distributed under **GPL-3.0**; third-party libraries retain their own licenses. Screenshots document the project and are not game-resource packages.
