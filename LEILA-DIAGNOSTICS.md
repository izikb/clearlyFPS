# clearlyFPS 2.6.0 • Leila diagnostics

## Open the report

1. Exit any older copy of clearlyFPS from the tray, then run clearlyFPS.exe.
2. With the setup window focused, press **Ctrl + Shift + F10**. Pick a Leila game log, a preload log or a ZIP containing one session. A clearlyFPS recording is optional.
3. From a results window, the same shortcut uses the original or matched game log when available. If a matching recording cannot be established, select the correct game log manually. A ZIP with multiple candidate sessions should be opened through **Import log** first so frame counts and timestamps can identify the correct member.
4. Use **Events** to page through failures, exclusions, replacement issues and reported pipeline waits. **Copy image** and **Save image** use the current page. **Open logs** opens the generated files.

The shortcut is local to setup and results. It hides the feature from the ordinary interface. Anyone who knows the keys can open it. No global shortcut, log watcher, game injection or change to Leila settings is involved. Recording and saving must finish first. Analysis runs on demand, so wait until the game exits to include final counters and avoid competing with gameplay.

## What to send a developer

The output goes under `%LOCALAPPDATA%\clearlyFPS\Captures\Diagnostics` in a new folder. Check report contents before sharing.

| File | Contents |
| --- | --- |
| diagnostics.png | High-resolution summary at 4,200 × 2,400 pixels and 300 PPI |
| diagnostics.txt | Build, commit, driver, counters, prep timings, progress and preload matching details |
| shaders.csv | Phase, outcome, shader hash or pipeline ID, stage, name or file when available, reason, first UTC timestamp, line and occurrence count |
| preparation.csv | Each logged frame window with end time, count, draws per frame and average preparation time |

The analysis covers the whole game log, even when the clearlyFPS recording covers only part of it. Keep the original file names. An automatic preload match requires a completed progress log, matching pipeline count, consecutive launches and a close finish time. Where present, GPU and build must agree. Treat that match as an inference. The matching preload-*.err.log provides the preload shader events. Select either preload file directly to inspect the phase on its own, including an incomplete run.

## Reading outcomes

- Passed counts observed unique shader IDs that translated successfully or had a replacement applied. The same hash in both records counts once. The dashboard uses the game phase whenever a game log is present. The detailed files separate game and preload.
- Normal Leila releases can omit successful translations. A zero means no such event was observed. Cache hits, misses, usable files and processed pipelines cannot establish a pass count.
- Failed counts unexpected translation and compile failures. Known missing-DXIL summaries stay separate. Grouped failures may overlap individual debug entries. No names are inferred for anonymous group totals.
- Explicit shader skips, refused or skipped replacement files, fallback translations and excluded pipelines are separate outcomes. A replacement can be refused while the original translation succeeds. Pipeline IDs can reference multiple shaders. The Kern 6 AMD glass workaround maps to pixel shader cad3ecfdcdcf2a7d in pipeline/make.rs. That is a source-derived association.
- Timings use Leila's reported frame preparation means weighted by frame count. The 2,500+ draw filter reduces low-draw menu and startup samples but cannot identify gameplay perfectly. The peak is a window mean. Translation worker seconds can exceed wall time. Reported pipeline waits can be sampled and cumulative counters use the last available value.
- In a Leila **diagnostics** build that permits trace output, the developers can set `LEILA_LOG=info,leila_gpu::pipeline=trace` for a dedicated diagnostic run. Check that the game log contains `shader: translated` records with stage and hash. A launcher may override or filter logging. The release logging level can omit these records even with the variable set. Verbose Leila logging can add overhead and should stay off during FPS comparisons. clearlyFPS never enables it automatically.
