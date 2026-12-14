# clearlyFPS

A lightweight Windows frame rate recorder with an optional overlay and detailed performance reports.

**[Download clearlyFPS.exe for Windows x64](https://github.com/izikb/clearlyFPS/releases/download/v2.5.0/clearlyFPS.exe)** · [Latest release notes](https://github.com/izikb/clearlyFPS/releases/latest)

The portable EXE starts at 2.5.0. Choose **Check for updates** from the tray, approve the update if prompted, then use **Exit clearlyFPS** and reopen the same EXE. The dashboard shows the active version. The DLL and manifest are for the built-in updater.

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
.\clearlyFPSCheck.exe --shaders
.\clearlyFPSCheck.exe --integration
```

Add the optional `-Icon` switch to the build command to regenerate the bundled icon. Startup tests use an in-memory entry and leave Windows startup unchanged. The optional integration check uses a small Direct3D 11 test window. It supplies the real test window handle as the foreground window so it can check the detection path without taking keyboard focus. It checks a fresh profile with no manual hotkey, a non-presenting Direct3D window, automatic learning, focus loss and return. It covers learning and forgetting a game, ending sessions by tray command and hotkey, reusing the overlay trace, timing, results export and game-exit cleanup. Test logs are written under tests\out.

Run `.\clearlyFPSCheck.exe --desktop` separately to check desktop compositing. This test briefly opens a visible window against a striped background, checks the status area against a sharp background color transition, compares the pixels outside all four corners with the original backdrop, checks how the two themes respond to color changes, moves the window and restores it from the tray. It saves images of the test window area in `tests\out`. Keep that area unobstructed for this test.
