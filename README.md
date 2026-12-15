# SnowRunner RPM Sound

Replaces SnowRunner's engine sound with one that follows the engine speed. A small Windows tray app next to the game: it reads the game's memory (read-only) and plays the truck's own engine loops by RPM, with optional 3D effects outside the cab.

> **Disclaimer.** Unofficial fan project, not affiliated with or endorsed by Saber Interactive or Focus Entertainment. SnowRunner's end user licence agreement (Focus Entertainment, Article 3) prohibits third-party software that interacts with the game, and modifying the game, without Focus Entertainment's prior written consent. Using this tool may breach the licence agreement, and Focus Entertainment may terminate your licence. You use it entirely at your own responsibility and risk; it is provided "as is", without warranty of any kind.

## Features

- Engine sound driven by engine speed, load and throttle; start/stop sounds replaced too.
- Switches between the truck's cab and outside sounds with the camera view.
- Outside the cab: panning, front/back distance and zoom, from the engine's real position.
- Per-truck profiles in RPM, with tested settings shipped for some trucks.
- Repairs for engine loops with audible pitch drops (pitch flattened, drop cut out).
- Follows the game's volume settings, pause menu and focus.
- Test bench: play any truck's loops from sliders, without the game.
- "Engine after cranking" per truck: ends a dull start sound when the engine catches and revs up with the engine loops instead.
- Undo anytime: "Restore original game sounds", or let Steam verify the game files.

## Planned features

- 3D effects for the truck's other sounds too, such as horn, brakes, gearbox, turbo and wheels. So far only the engine and start/stop sounds have them.
- Support for trucks added by mods. Not guaranteed: it's still open whether their own engine sounds can be read and muted.
- Engine sound for your other running trucks, quieter the further away they are. Not guaranteed either: the app still needs a reliable way to read them from the game's memory.

## Where the RPM comes from

We found no real RPM in the game, only a value for the engine speed: about 0.15 at idle, 1.0 at full throttle and up to about 1.15 in spikes. The app turns it into an estimated RPM:

- **101 trucks:** idle and max RPM are read off the truck's own tachometer dial.
- **Other trucks:** the app learns the value range while you drive. Idle and max RPM start at general defaults; you can set them yourself from the needle.

Standing still, the RPM is close to what the needle shows. While driving, the needle can show much less (seen on the Pacific P12W); the app doesn't follow it there. The sound would work with the raw value too, but "low loop at 1200 RPM" is much easier to tune than "low loop at 0.43".

## Screenshots

![Basic mode](docs/basic.png)

<details><summary>Expert mode and test bench</summary>

![Expert mode](docs/expert.png)

![Test bench](docs/bench.png)

</details>

## Requirements

- Windows, SnowRunner from Steam. Epic and Game Pass versions very likely don't work.
- Trucks from the base game and DLCs. Trucks added by mods aren't supported yet: the app stays silent and the game plays their own sound. If you hear two engines, untick **Sound on** while driving that truck.
- Only the truck you drive has engine sound. Your other trucks are silent even with the engine running, because the app mutes all trucks but only plays yours. Co-op isn't tested yet; other players' trucks are probably silent too.
- .NET 10 Desktop Runtime (x64) or newer.
- The memory paths fit one SnowRunner version (see `pointers/game_version.txt`). After a game update the app may need an update too; it says so.

## Usage

1. Start `SnowRunnerRpmSound.exe`.
2. With SnowRunner closed, press **Apply changes**: mutes the game's own engine sounds in `initial.pak` (a backup is kept).
   For trucks with "Engine after cranking" it also sets how long they crank in the game. Changed by default for CK1500, Khan, Scout 800, Azov 64131 and P12W; untick it in the truck profile to keep the game's timing.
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
