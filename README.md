# clearlyFPS

A lightweight Windows frame rate recorder with an optional overlay and detailed performance reports.

**[Download clearlyFPS.exe for Windows x64](https://github.com/izikb/clearlyFPS/releases/download/v2.5.0/clearlyFPS.exe)** · [Latest release notes](https://github.com/izikb/clearlyFPS/releases/latest)

Download the EXE and run it. No installer is required. The DLL and manifest are for the built-in updater.

## Record a benchmark

1. Open clearlyFPS and switch to your game. The overlay appears automatically for detected games. Use **F7** to toggle it.
2. Press **F8** to start a full session. Press **F8** again to finish without closing the game. For a fixed duration, select **Timed test** before starting.
3. Open **Detailed frame rate data** to review FPS, frame times, 1% and 0.1% lows, and game and system utilization. Draw ranges appear when compatible draw data is available.
4. Copy the report or save it as a 4,200 × 2,400 PNG. To import a recording later, keep `frames.csv`, `summary.txt` and `usage.csv` together.

## Updates

Choose **Ask first** or **Enable auto-update** on first launch. You can change this anytime using **Auto-update** on the dashboard. Both modes check GitHub for releases. In **Ask first** mode, the app downloads a new version only after you approve it.

Verified updates take effect on the next launch. To restart, select **Exit clearlyFPS** from the tray and reopen the EXE. Closing the window sends the app to the tray.

## Credits

clearlyFPS uses [Intel PresentMon](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.1) for frame timing. Its license is included with the bundled capture engine.
