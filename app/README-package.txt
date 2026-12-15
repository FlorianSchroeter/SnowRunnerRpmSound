SnowRunner RPM Sound
====================

DISCLAIMER - PLEASE READ
- Unofficial fan project. Not affiliated with or endorsed by Saber Interactive or Focus Entertainment.
- The tool reads SnowRunner's memory while the game runs (read-only) and, if you choose so, changes the game file initial.pak.
- SnowRunner's end user licence agreement (Focus Entertainment, Article 3) prohibits third-party software that interacts
  with the game, and modifying the game, without Focus Entertainment's prior written consent. Using this tool may therefore
  breach the licence agreement, and Focus Entertainment may terminate your licence.
- You use this tool entirely at your own responsibility and risk. It is provided "as is", without warranty of any kind.
  The authors are not liable for any damage or loss, including consequences for your game, saves or licence.
- The app asks you to accept this once at first start.

Replaces SnowRunner's engine sound with one that follows the engine speed.
Runs next to the game in the tray; reads the game's memory (read-only), changes nothing in the running game.

Requirements
- Windows, SnowRunner from Steam (current version). Epic/Game Pass versions very likely don't work.
- Trucks from the base game and DLCs. Trucks added by mods aren't supported yet: the app stays silent and
  the game plays their own sound. If you hear two engines, untick "Sound on" while driving that truck.
- Only the truck you drive has engine sound. Your other trucks are silent even with the engine running, because the app
  mutes all trucks but only plays yours. Co-op isn't tested yet; other players' trucks are probably silent too.
- .NET 10 Desktop Runtime (x64) or newer. If it's missing, Windows says so on start and offers the download.

First start
1. Unpack this folder anywhere and start SnowRunnerRpmSound.exe.
   Windows may warn ("unknown publisher", unsigned exe): "More info" -> "Run anyway".
2. With SnowRunner closed: press "Apply changes". This mutes the game's own engine sounds in initial.pak (a backup is kept).
   For trucks with "Engine after cranking" (truck profile) it also changes how long they crank in the game.
3. Start SnowRunner and drive. Closing the window keeps the app in the tray; quit via the tray icon -> Exit.
   Optional: App -> "Start with Windows" starts it in the tray when you sign in.

Per truck (once, optional but better)
- Idle 3 s (game window focused): learns the idle value.
- Only if the truck profile doesn't say "max from the dial": full throttle standing still 2 s.
  Some trucks rev low while parked: hold full throttle while driving instead.
- Mode "Expert" -> truck profile: idle/max RPM as shown on the tachometer (already set for 101 trucks).

Undo
- "Restore original game sounds" in the app, or let Steam verify the game files.

Feedback
- Mode "Expert" -> the "Live details" box shows what the app reads from the game. A screenshot of it helps with any problem.
- After a SnowRunner update the app may stop recognizing the game until it's adapted. The app tells you when a newer
  version is available (dot on the tray icon, "Update available" in the menu bar); install it via Help -> Updates.
- Select your audio device in Windows before starting the app; after switching devices, restart the app.
- Crackling sound: App -> Audio buffer -> 100 ms (or more), then exit the app via the tray and start it again.

Data (settings, profiles, backup of initial.pak): %LOCALAPPDATA%\SnowRunnerRpmSound
