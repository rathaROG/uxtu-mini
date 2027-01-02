# Working on UXTU Mini

UXTU Mini is a standalone Windows x64 WPF project. It has two independent CPU controls, voltage and maximum temperature, plus an optional game overlay. Keep the interface compact. Power profiles, fan controls, GPU tuning, per-ratio voltage curves and a general command-line tuner are outside the current scope.

## Start a session

1. Confirm `git rev-parse --show-toplevel` points to `uxtu-mini`. If the shell opens in `Universal-x86-Tuning-Utility`, the Mini checkout may be next door at `..\uxtu-mini`. The full project is an optional read-only reference. It is not a build dependency for standalone checks.
2. Run `git status --short --branch` and `git log -3 --oneline`. Keep existing edits. The working tree and [version property](Directory.Build.props) describe the source. An MSI in `artifacts\` can predate recent changes even if the version matches.
3. Read the [user guide](USER-GUIDE.md) and follow the relevant links below. The repository is self-contained. No proposal, historical review file or earlier conversation is needed.
4. Work locally. Keep version changes, package builds and commits for explicit requests. Do not push. Use simulated tests for verification. Leave the host’s hardware, firmware, drivers, startup tasks and Windows configuration untouched.

## Find the relevant code

| Task | Start here | Read next |
| --- | --- | --- |
| App startup, tray or settings | The [Start launcher](src/Mini.Launcher/Program.cs) reopens Mini or starts the elevated app. [App.xaml.cs](src/Mini.App/App.xaml.cs) handles the single instance, activation, installer exit signal and theme resources. [MainWindow.xaml.cs](src/Mini.App/MainWindow.xaml.cs) owns the window lifecycle. | [Tray](src/Mini.App/Platform/Tray.cs), [preferences](src/Mini.App/Platform/Storage.cs), [state guide](docs/state.md#opening-mini) |
| UI or styles | [MainWindow.xaml](src/Mini.App/MainWindow.xaml) contains Home, Settings and the overlay host. [Home](src/Mini.App/MainWindow.Home.cs) handles availability and window sizing. [Settings](src/Mini.App/MainWindow.Settings.cs) summarizes device details. [FieldView](src/Mini.App/FieldView.xaml) is the common slider and numeric input. | [Styles.xaml](src/Mini.App/Styles.xaml), [Draft](src/Mini.App/Draft.cs), [FieldResult](src/Mini.App/FieldResult.cs) |
| CPU support | [Contracts](src/Mini.Core/Contracts.cs) defines capabilities, requests and outcomes. [SystemInfo](src/Mini.App/Platform/SystemInfo.cs) selects the adapter. | [Intel and AMD rules](docs/hardware.md), [catalog and offline comparisons](docs/hardware-results.md) |
| Apply, saved inputs, sign-in or Reset | [TuningSession](src/Mini.Core/TuningSession.cs) validates requests and brackets writes with the journal. [MainWindow.SignIn](src/Mini.App/MainWindow.SignIn.cs) coordinates **Apply at sign-in** and the countdown. [MainWindow.Repeat](src/Mini.App/MainWindow.Repeat.cs) handles the reminder preference, interval and repeat loop. | [State, failure handling and regression tests](docs/state.md) |
| Monitoring and game overlay | [OverlayController](src/Mini.App/Overlay/OverlayController.cs) coordinates the editor, hotkeys, sensors, frame monitoring and display. | [Overlay internals and tests](docs/overlay.md) |
| Build, setup or upgrade | [Build.ps1](Build.ps1) runs the suites and optionally produces packages. [Mini.Setup.wxs](packaging/Mini.Setup.wxs) defines the MSI. | [Build and maintenance guide](docs/build.md), [dependency notices](THIRD-PARTY-NOTICES.md) |

## Verify a change

From the Mini root in 64-bit PowerShell, check `dotnet --version`. If this shell only finds the .NET 9 SDK, see [selecting the .NET 10 SDK](docs/build.md#if-the-sdk-is-missing). With a stable x64 .NET 10 SDK and the Windows Desktop Runtime, run the standalone checks.

```powershell
.\Build.ps1 -SkipUpstream -ArtifactsDirectory artifacts\checks
```

Restore can access package feeds. For a cached, disconnected build use the [offline commands](docs/build.md#focused-offline-reruns). For CPU changes, run the [pinned comparison](docs/build.md#optional-upstream-comparison) when the reference checkout is available. The suites are executable projects. `dotnet test` alone misses them.

- **UI work** uses the real WPF layout with simulated devices. Open the generated PNGs in the chosen output directory. Check the default size (460 × 680 logical pixels), minimum size (460 × 560), wider layout (576 wide), disabled states and the relevant theme. Useful examples include `home-window-560.png`, `home-edit-compact.png`, `amd-result.png`, `lunar-lake-signin-compact.png`, `pawnio-missing-compact.png`, `settings-summary-460.png`, `reapply-options-paused-460.png` and `overlay-readings-compact.png`.
- **Hardware work** uses fake transports and the generated `cpu-support-<version>.csv`. A catalog entry is a software candidate. Offline checks cannot establish firmware acceptance, undervolt stability or real game behavior. Running `Mini.App`, even from a development folder, can invoke elevated Windows and sensor code. Use `Mini.UiTests` for previews.
- **Before handing off**, check `git diff --check` and `git status --short`. Include relevant untracked documentation or tests in the review. State what ran and what remains unverified. Keep generated files under ignored output folders.

## Behavior to preserve

- An omitted request field means leave that control alone. Zero is explicit. Temperature can work without voltage. Preserve Intel’s exact readback checks and AMD’s distinction between firmware acceptance and verification.
- Manual Apply needs confirmation. A successful edit updates only the selected sign-in values it changed. Never select a control for the user. Temperature and voltage work independently, including after a rejection or change in support. Only the user removes a choice. Preserve active and paused selections through interruptions and upgrades. An uncertain write blocks further writes until a verified new boot.
- **Apply at sign-in** uses the protected choices after a ten-second countdown on the unlocked desktop. Shift, **Skip** or **Exit** cancels automatic tuning for that sign-in. Hiding the reminder preserves the same Shift window. Mini does not judge voltage stability or consult crash history, shutdown records, Windows event logs or the BIOS version to decide whether to tune.
- Keep Windows startup, sign-in approval, starting in the tray and showing the overlay at launch independent. Enabling **Apply at sign-in** can enable Windows startup. Pausing it stops repeats and leaves startup enabled. **Reapply every** defaults to **None**. Only a completed sign-in countdown and a protected interval can start repeats. Temporary problems delay them. Never dispatch pending edits. A saved input, preference, report or startup task alone grants no permission to tune.
- Keep UI controls shared and aligned. Use dynamic theme brushes. The three-column reading groups and display sliders must fit the compact width. Preserve field names, enum values and serialized defaults when evolving preferences.
- Ordinary upgrades preserve state. Clean install and standalone uninstall have distinct cleanup behavior. Neither removes PawnIO. Reset only clears Mini’s CPU state and requests a restart.
- Keep [README.md](README.md) concise. Update [USER-GUIDE.md](USER-GUIDE.md) for user-visible changes and the corresponding source guide for implementation changes. Packages include the user guide as `README.md`. See the [release checklist](docs/build.md#prepare-a-github-release) when preparing a release.
