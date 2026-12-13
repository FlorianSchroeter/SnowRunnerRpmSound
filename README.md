# SnowRunner RPM Sound

Replaces SnowRunner's engine sound with one that follows the RPM needle. A small Windows tray app next to the game: it reads the game's memory (read-only) and plays the truck's own engine loops by RPM, with optional 3D effects outside the cab.

> **Disclaimer.** Unofficial fan project, not affiliated with or endorsed by Saber Interactive or Focus Entertainment. SnowRunner's end user licence agreement (Focus Entertainment, Article 3) prohibits third-party software that interacts with the game, and modifying the game, without Focus Entertainment's prior written consent. Using this tool may breach the licence agreement, and Focus Entertainment may terminate your licence. You use it entirely at your own responsibility and risk; it is provided "as is", without warranty of any kind.

## Features

- Engine sound driven by the real RPM, load and throttle; start/stop sounds replaced too.
- Cab and outside sounds, following the camera.
- Outside the cab: panning, front/back distance and zoom, from the engine's real position.
- Per-truck profiles; idle and max RPM of 101 trucks taken from their tachometer dials, automatic calibration for the rest; tested settings shipped for some trucks.
- Repairs for engine loops with audible pitch drops (pitch flattened, drop cut out).
- Follows the game's volume settings, pause menu and focus.
- Test bench: play any truck's loops from sliders, without the game.
- "Engine after cranking" per truck: ends a dull start sound when the engine catches and revs up with the engine loops instead.
- Undo anytime: "Restore original game sounds", or let Steam verify the game files.

## Screenshots

![Basic mode](docs/basic.png)

<details><summary>Expert mode and test bench</summary>

![Expert mode](docs/expert.png)

![Test bench](docs/bench.png)

</details>

## Requirements

- Windows, SnowRunner from Steam. Epic and Game Pass versions very likely don't work.
- .NET 10 Desktop Runtime (x64) or newer.
- The memory paths fit one SnowRunner version (see `pointers/game_version.txt`). After a game update the app may need an update too; it says so.

## Usage

1. Start `SnowRunnerRpmSound.exe`.
2. With SnowRunner closed, press **Apply changes**: mutes the game's own engine sounds in `initial.pak` (a backup is kept).
   For trucks with "Engine after cranking" it also sets how long they crank in the game. Changed by default for CK1500, Khan and Scout 800; untick it in the truck profile to keep the game's timing.
3. Play. Closing the window keeps the app in the tray.

Per truck, once: idle 3 s, then, only for trucks without known dial values, full throttle standing still 2 s (calibrates the RPM range; some trucks rev low while parked, hold full throttle while driving there).

Settings, profiles and the `initial.pak` backup live in `%LOCALAPPDATA%\SnowRunnerRpmSound`.

**Crackling sound:** App → Audio buffer → 100 ms or more, then restart the app. Seen with a wireless headset, where 150 ms helped.

**Audio device:** select it in Windows before starting the app. Switching devices while the app runs isn't supported; restart the app afterwards.

**Updates:** the app looks for a newer release on GitHub at start and once a day, and only notifies you (tray icon dot, "Update available" in the menu bar). Nothing is installed until you press "Update now" under Help → Updates…; settings and profiles stay. GitHub sees your IP address with each check; turn it off under App → Check for updates.

## No game data in this repository

The app reads all sounds from your own game installation. This repository contains only code, memory paths and numbers (settings, repair recipes), no game files or audio.

## Credits

Developed with help from Claude (Anthropic).

## Build

- `dotnet build -c Release app`: the app with `pointers/` and `app/truckdefaults/` next to the exe.
- `publish.cmd`: release files in `dist/`: `SnowRunnerRpmSound.zip`, its `.sha256` and `game_version.txt`.

`app/` is the app; `pointers/` holds the memory paths it ships with and `game_version.txt` (the SnowRunner exe they were found on).
