# IRIS

IRIS reads player nameplates in Star Citizen, looks the names up on RSI, and marks players and orgs from your lists with coloured brackets and a side panel. Borderless mode is required.

To download click Releases on the right side of the GitHub page >>>

Join the community on Discord for feature requests and bug reporting: https://discord.gg/tdPPEfhsWj 

## Windows warning

IRIS.exe is not code-signed, so Windows SmartScreen may show "Windows protected your PC". Click More info, then Run anyway.

## Quick start

1. Run IRIS-installer.exe, or unzip IRIS-portable.zip to an IRIS folder.
2. Run IRIS.exe. The first time, Windows may ask to install Microsoft .NET; accept.
3. Set Star Citizen Window Mode to Borderless (Sorry other modes do not work).
4. In game, use Shift+F3 (default) to toggle On/Off IRIS and F3 (default) to toggle the Interactive Overlay.
5. Most settings are in the Interactive Overlay (F3): the Settings and Sound buttons on the left. The tray icon's Settings holds import/export, capture, cache and logging settings.

## Requirements

- Windows 10 version 2004 or later.
- Microsoft .NET 10
- Star Citizen in Borderless mode.

## How it works

IRIS only reads the picture of the Star Citizen window, like recording software. It never reads game memory, injects code or sends input to the game. It reads values Star Citizen offers to other programs via Telemetry. This feature defaults off, and can be turned on in Settings.

IRIS picks how it captures the game. On Windows 11 24H2 or later it uses Windows Graphics Capture, which gets every frame of the game. On older Windows it uses Desktop Duplication, unless "Show overlay in screenshots and recordings" is on. That option needs Windows Graphics Capture, which older Windows limits to about 50 frames a second, and on Windows 10 a yellow border shows around the game.

Interactive Overlay > Settings > CPU Usage: Normal (default), High or Ultra. Higher settings read and scan more often, so names are found and confirmed sooner, and use more CPU.

## Interactive Overlay Settings page

- Switches: toggle IRIS, Name Tracking, Name Brackets, Info Panel and Mining Tracking on or off.
- Display: Text Size, Accent Color, Date Format and CPU Usage.
- Hotkeys: the same three hotkeys as the tray Settings window.
- Panel Content: how org names show in the Info Panel, Display Only Main Org, Keep Lost Players in Info Panel, Mining Label Zoom.
- Screen Areas: Resize Name Tracking Boundary, Resize Mining Tracking Boundary, Resize Interactive Overlay and Resize Info Panel.
- Open Tray Settings opens the tray Settings window.

## Sound page

- Sound Volume: Global sets the volume of every IRIS sound.
- Name Brackets: rules that play a sound notification for players. Mining Signal: rules that play a sound when a signal of an ore is found, or when ore scan is above a quality threshold you set. Each has its own Sound Notification Cooldown (1-999 seconds).
- Sounds: the built-in sounds.
- Your Sounds: + Sound adds a WAV file of up to 5 seconds.

## Lists

- In the tray Settings window, the Players, Orgs and Org-Attribute tabs set who gets a bracket and which colour.
- Orgs and Org-Attribute tabs each have a Color Rank: when several rows match a player, the higher-ranked colour wins.
- Import and Export share lists; a Hosted Config URL lets an org share one list.
- Config\exclusions.txt holds names IRIS ignores; edit it in Notepad.
- "Only check main org" (Orgs and Org-Attribute tabs) ignores a player's affiliate orgs for that tab.
- Players on no lists get the No Match colour (in Org-Attribute tab), Grey by default.

## Hotkeys

Change them in the Interactive Overlay's Settings page or in the tray Settings window (Settings tab); both show the same hotkeys.

- Shift+F3: Toggle IRIS On/Off.
- Activate IRIS for 10 seconds (10-999) while the overlay is off: no key by default; set one in either Hotkeys section.
- F3: Toggle Interactive Overlay (click players to colour them, open a dossier, write notes); Esc or its X button also closes it.

## Mining

- In scan mode, IRIS finds the signal inside the Mining Tracking Boundary, reads its number and shows the matching resource (for example "Riccite 2x") in a label under the signal. The label follows the signal as you turn, stays where it is when the number can't be read, and disappears 1 second after the last number.
- The tray Settings window (Settings tab) has Edit Mining Signals Data, which opens Config\mining.txt to change the look-up table; delete that file to go back to defaults.
- A signal above the table maximum shows "Multiple" or "Ore/Multiple".
- With an Ore Quality sound rule, IRIS also reads the quality numbers of the SCAN RESULTS mining panel. The font is small so a low FOV in graphics settings is recommended for an accurate read.
- Mining Tracking can be turned off in the Interactive Overlay's Settings page.

## Network

- robertsspaceindustries.com: name lookups.
- Your hosted config URL, only if you set one (a public website: IP addresses and local network names are refused).
- Update check (can turn off): api.github.com.
- Update download (if you accept): github.com, *.githubusercontent.com.
- Star Citizen's telemetry service on your own PC (127.0.0.1), only if you turn Telemetry on: reads game session values such as FPS and ping.

Nothing else is sent anywhere.

Support and privacy questions: Discord (link at the top).

## Updating

With "Check for updates" on (the default), IRIS asks at start when a new version is out and can update itself; it restarts when done.

By hand: run the new IRIS-installer.exe, or download IRIS-portable.zip and copy its IRIS.exe and \Data folder to your current folder.

## Uninstall

Installed: Windows Settings > Apps > IRIS > Uninstall. Uninstall removes IRIS and all its files, including lists, settings and dossier notes. Copy any you want to keep first.

Portable: quit IRIS and delete its folder.

## License

GPL-3.0 (LICENSE.txt). Third-party licenses: THIRD-PARTY-NOTICES.txt.

IRIS is an unofficial Star Citizen fan project, not affiliated with the Cloud Imperium group of companies. All content not authored by its creator belongs to its respective owners. Official site: https://robertsspaceindustries.com