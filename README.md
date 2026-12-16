# clearlyFPS

A lightweight Windows frame rate recorder with an optional overlay and detailed performance reports.

**[Download clearlyFPS.exe for Windows x64](https://github.com/izikb/clearlyFPS/releases/latest/download/clearlyFPS.exe)** · [Latest release notes](https://github.com/izikb/clearlyFPS/releases/latest)

Download the portable EXE and run it. The dashboard shows the active version. The DLL and manifest are for the built-in updater.

Starting with 2.7.1, clearlyFPS runs once per user in each Windows session. Opening another updated copy restores the existing dashboard or results window. A duplicate Windows sign-in launch stays quiet. When upgrading, exit any older copies from the tray once.

## Record a benchmark

1. Open clearlyFPS and switch to your game. The overlay appears automatically for detected games. Use **F7** to toggle it.
2. Press **F8** to start a full session. Press **F8** again to finish without closing the game. For a fixed duration, select **Timed test** before starting.
3. Open **Detailed frame rate data** to review FPS, frame times, 1% and 0.1% lows, and game and system utilization. Draw ranges appear when compatible draw data is available.
4. Copy the report or save it as a 4,200 × 2,400 PNG. To import a recording later, keep `frames.csv`, `summary.txt`, `usage.csv` and, when present, `focus.csv` together.

Listen for two rising notes when clearlyFPS logs the first valid game frame. The chime works with **F8** and **Start recording** for both timed tests and full sessions. It waits for any countdown and for frame data to arrive. Monitoring alone stays silent. Recording continues even if audio is unavailable.

## Gameplay and full session

When clearlyFPS detects likely menu or idle time, results open in **Estimated gameplay**. Select **Full session** to restore the original graph and statistics. **Gameplay only** switches back. Both the overview and detailed reports export the selected view.

Starting with 2.7.4, clearlyFPS records when the game loses focus. Only the start and end times go into `focus.csv`. Gameplay excludes frame intervals that overlap these spans, including the first frame back if it spans the interruption. The live overlay clears its recent graph when you switch away. Keep the focus file with your capture when sharing a ZIP. Older captures have no focus history.

Starting with 2.7.5, clearlyFPS looks for a matching local Leila log before showing the first overview of a recording with a precise start time. It checks timestamps and frame counts. If there is no unique match, you can still view the recording or import both files together.

Leila counts menu frames too. For matched recordings, clearlyFPS uses draw counts and graphics heap updates alongside frame pacing and CPU or GPU readings to estimate menu time, even when the GPU stays busy. The recording supplies individual frame times for averages and lows. A frame cap alone never triggers filtering.

The filtered timeline joins retained intervals and shows the excluded duration. The gameplay subfolder includes `activity.csv` with the original measured times and exclusion reasons. Short pauses may remain and quiet scenes may be mistaken for menus. If the signals are inconclusive, you get the full session. The original data stays unchanged.

## CPU and GPU readings

The overlay shows system CPU usage and GPU activity on the adapter used by the game. The detailed report separates game and system readings. Game CPU represents the process's share of total logical CPU capacity.

When Windows reports zero 3D activity across the adapter, clearlyFPS checks the matching AMD device. If the driver reports substantially higher graphics activity, the overlay and **Adapter GPU** use the driver reading. **Game GPU** stays blank for these samples because the driver measures the whole GPU. The optional AdapterSource column in usage.csv identifies the source.

With a matching Leila log, reports can show **Queue busy** when game GPU measurements are unavailable or consistently implausible. This estimates how often Leila had graphics or compute work queued. Historical hardware utilization cannot be recovered from queue times. Reprocessing can change which intervals qualify as estimated gameplay. **Full session** keeps every recorded frame.

## Updates

Choose **Ask first** or **Enable auto-update** on first launch. You can change this anytime using **Auto-update** on the dashboard. Both modes check GitHub for releases. In **Ask first** mode, the app downloads a new version only after you approve it.

Verified updates take effect on the next launch. To restart, select **Exit clearlyFPS** from the tray and reopen the EXE. Closing the window sends the app to the tray.

### Recovery for 2.5.0 and 2.6.0

If **Check for updates** fails on an older starter, exit clearlyFPS from the tray. Replace the old EXE with the [2.6.1 starter](https://github.com/izikb/clearlyFPS/releases/download/v2.6.1/clearlyFPS.exe) and reopen it. Your settings and recordings stay in your Windows profile.

To keep the original starter, save [clearlyFPS.exe.config](https://github.com/izikb/clearlyFPS/releases/download/v2.6.1/clearlyFPS.exe.config) beside clearlyFPS.exe. Keep the filename exact. This enables Windows TLS defaults for that app only. Reopen clearlyFPS, choose **Check for updates** from the tray, approve if prompted and exit and reopen once more. The configuration file is optional for the 2.6.1 starter.

## Credits

clearlyFPS uses [Intel PresentMon](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.1) for frame timing. Its license is included with the bundled capture engine.

## Developer diagnostics

With setup or results focused, press **Ctrl + Shift + F10** to analyze a completed Leila session. See [Leila diagnostics](LEILA-DIAGNOSTICS.md) for log matching, shader coverage and exports. The shortcut runs locally after capture.

## Contributing

Fork this repository, create a branch and open a pull request against `main`. Describe how to reproduce the issue and the tests you ran. Use synthetic fixtures or sanitized excerpts for log parsing changes. Leave out personal captures, machine paths, private keys and build output.

## Source and tests

The source package includes the [official Intel PresentMon console](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.1) and its license in vendor. Build with a Windows .NET SDK (tested with 8.0.428), the system .NET Framework 4.8 assemblies and Windows SDK metadata (tested with 10.0.26100.0). The SDK is only required to compile the source.

```powershell
.\build.ps1 -Tests
.\clearlyFPSCheck.exe
.\clearlyFPSCheck.exe --imports
.\clearlyFPSCheck.exe --gameplay
.\clearlyFPSCheck.exe --focus
.\clearlyFPSCheck.exe --instance
.\clearlyFPSCheck.exe --chime
.\clearlyFPSCheck.exe --usage
.\clearlyFPSCheck.exe --shaders
.\clearlyFPSCheck.exe --integration
```

Add the optional `-Icon` switch to the build command to regenerate the bundled icon. Startup tests use an in-memory entry and leave Windows startup unchanged. The optional integration check uses a small Direct3D 11 test window. It supplies the real test window handle as the foreground window so it can check the detection path without taking keyboard focus. It checks a fresh profile with no manual hotkey, a non-presenting Direct3D window, automatic learning, focus loss and return. It covers learning and forgetting a game, ending sessions by tray command and hotkey, reusing the overlay trace, timing, results export and game-exit cleanup. Test logs are written under tests\out.

Run `.\clearlyFPSCheck.exe --desktop` separately to check desktop compositing. This test briefly opens a visible window against a striped background, checks the status area against a sharp background color transition, compares the pixels outside all four corners with the original backdrop, checks how the two themes respond to color changes, moves the window and restores it from the tray. It saves images of the test window area in `tests\out`. Keep that area unobstructed for this test.

To test the live update feed explicitly, run .\clearlyFPSCheck.exe --feed 2.7.5.0 with the current four-part release version. This downloads and verifies the release assets without installing or launching them.
