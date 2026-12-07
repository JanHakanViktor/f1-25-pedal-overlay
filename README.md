# F1 25 Telemetry Overlay

A compact, transparent Windows overlay for **EA SPORTS F1 25**. It displays solid throttle and brake bars alongside a scrolling telemetry graph. An optional steering gauge can be shown to the graph's left or right.

![F1 25 Telemetry Overlay showing the optional steering gauge, telemetry graph, and pedal bars](docs/overlay-demo.png)

The production application is a native C#/.NET 10 WPF application. It uses a self-contained publish, so the installer does not require users to install .NET separately.

## Install on Windows (easy guide)

This is the only section most users need. No coding tools or terminal commands are required.

1. Open this project's **Releases** page on GitHub.
2. Download `F1-25-Telemetry-Overlay-Setup.exe` from the newest release.
3. Open the downloaded file. If Windows asks whether to run it, choose **Open**.
4. If SmartScreen says the publisher is unknown, select **More info**, confirm that the file came from this project's GitHub release, and choose **Run anyway**. Unsigned builds show this warning until the publisher signs the installer.
5. Choose **Install for all users** to use `C:\Program Files` (Windows will ask for administrator permission), or choose **Install for current user** to install without administrator permission.
6. On **Select Destination Location**, choose `C:\Program Files`, your Desktop, or another folder you can write to. The installer automatically creates an `F1 25 Telemetry Overlay` subfolder inside the location you choose, keeping the files together.
7. Leave **Create a desktop shortcut** selected if you want an icon on your desktop, then finish the installer.
8. Double-click **F1 25 Telemetry Overlay** from the desktop or Start menu. The application also places an icon beside the Windows clock.

The installer lets you choose **all users** (the default, which may install under `C:\Program Files`) or **current user** (which does not require administrator permission). It also shows a destination chooser so you can select another writable folder. Installing to `C:\Program Files` triggers the normal Windows administrator prompt. Leave **Create a desktop shortcut** enabled to put the icon on your Desktop; the application files themselves do not need to be stored there. The installer can be removed from **Settings → Apps → Installed apps** and leaves no .NET prerequisite behind.

## Configure telemetry in F1 25

Open **Settings → Telemetry Settings** in F1 25 and use:

- UDP Telemetry: **On**
- UDP Broadcast Mode: **Off** when the game and overlay are on the same PC
- UDP IP Address: **127.0.0.1**
- UDP Port: **20777**
- UDP Send Rate: **60 Hz**
- UDP Format: **2025**

Use borderless or windowed gameplay for reliable always-on-top behavior. True exclusive fullscreen can hide desktop overlays.

If Windows asks for network access, allow the application on **Private networks**. Only the local UDP telemetry stream is used; no telemetry is uploaded.

## Telemetry Hub and tray menu

Right-click any overlay or its icon beside the Windows clock to open the same menu:

- **Telemetry Hub** opens the central settings window.
- **Show/Hide overlays** changes global visibility for the enabled overlays.
- **Lock/Unlock positions** prevents or allows mouse interaction with the enabled overlays.
- **Enable steering** shows or hides the steering gauge.
- **Exit** closes the application completely.

The Telemetry Hub opens on **Overlays**. Enable **Tyre wear** to show the four-circle tyre widget, then expand **Configure** to set each widget's lock, opacity (0.2–1.0), scale (0.5–2.0), and reset position. **Arrange overlays** temporarily unlocks enabled widgets for dragging; choose **Done arranging** to restore each widget's saved lock choice. Disabled widgets remain hidden.

Enable **Tyres & brakes** for a separate four-corner temperature overlay. Front wheels appear above rear wheels; **T** is tyre surface temperature and **B** is brake temperature, both in °C. Each reading has its own colour and subtle tint. The overlay starts disabled and has independent position, scale, opacity, and lock settings. Missing readings, or readings older than 1.5 seconds, show muted `--°` values. Demo mode supplies sample temperatures as well as pedals and wear.

Temperature colours follow the game's cold-to-hot style: blue, green, yellow, orange, red. The current bands are an approximation: tyre surface transitions at 70/100/110/120°C and brakes at 200/800/1000/1200°C. EA's UDP specification supplies temperatures but no HUD colour values or thresholds; exact parity, including compound-specific behaviour, still requires live-game calibration. Tyre inner temperature is parsed separately and is not substituted for surface temperature.

Tyre-wear colours interpolate continuously from green at 0% through yellow at 50% to red at 100%. The circles have a faint fill in that colour, with a stronger arc showing the wear percentage.

The **Connection** page retains the UDP port and live receiver status. **Appearance** retains steering startup/position, graph duration, lock-up sensitivity, and the HSV lock-up colour picker. Exact in-game colour can vary with overlay transparency and the game compositor, so use the colour picker as a calibration aid rather than a pixel-perfect guarantee. **Shortcuts** retains every existing global shortcut capture.

## Session layouts and driving overlays

The hub now includes four compact session widgets alongside the original inputs, tyre wear, and temperature overlays:

- **Lap & sectors:** a live delta against your fastest valid lap in this session, current lap time, sector comparisons, and best time. Negative is faster; invalid laps, pit entry, out laps, and garage status are labelled. Sector 3 shows the live sector comparison when a reference trace is available.
- **Fuel:** the game's fuel surplus/deficit in laps during a race (red when under-fuelled), fuel in the tank, fuel used on the last full lap, and the per-lap TARGET needed to finish. When you are under-fuelled and the last lap used more than the target, it shows how much to SAVE per lap. Practice and qualifying show fuel mass and last-lap usage.
- **ERS:** the current deploy mode (NONE, MEDIUM, HOTLAP, OVERTAKE) as the headline, so it stays visible even while the fuel widget is warning about a deficit. Below it: battery charge against the 4 MJ store, energy USED this lap, and energy GENerated by MGU-K + MGU-H in MJ. EXTRA estimates additional deployable energy, limited by both stored energy and the unused portion of the standard 4 MJ F1 Modern allowance. It is an upper bound, not an efficiency percentage; unknown/non-F1 formulas show no allowance estimate. A brief LAST summary uses the final available sample from the previous lap (approximately ten seconds). Settings saved by earlier versions with the combined Fuel & ERS widget enabled turn both widgets on.
- **Weather & tyres:** the forecast for the current session (now, +5, +10, +15, +30, +45, +60 minutes) with a weather icon and rain chance per slot, the estimated track state, and a tyre call: STAY OUT, BOX THIS LAP, BOX NEXT LAP, or BOX IN N LAPS, with the tyre to fit. See [How the weather and tyre advice works](#how-the-weather-and-tyre-advice-works).

Choose **Automatic by session**, **Practice**, **Qualifying**, or **Race** in **Telemetry Hub → Overlays → Session layouts**, the layout changes immediately. Every layout remembers all seven widgets' visibility, position, scale, opacity, and lock settings. Automatic mode switches when session telemetry changes; it waits while the hub is open or you are arranging widgets. Manual selection stays selected until you choose Automatic again. Unknown sessions retain the current layout; Time Trial uses Practice.

Practice starts from your existing widget settings with lap timing added. Qualifying starts with timing, temperatures, and weather; Race starts with fuel, ERS, weather, and tyre wear. Existing saved layouts gain the weather widget in Qualifying and Race. Customise these freely. Toggles, scale, opacity, positions, appearance, valid connection entries, and shortcuts apply and persist immediately. There is no Save step; Close keeps the changes. Invalid text retains the last valid value and shows an inline hint, without blocking other controls. Shared widgets start in the same positions. **Configure** expands each card's controls; **Arrange overlays** also moves the new widgets, and locked driving widgets pass mouse clicks through to the game.

The best lap is confirmed against the game's session history. A continuous delta needs a full, valid distance/time trace captured while the app is running. If you join mid-session, the best time and sector comparisons can be available before a delta trace; the delta stays `—` until the session-best lap has a usable recorded trace. Missing sections are never extrapolated. New sessions and flashbacks clear incompatible traces. Paused, spectating, and stale readings show placeholders rather than frozen live values. Demo mode labels the new sample displays explicitly.

### How the weather and tyre advice works

F1 25 sends the current weather, track and air temperature, a forecast per session with a rain percentage per slot, whether the forecast is Perfect or Approximate, and every car's tyre compound. It does not send track wetness, so the overlay estimates it:

- **Track wetness** is integrated from the observed weather: rain wets the track over a few minutes (faster in heavy rain or a storm), and it dries more quickly on a hot track under a clear sky than on a cool, overcast one. `TRACK DRY / DAMP / WET / VERY WET (EST)` shows the estimate.
- **The field is a cross-check.** The AI pits for wet-weather tyres around the crossover. If most running cars are on intermediates or wets while it rains (or after you join a wet session), the estimate is raised; once most have gone back to slicks on a dry track, it is lowered. `FIELD 40% INT/WET` shows the share.
- **Tyre choice** follows Pirelli's published crossover guidance: intermediates overtake slicks at roughly 110-112% of a dry lap, and full wets only pay off with standing water (around 118%). In practice that means slicks on a dry or barely damp track, intermediates in light rain and on a drying track, and wets only in sustained heavy rain or a storm.
- **When to stop** comes from simulating the next laps (up to 40) and comparing the time cost of staying out, one stop, and two stops: pit loss (about 22 s, roughly halved under a safety car or VSC), lap-time loss on the wrong tyre, wet tyres overheating and wearing on a drying track, and grip loss as tyre wear passes about 55% and steeply past 75%. Your tyre wear rate is measured from the current set; until then it is estimated from race length. A stop must save at least 2 s to be recommended. The advice is recalculated continuously, so only the next stop is shown, plus a THEN line for a planned second stop (for example back to slicks after a shower).
- **Forecast uncertainty.** The game's rain percentage is a chance, not a promise, and with an Approximate forecast a slot shown as overcast can still bring rain, and rain can arrive earlier or later than shown. The overlay therefore treats overcast slots in an Approximate forecast as a real rain risk and spreads rain risk into neighbouring slots. This added risk is capped below 50%: it is drawn as an **amber outline** and produces an `IF IT RAINS: BOX FOR INTERS ≈ LAP N` contingency, but it never schedules a stop on its own. Rain that is already falling is assumed to continue into the next few minutes. If rain arrives when the forecast a few minutes earlier gave it little chance, the overlay notes `FORECAST MISSED RAIN` and treats cloud as a stronger rain risk for the rest of the session.
- **No pre-emptive wet tyres.** On a dry track it never says BOX THIS LAP for intermediates or wets because of the forecast alone; it waits for the rain, which avoids an expensive stop for rain that does not come.
- **Practice and qualifying** show the tyre for now and when it is expected to change. In qualifying, if rain is coming before the end of the session it says to set your lap early, and if the track is drying it says later runs will be faster.
- A distant stop that is only about tyre wear keeps the headline on the weather call and shows the stop lap, with the game's own pit window, underneath.

The wetness time constants and lap-time losses are estimates calibrated against real-world crossover data and the AI's behaviour; EA does not publish the game's internal wetness model, so the advice has not yet been checked against live F1 25 sessions. `CONF HIGH / MED / LOW` drops when the forecast is Approximate, when a slot in the next 30 minutes is close to a 50/50 call, or after the forecast has missed rain.

These additions support **UDP format 2025, packet version 1**. They do not add the separate 2026 Season Pack packet format. Protocol layouts are based on [EA's F1 25 UDP specification](https://forums.ea.com/t5/s/tghpe58374/attachments/tghpe58374/f1-games-game-info-hub-en/61/4/Data%20Output%20from%20F1%2025%20v3.pdf).

## Default controls

- Drag anywhere on an overlay to position it while it is unlocked, or use **Telemetry Hub → Overlays → Arrange overlays** for a guided session.
- `Ctrl+Shift+O` locks or unlocks their positions.
- `Ctrl+Shift+H` hides or shows them.
- `Ctrl+Shift+D` toggles the built-in demo signal.
- `Ctrl+Shift+S` toggles the steering gauge.
- `Ctrl+Shift+Q` exits the application.

All shortcut keys can be changed in **Telemetry Hub → Shortcuts**.

## Simple troubleshooting

- **The overlays are visible but the bars do not move:** Check every F1 25 telemetry setting above. Press `Ctrl+Shift+D` to confirm the overlays themselves work with the demo signal.
- **The overlays disappear behind the game:** Change F1 25 from exclusive fullscreen to borderless mode.
- **The overlays are hidden and will not reopen:** Find the app icon beside the Windows clock, right-click it, and select **Show overlays**. You may need to select the small **^** arrow first.
- **A shortcut does nothing:** Open **Telemetry Hub → Shortcuts** and choose a combination that is not already used by another application.
- **The installer is blocked:** Unsigned releases can trigger SmartScreen. Verify the download came from this repository before using **More info → Run anyway**. A signed release removes most of this warning.

## Port conflicts

Only one application can receive a loopback UDP port reliably on Windows. If port `20777` is already in use, choose another port in **Telemetry Hub → Connection** and enter that same port in F1 25.

## Build the native application from source

The following instructions are for developers or maintainers. Normal users should use the installer above.

### Build and test

1. Install the **.NET 10 SDK** for Windows x64 from [dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Download and extract this repository.
3. Open the extracted folder in File Explorer. Select the address bar, type `powershell`, and press **Enter**. A PowerShell window opens in the correct folder.
4. Run `dir`. You are in the right place when `F1TelemetryOverlay.slnx` and the `src` folder are listed.
5. Run these commands one at a time:

```powershell
dotnet restore .\src\F1TelemetryOverlay.Wpf\F1TelemetryOverlay.Wpf.csproj
dotnet test .\tests\F1TelemetryOverlay.Core.Tests\F1TelemetryOverlay.Core.Tests.csproj --configuration Release
powershell -ExecutionPolicy Bypass -File .\scripts\publish-native.ps1
```

The self-contained files are written to `artifacts\publish\win-x64`. The published executable is `F1-25-Telemetry-Overlay.exe`.

### Build the installer

The installer is made with Inno Setup 6 and includes the native app, its custom icon and the required runtime files. Install Inno Setup 6 once, for example:

```powershell
winget install --id JRSoftware.InnoSetup --exact --scope user
```

Then run:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build-native-installer.ps1
```

The result is `artifacts\installer\F1-25-Telemetry-Overlay-Setup.exe`. It is a normal selectable per-user/all-users installer with a stable upgrade identity, a destination chooser, an optional desktop shortcut, a Start-menu shortcut and a normal uninstaller. The desktop and Start-menu shortcuts use `assets\app-icon.ico`.

### Build an unsigned local MSIX

The native app targets Windows 11 (minimum build 22000) and can be packed as an unsigned x64 MSIX using the Windows SDK `makeappx.exe` tool. A local development package must be explicit because it uses a development identity and is not a Store upload:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build-native-msix.ps1 -Mode Local -AllowPlaceholderIdentity
```

The result is `artifacts\msix\x64\F1-25-Telemetry-Overlay.msix`. Store mode refuses to build until the exact Partner Center identity values are supplied; it never silently creates a placeholder Store package.

### Build release artifacts together

After installing Inno Setup 6 and the Windows 10 SDK, this command publishes the native app and creates the installer plus an explicit local MSIX:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build-native-release.ps1 -AllowPlaceholderIdentity
```

For a real Store package, provide the exact Partner Center values through the `MSIX_*` environment variables and call `build-native-msix.ps1 -Mode Store`. See [Microsoft Store submission notes](docs/MICROSOFT-STORE.md).

Useful terminal navigation commands:

- `dir` lists files in the current folder.
- `cd "Folder Name"` enters a folder.
- `cd ..` goes back one folder.
- `cd /d "C:\full\path\to\folder"` jumps directly to a folder.

The native C# project is under `src\F1TelemetryOverlay.Core` and `src\F1TelemetryOverlay.Wpf`. The UDP parser and lock-up detector are isolated in the Core project, and the native tests are under `tests\F1TelemetryOverlay.Core.Tests`.
