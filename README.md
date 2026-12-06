# PhoneBox Games Tab

**English** · [Português (Brasil)](README.pt-BR.md)

A **Games** page for [PhoneBox](https://github.com/ersinkoc/phonebox): while you play on your Windows PC, the phone on
your desk shows the live FPS, frame time, 1% / 0.1% lows, a 2-minute FPS chart, the game's cover art, the session timer,
today's play time and GPU / CPU / RAM load. When you are not playing it shows your recent sessions and the games you
played most this week.

![Games tab while playing](docs/screenshot-en.png)

> Community add-on. It is not part of PhoneBox and not affiliated with its author. It only uses PhoneBox's public
> local API (`/api/push`, `/api/settings`) and its **Custom HTML** widget, so the PhoneBox app and agent are unchanged.

## Features

- **FPS from RTSS.** Per-process frame rate and frame time are read from RivaTuner Statistics Server's shared memory.
  The collector does not inject into games; RTSS must be running and reporting the game.
- **Choose hardware telemetry.** Select MSI Afterburner or the bundled LibreHardwareMonitor provider in the widget.
  The choice is saved locally. RTSS remains the source for game detection and per-process FPS.
- **Knows what you are playing.** Steam (name, cover, total hours on Steam), Xbox / Game Pass (official name and art
  from the Microsoft Store catalog), Epic, GOG and plain `.exe` games.
- **Play time.** Session timer, today's total, top games of the last 7 days, recent sessions with their average FPS.
- **Opens itself.** A PhoneBox rule switches the phone to the Games tab when a game starts and back when it ends.
- **Your lists.** Plain-text files to include or ignore programs and to add your own game folders.
- **English and Portuguese**, following the phone's language.

## Quick start

### Before installing

- A Windows 10/11 PC running [PhoneBox](https://github.com/ersinkoc/phonebox) 0.9.24 or newer. Keep the PhoneBox
  agent running; the installer finds its port automatically (default `8765`).
- **RTSS is required for game detection and FPS**, whichever hardware source you choose. Install and start
  RivaTuner Statistics Server. In RTSS, make sure the game's application profile has **Application detection level**
  set to something other than **None/Off**. If the game has no profile, add its `.exe`.
- To build the collector from this source folder, install the **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)**.
  If you have a prebuilt `bin\` folder, the **.NET 10 Desktop Runtime** is sufficient unless the installer needs to
  rebuild it.
- Hardware readings are optional: choose **MSI Afterburner** or the bundled **LibreHardwareMonitor** provider.
  You do not need to install the LHM desktop app for the bundled provider.

### Install and open the Games page

1. Download and extract this repository (or clone it).
2. Open PowerShell in the extracted project folder—the folder containing `install.ps1`—as the same Windows user who uses
   PhoneBox, and run it as Administrator. Approve the UAC prompt.
3. Run:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
   ```

   The execution-policy bypass applies only to this PowerShell process; it does not change your system policy.
   The installer builds the collector into `bin\` if it is missing or out of date, backs up your PhoneBox settings to
   `%LOCALAPPDATA%\PhoneBoxGamesTab\`, adds the **Games** page and automatic **Game running → Games tab** rule, and
   creates the **PhoneBox Games Tab** scheduled task with the highest run level so LibreHardwareMonitor can access
   hardware sensors. The task starts the collector now and at your next logon, and restarts it if it crashes.
4. Refresh or reopen PhoneBox and open the **Games** page. Start a game; the page should show its status and FPS.
5. In **Hardware telemetry**, choose **MSI Afterburner** or **LibreHardwareMonitor**. Your choice is saved in that
   browser on that device; choose it separately on other phones/browsers.

The installer normally detects the PhoneBox agent port. For a custom port, use `.\install.ps1 -Port 9000`. Use
`.\install.ps1 -NoRule` to skip automatic page switching, or `.\install.ps1 -Rebuild` to force a collector rebuild.

### Set up your telemetry sources

| Data | What must be running or configured |
|---|---|
| Game detection and per-game FPS | RTSS, with application detection enabled for the game. This is always required; the hardware dropdown does not change it. |
| MSI Afterburner hardware data | Start MSI Afterburner and select it in the widget. Enable the sensors you want under **Settings → Monitoring**. The mapping recognizes GPU memory/junction and DIMM temperatures, plus SSD `Composite Temperature` and `Temperature #1` when Afterburner exposes them. The widget labels the latter two **SSD composite** and **SSD #1**. Sensor and FPS low metrics depend on what Afterburner reports. |
| LibreHardwareMonitor hardware data | Select it in the widget. Its sensor library is bundled in the collector, so a separate LHM app is not required. The sensors it can read depend on your hardware, drivers, and permissions. |

The selected source is used as-is: if it is offline or does not provide a particular sensor, that reading stays unavailable
(`—`) rather than silently switching providers. RTSS game/FPS data continues independently. Average FPS and 1% / 0.1%
lows are shown when their sources report them; Afterburner provides the low metrics when available.
The widget defaults to MSI Afterburner, so select LibreHardwareMonitor explicitly if you are not running Afterburner.

Sensor names and source identifiers are mapped in `collector\telemetry-mappings.json`. Add or edit a rule there to
recognize another label; the collector copies the file to `bin\telemetry-mappings.json` when it is published. Afterburner
rules can match source IDs, sensor names, and units; LHM rules can match hardware type/ID, sensor type, and names.
`scale`, `aggregation`, and exclusion fields handle unit conversions and threshold sensors. Restart the collector after
editing the copied file. RTSS's FPS/frame-time shared-memory layout is in the same file; RTSS supplies game performance
data, not hardware temperatures.

### Confirm that it is working

With RTSS running, open PowerShell in the project folder and run:

```powershell
dotnet .\bin\PhoneBoxGamesTab.dll --test
```

For five seconds this lists the processes RTSS reports with FPS and prints readings from both hardware readers,
including the `Afterburner drives` line for SSD composite and SSD #1 when available. If those values are unavailable,
confirm Afterburner exposes the sensors in **Settings → Monitoring** and check the matching rules in
`collector\telemetry-mappings.json`. If the game is missing from this output, check its RTSS application profile. If it
appears here but not on the Games page, check game-detection rules below and the collector log at
`%LOCALAPPDATA%\PhoneBoxGamesTab\collector.log`.

To remove the integration, run `.\install.ps1 -Uninstall`. This removes the scheduled task, Games page, and rule; it
keeps the collector files, play history, and settings backups. History and backups are in
`%LOCALAPPDATA%\PhoneBoxGamesTab\`.

## Choosing what counts as a game

Every second the collector looks at the window in front. That program becomes the game when it draws at least
5 frames per second and the first matching rule says yes:

1. `ignore.txt`: never a game, unless the same executable is also in `include.txt`.
2. `include.txt`: always a game (takes precedence over `ignore.txt`).
3. Microsoft Store / Xbox apps: only if the Store catalog lists them as a game (so WhatsApp, Netflix and similar apps
   are left out).
4. Usual game folders on any drive: `steamapps\common`, `Epic Games`, `XboxGames`, `GOG Games`,
   `Ubisoft Game Launcher\games`, `EA Games`, `Riot Games`, `Games`.
5. `folders.txt`: any program inside your own game folders (for example `D:\Games`).
6. Fullscreen: a window that covers its whole monitor.

Browsers, Discord, Teams, Wallpaper Engine, game launchers and similar programs are ignored by a built-in list.
One entry per line, `#` starts a comment, `.exe` is optional. The lists are read when the collector starts, so restart
it after editing:

```powershell
Stop-ScheduledTask 'PhoneBox Games Tab'; Start-ScheduledTask 'PhoneBox Games Tab'
```

The files are in the project folder, next to `bin\`. The [illustrated guide (PDF, English and Portuguese)](docs/guide.pdf)
explains the lists step by step.

## How it works

```
game ──FPS/frame time──▶ RTSS shared memory ──▶ PhoneBoxGamesTab ──POST /api/push/game (1/s)──▶ PhoneBox agent ──▶ phone
MSI Afterburner ──hardware sensors──▶ MAHM shared memory ──▶ /api/push/afterburner ─┐
Bundled LHM library ──hardware sensors──────────────────────▶ /api/push/lhm ─────────┴──▶ source selector
                                                            └──POST /api/push/playing (ttl 15 s)──▶ rule: open the Games tab
```

- `collector/`: the collector (C#, .NET 10). It reads `RTSSSharedMemoryV2`, `MAHMSharedMemory`, and
  LibreHardwareMonitorLib. `telemetry-mappings.json` contains their editable source layouts and sensor-name rules.
  RTSS supplies per-process FPS/frame time; available 1% / 0.1% lows come from Afterburner.
- `widget/games-widget-modern.html`: the modern Custom HTML widget. Its hardware-source selector chooses the Afterburner
  or LHM collector push; RTSS game/FPS data is independent. PhoneBox's `state.pc` supplies drive-capacity and RAM context.
- History (sessions of 1 minute or more) stays on your PC, in `%LOCALAPPDATA%\PhoneBoxGamesTab\history.json`.

Command-line options for `PhoneBoxGamesTab.dll`: `dotnet .\bin\PhoneBoxGamesTab.dll --port <n>`,
`--console` (prints the state every second), `--test` (prints RTSS-reported FPS by process and both hardware readers
for 5 seconds), and `--force <exe>` (treats that program as the game).

## Privacy

Everything runs on your PC and talks only to the PhoneBox agent on `127.0.0.1`, except:

- **Microsoft Store catalog** (`displaycatalog.mp.microsoft.com`): for Store / Xbox apps, the collector sends the app's
  package name (for example `Publisher.Game_abc123`) and your Windows display language and region (for example
  `market=BR&languages=pt-br`) to learn whether it is a game and to get its name and art in your language.
- **Steam store** (`store.steampowered.com`): for Steam games, the collector sends the game's Steam app ID to get the
  address of its cover image.
- **Cover images** are loaded by the phone from Steam's and Microsoft's image servers. A Steam cover's URL contains the
  game's Steam app ID, so Steam's image server can tell which game it is.

No account, key or file from your PC is sent anywhere. The requests above do show these servers which game you are
playing and your Windows language and region.

## Troubleshooting

| Problem | What to do |
|---|---|
| Game not detected | Add its folder to `folders.txt` or its `.exe` to `include.txt`; keep the game window in front. |
| An app shows up as a game | Add its `.exe` to `ignore.txt` (its old sessions leave the history on the next start). |
| "FPS unavailable" | Start RTSS, then run `dotnet .\bin\PhoneBoxGamesTab.dll --test` to check RTSS frame data. For missing hardware readings, select the other source or enable the relevant Afterburner sensor. |
| Nothing updates | Check that the task **PhoneBox Games Tab** is running and read `%LOCALAPPDATA%\PhoneBoxGamesTab\collector.log`. |
| Which programs report FPS? | `dotnet .\bin\PhoneBoxGamesTab.dll --test` |

Known limits: Steam writes its total hours when a game closes, so during a session the tab adds the current session on
top. The FPS shown is the rate at which the game presents frames (like PresentMon's "FPS"), not what a variable-refresh
monitor ends up displaying.

## Acknowledgements

Thanks to [Ersin Koc](https://github.com/ersinkoc), creator of [PhoneBox](https://github.com/ersinkoc/phonebox).
This community add-on builds on PhoneBox's app, local API, and Custom HTML widget; it is independent and is not
affiliated with or endorsed by the PhoneBox project.

## License

[MIT](LICENSE).
