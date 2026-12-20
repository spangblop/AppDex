<p align="center">
  <img src="Assets/AppDexMark.png" alt="AppDex logo" width="76">
</p>
<h1 align="center">AppDex</h1>
<p align="center"><strong>One place for everything you play.</strong></p>
<p align="center">
  <a href="../../releases/latest"><strong>Download for Windows</strong></a> ·
  <a href="#modded-games">Modded games</a> ·
  <a href="#make-it-yours">Fully customizable</a>
</p>

I made AppDex because I wanted to open any of my games without having to have a bunch of different launchers open. This app allows you to link Steam and Epic Games libraries into one place with support for modded builds of those games from Thunderstore, Modrinth and CurseForge. You can add a game (or even a website) to it yourself or simply detect any open instances as a game. Any feedback is appreciated.

![AppDex 1.2.0 library with game artwork, pinned games and modded instances](docs/screenshots/library.png)

## Modded games

**New in 1.2.0 — Thunderstore, Modrinth and CurseForge support.**

Find your installed modded profiles straight from your library. Add the ones you want, or import all ready-to-launch profiles at once. You'll Never even need to open Thunderstore or Modrinth to launch a modded instance with them. (Curseforge will unfortunately need to be opened)

![The new modded instance importer with Thunderstore, Modrinth and CurseForge](docs/screenshots/modded-intro.png)

Keep vanilla and modded setups on the same game's tile. Pick your profile when you click, or set a favorite to launch by default. You can control instance prompts separately in the library and Quick Launch.

![Minecraft Java Edition instance picker with vanilla and modpack options](docs/screenshots/modded-profile.png)

AppDex now shows what's happening while a modpack starts, even when a launcher needs a little time to open. Some profiles require a one-time setup in their mod manager. CurseForge may open briefly to start Minecraft.

![Modded launch progress while waiting for CurseForge](docs/screenshots/modded-launch.png)

<details>
<summary>See what importing modpacks looks like</summary>

![CurseForge profile browser showing launch-ready instances and setup requirements](docs/screenshots/modded-import.png)

</details>

## Quick launch menu

Press **Alt+X** and Quick Launch pops up over whatever you're doing. Search your library, launch a game, pick an instance, or return to the main window. Make it a tiled grid or a list, choose your own games and arrange them however you like.

You can also set custom launch hotkeys for individual games.

<p align="center">
  <img src="docs/screenshots/quick-launch.png" alt="Custom tiled Quick Launch menu" width="590">
</p>

## Fully customizable

- Drag games into pins, reorder tiles and group related games.
- Choose your own colors, fonts, tile sizes, corners and animations.
- Resize the tile preview directly, and crop or reposition artwork per game.
- Save and share appearance presets.
- Collapse the pinned sidebar, let tiles scale with the window, or show artwork in the background.

![The interactive appearance editor with adjustable tile preview](docs/screenshots/appearance.png)

There are also four experimental library layouts in Developer settings if you feel like trying something different.

## See what you've been playing

Track playtime, launch counts and individual sessions, including which modded profiles you've played. Browse your activity, export your session history as a CSV, or take a look at your year in gaming.

![Activity panel with example playtime and modded session history](docs/screenshots/activity.png)

## A few other handy things

- Automatically sync installed Steam and Epic Games titles.
- Let the dice button pick something to play, with an option to exclude games from the draw.
- Back up and restore your library and settings.
- Check your library for missing executable paths, or quickly remove several entries with Bulk remove.
- Navigate with a controller and keep hotkeys and playtime tracking running in the system tray.
- Choose whether the app opens at Windows startup, minimizes to the tray, or closes after starting a game.

## Get started

1. Download the Windows ZIP from [GitHub Releases](../../releases).
2. Extract it into a folder and open `AppDex.exe`.
3. Turn on library sync or add your own games and apps.

AppDex starts with an empty library. Steam and Epic games must be installed locally to be imported. Modded profile discovery uses your installed mod managers. For playtime tracking and global hotkeys, leave AppDex open or in the system tray.

*The screenshots above use an example library, example playtimes and a simulated modpack launch state.*

## Build it yourself

Use Visual Studio Build Tools with MSBuild and the .NET Framework 4.8 targeting pack. From a Developer PowerShell prompt:

```powershell
msbuild .\AppDex.csproj /p:Configuration=Release
```

The executable is written to `bin\Release\AppDex.exe`.

To run the reliability checks with temporary profiles:

```powershell
msbuild .\AppDex.csproj /p:Configuration=ReliabilityTests
.\bin\ReliabilityTests\AppDex.ReliabilityTests.exe
```

Made by Spangblop.
