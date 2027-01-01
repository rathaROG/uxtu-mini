# Game overlay internals

See the [user guide](../README.md#game-overlay) for defaults, slider ranges and controls. The overlay is a separate, click-through WPF window. Mini can show it even when the CPU adapter offers monitoring only. No component needs to inject into a game.

## Follow an edit

[MainWindow](../src/Mini.App/MainWindow.xaml.cs) owns an [OverlayController](../src/Mini.App/Overlay/OverlayController.cs) for the lifetime of the app. It creates the [editor](../src/Mini.App/Overlay/OverlayEditor.xaml) once. Both the title bar and the **Monitoring only** link open the same editor without changing overlay visibility. Navigating away or closing to the tray leaves the controller running.

1. The [editor handlers](../src/Mini.App/Overlay/OverlayEditor.xaml.cs) update an immutable [OverlayOptions](../src/Mini.App/Overlay/OverlayOptions.cs) record. `SetOptions` normalizes it and ignores identical values. `SettingsChanged` synchronizes the editor and saves [preferences](../src/Mini.App/Platform/Storage.cs). `Changed` refreshes live state such as visibility, errors and the CPU temperature on the main page.
2. Keep the numeric `Corner` values and `Metric` bit assignments stable. Existing JSON stores those numbers. **Bottom center** is `5` even though the editor places it between the two bottom corners. An explicit `OpacityPercent` survives an upgrade, including the former 50% default. Missing values use 70%. Normalization clamps values, removes unknown reading bits, restores the compact set for an empty selection and resets an invalid or duplicate shortcut pair to the defaults.
3. **Readings** precedes **Display**. Edits take effect immediately. **Reset readings** replaces the saved mask with `Metric.Default`. **Reset display and position** resets only the six-way position and the five sliders. Neither action resets the GPU source.

## Visibility and capture

| State | Behavior |
| --- | --- |
| `Enabled` | Persisted master. Switching it on shows the HUD now. Switching it off clears live visibility, closes shortcut capture, releases registered hotkeys and disables the editor. |
| `ShowOnStartup` | Persisted visibility preference, used with `Enabled` at application startup. Independent of the scheduled Windows task. |
| `IsVisible` | The visibility shortcut, tray command and **Show overlay** all call `Toggle()`. Hiding ends compact view and releases frame capture. |
| `IsCompactView` | Temporary override. `DisplayOptions` uses the four default readings while `Options` keeps the user's selection. Changing the selection, disabling shortcuts, hiding or exiting restores the saved view. Display edits apply to both views. |
| `GlobalShortcuts` | Persisted preference. [Shortcuts](../src/Mini.App/Overlay/Shortcuts.cs) registers the visibility key when shortcuts are enabled. The existing `ContentsShortcut` binding toggles compact view only while the HUD is visible and the two sets differ. Recording releases both keys temporarily. |
| `IsSample` | The visible overlay uses labeled examples only while the visible editor in Mini's main window has foreground focus. Closing the page, minimizing or switching windows resumes live readings. |

The editor reports visibility changes and the controller checks activation and the foreground window handle. Entering or leaving sample mode forces a redraw even with a long refresh interval. The HUD rebuilds its strip and graphs on each transition. Sample values use `SensorData.Demo` and example frame timings. They never feed Home, frame history or saved preferences. The **SAMPLE** label is part of the strip even for a names-only selection.

`LiveReadings` drives monitoring from the effective view. The controller requests frames only when the HUD is showing live data and at least one frame metric is selected. The main window still requests CPU temperature while visible. Home shows this live reading beside **Now** and keeps the sensor source in the tooltip and accessible name. The editor’s sample readings never replace it. With both hidden, the controller stops its timer and releases sensor demand. Minimizing the main window alone never minimizes the HUD.

## Where the numbers come from

- [SensorMonitor](../src/Mini.App/Overlay/SensorMonitor.cs) uses a worker with LibreHardwareMonitor. It requests groups on demand, skips a poll if [HardwareAccess.Gate](../src/Mini.Core/HardwareAccess.cs) is busy and releases it before returning to the UI. Never wait for the UI thread while holding that gate. Normal polls are spaced at least one second apart. An error slows retries, and data older than three seconds or from a superseded selection is discarded.
- CPU temperature preference is Tctl, then package, then hottest available core. An eligible [Intel package reader](hardware.md#voltage-and-sensors) can supply a missing value. The CPU name comes from Mini’s display name. GPU discovery also enables the library’s CPU group to find Intel integrated graphics.
- The GPU source is the highest reported GPU Core or D3D 3D load among eligible adapters. [DedicatedGpu](../src/Mini.App/Overlay/DedicatedGpu.cs) recognizes NVIDIA, the discrete Intel identifier and AMD hardware positively identified by ADL as non-integrated. Unknown adapters are excluded in dedicated mode. A source change clears the power graph. Machine GPU load is independent of the foreground process used for frame statistics.
- CPU clock averages positive core clock readings. RAM and VRAM show used and total capacity when both are available. Windows supplies battery percentage, charging state and estimated time left. The overlay marks charging with a plus sign and displays battery power as a magnitude when a sensor reports it.
- [FrameMonitor](../src/Mini.App/Overlay/FrameMonitor.cs) uses Event Tracing for Windows (ETW). It filters presents by the foreground PID, excludes Mini and drops events predating a focus switch. DXGI and D3D9 provide API names. A kernel fallback can provide frame events with no API label. The worker exclusively holds `frames.owner` while capturing. Startup recovery and [setup cleanup](../packaging/Maintenance/MiniFrames.cs) use that marker to identify the specific Mini trace.
- [FrameHistory](../src/Mini.App/Overlay/FrameHistory.cs) selects the busiest swap chain over the last 500 ms of samples. FPS is 1,000 divided by mean recent frame time in milliseconds. Each low FPS estimate uses the mean of the slowest corresponding fraction of intervals, rounded up to at least one interval. The 1% window covers up to five seconds and 0.1% covers up to 30. A reusable priority queue selects the slowest intervals. A gap over 1.5 seconds makes the data stale.
- **Frame graph** uses up to 60 one-second buckets of present timestamps on the primary swap chain. Each point is the longest frame in milliseconds in that second, including the current partial second. A frame spanning a whole intervening second also supplies that point. Each redraw replaces the graph from the snapshot so slow redraws preserve spikes and fast redraws do not duplicate them. Retention depends on the selected readings, capped at 65,536 presents across all swap chains. Longer windows fill as data arrives.
- CPU and GPU power graphs keep up to 60 samples and add at most one per second on display updates. Missing data clears a graph. The selected [color palette](../src/Mini.App/App.xaml.cs) supplies `OverlayAccentBrush` for FPS, the sample label and graph lines.

## Sizing and placement

[OverlayHud](../src/Mini.App/Overlay/OverlayHud.cs) applies opacity to its background brush only. Labels, numbers and graph lines stay opaque. Windows high contrast uses the system text and window colors with an opaque background. Adjacent numeric CPU, GPU and battery readings share one label and divider per group. The strip wraps whole groups onto centered rows. If a group is wider than a row, it splits between values and repeats the label. Names sit below the strip and can be shortened with an ellipsis.

`PlacementArea` uses full monitor bounds when the foreground client area covers that monitor. Client coordinates exclude resize borders and are mapped to screen pixels. Ordinary windows, the desktop and failed lookups use the work area. `FitToDisplay` computes the requested width from the full monitor width in physical pixels, caps it to the selected area less 16 px on each side, then accounts for DPI and user scale. A down-only `Viewbox` handles a single oversized item or too many rows.

`Coordinates` uses the same area, including negative origins on secondary monitors. Edge margin affects only the top or bottom gap. Side positions use a 16 px inset when space allows. Both center positions use the horizontal midpoint. Clamping does not rewrite preferences.

[OverlayOrder](../src/Mini.App/Overlay/OverlayOrder.cs) repositions without activating the window. It responds to visibility, foreground, bounds, display and DPI changes, retries after 750 ms, then periodically checks for a game above the HUD. Placement checks are independent of slow display refresh rates. Exclusive fullscreen can still hide a desktop window.

## Change and verify

- For a reading, update the metric bit and group mask, editor label and accessible name, data source, and HUD rendering. Keep at least one reading selected. Update the count and three-column layout checks in [Mini.UiTests](../tests/Mini.UiTests/Program.cs).
- For a display preference, cover the default, normalization, editor synchronization, reset, persistence and actual layout. For visibility or monitoring changes, see [master switch](../tests/Mini.UiTests/OverlayMasterCases.cs), [window order](../tests/Mini.UiTests/OverlayOrderCases.cs), [GPU classification](../tests/Mini.UiTests/DedicatedGpuCases.cs), [GPU selection](../tests/Mini.UiTests/GpuReadingsCases.cs) and [ETW ownership](../tests/Mini.UiTests/FrameOwnerCases.cs).
- [Overlay modes](../tests/Mini.UiTests/OverlayModeCases.cs) covers temporary views, shortcut eligibility and sample transitions. [HUD rendering](../tests/Mini.UiTests/OverlayHudCases.cs) covers contrast changes, device grouping, graph redraws and fullscreen geometry. [Frame timing](../tests/Mini.UiTests/FrameTimingCases.cs) covers peaks, slow refresh, high frame rates, low FPS windows and stale data.
- Run the [offline suites](build.md#start-with-the-local-suites). Compare `overlay-readings.png` with `overlay-readings-compact.png` and `overlay-readings-on.png`. Check the six positions in `overlay-display-controls-compact.png`, the sample label in `overlay-sample.png` and the grouped strip in `overlay-grouped.png`. Inspect `overlay-width-30.png` and `overlay-width-70.png` for wrapping. Simulated renders do not test real hotkey conflicts, games, driver behavior or capture accuracy.
