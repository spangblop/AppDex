# AppDex

AppDex is a little open-source launcher I made for Windows. I wanted one place to open my games, apps, and websites and see how much time I spend on them.

## What can it do?

- Import your installed Steam and Epic Games library and keep it up to date.
- Search, sort, pin, and group your apps. Drag them around to set up your own layout.
- Keep track of launch counts, playtime, and individual play sessions. You can also export your history as a CSV or look back at your year in gaming.
- Press Alt+X to bring up Quick Launch while AppDex is running. Customize its layout and set your own shortcuts for individual games.
- Add multiple launch instances to a game, like a vanilla setup and a modded one, with their own executables and launch arguments.
- Change colors, fonts, tile shapes, sizes, artwork, and animations. Save your own appearance presets and share them with friends.
- Reposition or zoom in on individual game covers, and collapse the pinned sidebar when you want more space.
- Let the dice button pick something to play, back up your library, or check for missing executable paths.
- Navigate with a controller and choose how AppDex behaves at startup, in the tray, or after launching a game.

## How to run it

Download the Windows ZIP from [Releases](../../releases), extract it, and open `AppDex.exe`.

## Screenshots

These screenshots use a sample library.

### Library

![AppDex 1.1.0 library showing game covers, pins, launch counts, and total playtime](docs/screenshots/library.png)

### Quick Launch

Open your favorite games with Alt+X, or change the shortcut and layout to suit you.

![AppDex Quick Launch with a custom tiled layout](docs/screenshots/quick-launch.png)

### Launch instances

Keep your modded and vanilla setups on the same game tile.

![AppDex Edit app panel showing a Modded launch instance for Beat Saber](docs/screenshots/modded-profile.png)

### Appearance

Resize a tile directly in the preview and change the look of your library.

![AppDex appearance settings with a draggable tile preview](docs/screenshots/appearance.png)

### Activity

See how much you've played and browse your recent sessions.

![AppDex activity panel showing example play sessions](docs/screenshots/activity.png)

## Build from source

Use Visual Studio Build Tools with MSBuild and the .NET Framework 4.8 targeting pack. Run this command in a Developer PowerShell prompt.

```powershell
msbuild .\AppDex.csproj /p:Configuration=Release
```

The executable is written to `bin\Release\AppDex.exe`.

