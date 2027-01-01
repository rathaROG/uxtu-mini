# Build, test and package UXTU Mini

Run the commands below from the Mini repository root in 64-bit PowerShell 5.1 or later on Windows x64. The normal development loop needs no elevation, installed Mini, PawnIO or second repository. Use the test executables for previews. Launching the application itself enters the real startup path.

## Start with the local suites

Use the x64 .NET 10 SDK and Windows Desktop Runtime. [global.json](../global.json) requests a stable SDK from 10.0.100 through the latest installed 10.0 feature band. The WPF projects and [launcher](../src/Mini.Launcher/Mini.Launcher.csproj) target `net10.0-windows10.0.22621.0` and set `SupportedOSPlatformVersion` to Windows build 17763. The maintenance tests use Windows' .NET Framework compiler at `%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`.

```powershell
dotnet --version
dotnet --list-runtimes
.\Build.ps1 -SkipUpstream -ArtifactsDirectory artifacts\checks
```

[Build.ps1](../Build.ps1) restores [UxtuMini.slnx](../UxtuMini.slnx) in locked mode, builds Release and runs the following checks. Restore can contact NuGet. `-SkipUpstream` skips only the optional source comparison. No package is produced by this command.

| Check | What to inspect |
| --- | --- |
| [Application dependencies](../tests/packaging/Test-MiniDependencies.ps1) | Checks both execution levels and the four managed TraceEvent assemblies in Release output and each publish directory. Rejects embedded PDB paths in Mini’s three assemblies and unwanted DLLs in the output or runtime dependency manifest. |
| [Start launcher](../tests/Mini.UiTests/LauncherCases.cs) | Runs in `Mini.UiTests`. Tests the launch target, cancellation, event permissions, duplicate logon, restoring an offscreen WPF window, and reopening during normal exit or installer maintenance. The suite also reads the process taskbar ID back from Windows. The tests use isolated event names and intercept new process requests. |
| [Mini.Tests](../tests/Mini.Tests/Program.cs) | Simulated Intel registers, AMD firmware, CPU identification and write sessions. The generated `cpu-support-<version>.csv` lists software candidates. See [interpreting hardware results](hardware-results.md). |
| [Mini.UiTests](../tests/Mini.UiTests/Program.cs) | WPF layout, simulated platform state, saved values, [Apply at sign-in](state.md#apply-at-sign-in), periodic reapply, reset, upgrade, shortcuts, frame timing and [overlay layout](overlay.md#change-and-verify). Inspect the output PNGs, including `home-edit-compact.png`, `home-split-compact.png`, `lunar-lake-signin-compact.png`, `pawnio-missing-compact.png`, `settings-summary-460.png`, `settings-expanded-460.png`, `reapply-options-on-460.png`, `reapply-options-paused-460.png`, `overlay-grouped.png`, `overlay-sample.png` and `overlay-display-controls-compact.png`. |
| [Maintenance fixtures](../tests/packaging/MaintenanceTests.cs) | [Build-Maintenance.ps1](../packaging/Build-Maintenance.ps1) compiles the helper sources with a test entry point in `packaging\obj\maintenance-tests`. Tests use temporary directories, substitute tasks and child processes they create. |
| [ZIP shortcuts](../tests/packaging/Test-ZipShortcut.ps1) | Exercises shortcut creation, upgrade and removal in a temporary folder with inert targets. Reads the saved taskbar ID through the Windows Shell and checks that custom links survive. |

For window sizing, compare `home-ready-compact.png` (460 × 680) with `home-window-560.png` (460 × 560). Check `reapply-options-minimum-top.png` and `reapply-options-minimum-bottom.png` for a fixed footer while scrolling. Inspect `overlay-window-560.png`, `settings-window-680.png` and `settings-expanded-576.png` for the minimum height, default height and wider layout respectively.

The [window placement tests](../tests/Mini.UiTests/WindowSizeCases.cs) use transparent WPF windows and temporary preferences. They compare the native window bounds with the monitor work area after normal and tray launches, check partial overlap and disconnected displays, and simulate moving to a smaller work area and back. They also click Mini’s title-bar buttons and verify that restoring from maximized or reopening from minimized preserves the normal window bounds without writing preferences.

The tests use console executables and PowerShell scripts. Running `dotnet test` alone misses these checks. A successful run demonstrates simulated behavior. It cannot verify live CPU changes, game compatibility, actual sign-in, UAC prompts or a Windows Installer transaction.

### If the SDK is missing

Run `dotnet --list-sdks` as well as `dotnet --list-runtimes`. A machine can have a .NET 10 Desktop Runtime and still select only a .NET 9 SDK. This workspace has also used a separate SDK under `%TEMP%\UXTU-Mini-Dotnet10`. That directory is temporary and optional. For an existing trusted SDK installation, set the path for the current PowerShell session only. Replace the first line if your SDK is elsewhere.

```powershell
$sdk = Join-Path $env:TEMP 'UXTU-Mini-Dotnet10'
if (!(Test-Path -LiteralPath (Join-Path $sdk 'dotnet.exe'))) { throw 'Set $sdk to your .NET 10 SDK directory.' }
$env:DOTNET_ROOT = $sdk
$env:Path = "$sdk;$env:Path"
dotnet --version
dotnet --list-runtimes
```

Check that the selected SDK is 10.0.x and that this host sees both `Microsoft.NETCore.App` and `Microsoft.WindowsDesktop.App` 10.0.x. This keeps the Mini SDK selection local to the session.

### Focused offline reruns

With dependencies cached, use the local checkout as the only package source during restore. Substitute an existing local NuGet feed for `.` if needed. Run each line separately and stop on failure. After a successful restore, repeat just the build and relevant checks while iterating.

```powershell
dotnet restore UxtuMini.slnx --locked-mode --source . -p:NuGetAudit=false
dotnet build UxtuMini.slnx -c Release --no-restore
$app = dotnet msbuild src/Mini.App/Mini.App.csproj -p:Configuration=Release -getProperty:TargetDir
$launcher = dotnet msbuild src/Mini.Launcher/Mini.Launcher.csproj -p:Configuration=Release -getProperty:TargetDir
.\tests\packaging\Test-MiniDependencies.ps1 -AppDirectory $app -LauncherDirectory $launcher
dotnet run --project tests/Mini.Tests -c Release --no-build
dotnet run --project tests/Mini.UiTests -c Release --no-build -- "$PWD\artifacts\preview"
.\packaging\Build-Maintenance.ps1 -Test -Destination packaging\obj\maintenance-tests
.\tests\packaging\Test-ZipShortcut.ps1
```

To regenerate the catalog separately, append `-- --support-catalog "$PWD\artifacts\preview\cpu-support.csv"` to the `Mini.Tests` line after creating its output directory. With no argument, `Mini.UiTests` runs without saving PNGs. For a lock mismatch, inspect the project files and corresponding `packages.lock.json` before changing dependencies.

### Optional upstream comparison

The default build includes this step between the WPF and maintenance suites. It requires Git and a local checkout containing [UXTU 27.1.0](https://github.com/JamesCJ60/Universal-x86-Tuning-Utility/tree/8069506e77641911105294c5135a6538c5b80095) at commit `8069506e77641911105294c5135a6538c5b80095`. The working branch can point elsewhere. The default sibling path is shown here. To run just the comparison, use the second command instead of the first.

```powershell
.\Build.ps1 -Upstream ..\Universal-x86-Tuning-Utility
.\tests\upstream\Test-UpstreamReference.ps1 -Upstream ..\Universal-x86-Tuning-Utility
```

[The harness](../tests/upstream/Test-UpstreamReference.ps1) reads selected Git blobs at the pinned revision, builds a temporary console project with simulated transports and removes the temporary project afterward. It builds Mini.Core in Release and copies Mini’s `global.json` into the temporary project so the comparison uses .NET 10 even with a newer SDK installed. The `-ReferenceOnly` option runs the upstream baseline alone using the .NET 9 or 10 SDK selected in the temporary directory. Mini-specific support beyond that baseline needs its own local tests.

The harness extracts the CPU decoder and command tables between named declarations. When updating the pin, review those boundaries and the files compiled in full. Keep registry access, live CPU detection and driver calls out of the comparison. Run both modes and check the [hardware results](hardware-results.md#optional-reference-comparison). The original [26.4.0 source attribution](../THIRD-PARTY-NOTICES.md#universal-x86-tuning-utility) describes where Mini started.

## Build packages when requested

The [Release settings](../Directory.Build.props) disable debug symbols in Mini, its core library and its launcher. Publishing can reuse an existing build, so setting these options only during publish can leave a local debug file path inside an assembly. Debug builds still generate symbols.

The WPF projects and launcher disable the unused WinRT projections. The [app project](../src/Mini.App/Mini.App.csproj) also excludes TraceEvent's NuGet build imports that copy native helpers for kernel trace processing and symbol lookup. Mini uses managed TraceEvent sessions with live Windows providers. If a dependency update reintroduces any [excluded DLL](../THIRD-PARTY-NOTICES.md#windows-components), check its purpose and redistribution terms before changing the test. Verify FPS capture in a real game when changing these dependencies.

Choose one command. Both run the local suites first. Use a fresh output directory for each package set because existing same-name files are replaced and other files can remain. The checksum list covers only the packages generated by the selected mode. The default output is `artifacts/`. Relative overrides resolve from the calling PowerShell location. Intermediate `bin` and `obj` directories stay under their projects.

```powershell
.\Build.ps1 -SkipUpstream -InstallerOnly -ArtifactsDirectory artifacts\installer
.\Build.ps1 -SkipUpstream -Package -ArtifactsDirectory artifacts\packages
```

| Flag | Generated packages |
| --- | --- |
| `-InstallerOnly` | `UXTU-Mini-<version>-win-x64.msi`, self-contained |
| `-Package` | The MSI plus `UXTU-Mini-<version>-win-x64.zip` (requires x64 .NET 10 Desktop Runtime) and `UXTU-Mini-<version>-win-x64-self-contained.zip` |

Packaging may restore additional runtime packs and [WiX SDK 5.0.2](../packaging/Mini.Setup.wixproj). Each package set gets `SHA256SUMS-<version>.txt`. Compare the output of `Get-FileHash -Algorithm SHA256` on a package against the corresponding entry. These builds are unsigned. The checksums detect changes relative to a trusted copy.

1. The script publishes into temporary staging under the output directory. It builds `MiniMaintenance.exe`, creates `app-files.json` and runs [Install.ps1](../Install.ps1) with `-VerifyOnly`. This validates the staged app and helper without installing. When producing ZIPs it also reopens each archive and checks entries, hashes and runtime inclusion.
2. WiX builds the MSI from the self-contained payload and exports its embedded cabinet. [Test-MiniMsi.ps1](../tests/packaging/Test-MiniMsi.ps1) checks that setup reads the 64-bit Windows build number for its 17763 minimum and allows maintenance of an existing installation. It also checks version, upgrade rules, dialogs, custom actions, Start shortcut and x64 file layout, then compares extracted files and the helper against staging. The build cleans up its staging folders. It never runs the MSI.
3. Both formats ship [USER-GUIDE.md](../USER-GUIDE.md) as `README.md` alongside the license, third-party notices and `licenses/`. The [repository overview](../README.md) and its `docs/` links and screenshots stay in source. MSI embeds its helper and installs no PowerShell scripts. For a developer ZIP, keep its extracted scripts and helper together. Running `.\Install.ps1 -VerifyOnly` there checks the extracted payload. Installation and removal are separate elevated operations.

## Maintain upgrade and cleanup behavior

- [Mini.Setup.wxs](../packaging/Mini.Setup.wxs) installs per machine under `%ProgramFiles%\UXTU Mini`. It allows same-version replacement, blocks downgrades and recognizes the separate private MSI family through 0.4.0. Keep both upgrade identities and their tests intact. The UI defaults to **Upgrade** when it detects an existing installation or data. **Clean install** requires confirmation. Unattended cleanup uses `MINICLEAN=1`.
- Both MSI and ZIP setup target the [Start launcher](state.md#opening-mini), a .NET 10 win-x64 executable installed beside `UXTU Mini.exe`. The build publishes both executables separately, checks that their shared runtime files match and includes only one copy. ZIP upgrades can retarget a verified, unmodified shortcut from the previous installation. They preserve customized shortcuts. The sign-in task continues to target the app directly.
- [MiniProcess](../packaging/Maintenance/MiniProcess.cs) checks the executable path and signals Mini to exit, including a tray instance. Forced termination is limited to that verified process handle and waits for the CPU writer mutex. A timeout acquiring it fails maintenance.
- [ZipUpgrade](../packaging/Maintenance/ZipUpgrade.cs) handles migration from a recognized `.uxtu-mini-install.json` inventory. It parks the previous directory as `UXTU Mini.previous-zip` for rollback. Finalization preserves modified or unrelated files under `UXTU Mini.saved-<guid>`. Use the MSI for MSI upgrades. ZIP setup has separate `-Upgrade` and `-CleanInstall` flags and a matching [Uninstall.ps1](../Uninstall.ps1).
- Ordinary upgrades preserve data. Standalone uninstall and explicit clean install remove matching [sign-in tasks](../packaging/Maintenance/MiniTasks.cs) and [known Mini files](../packaging/Maintenance/MiniData.cs) across local profiles on fixed drives. The helper avoids reparse points, preserves unrelated files and retains an anonymous restart guard when needed. It leaves PawnIO and BIOS settings alone. For helper failures, check **Event Viewer → Windows Logs → Application → UXTU Mini Setup**, event **1001**, under **Details → EventData**. Check installed state before retrying since cleanup may fail after replacement.

### Check the Start shortcut on Windows

1. After a fresh install and again after upgrading an older build, verify that the installed Start shortcut targets `MiniLauncher.exe` without arguments and has `System.AppUserModel.ID` set to `UXTUMini.Desktop`. For MSI installs, confirm the link has no [advertised product target](https://learn.microsoft.com/en-us/windows/win32/api/msi/nf-msi-msigetshortcuttargetw) and uses the launcher's icon. For ZIP upgrades, also check that a customized shortcut survives unchanged.
2. With Mini fully exited and UAC prompts enabled, launch from Start. Check that the prompt comes to the foreground. Cancel it and confirm Mini stays closed. Try again, approve the prompt and check that one app runs and the launcher exits.
3. Move and resize Mini. Click **Maximize**, then **Restore**. Click **Minimize**, then reopen from Start. Check that both actions return Mini to the same size and position. Reopen from Start with Mini visible and hidden in the tray as well. Each time, confirm the same window returns without another prompt or a second app process. With sign-in startup enabled, verify that opening from Start after sign-in preserves the existing session and does not repeat the sign-in action.
4. Pin Mini from Start. Verify that only one taskbar icon appears and the pin restores Mini from the tray without elevation. Leave the pin in place and upgrade to a second MSI with a different `ProductCode`. Both installers should use `DISABLEADVTSHORTCUTS=1`. Check the original pin's icon, cold launch and tray restore again. Repeat with a pin created from the open window. A pin created by an older advertised shortcut may need one replacement from Start.
5. With monitoring active, move Mini away from the center and resize it. Choose **Exit Mini** and immediately reopen from Start. Approve the new prompt. Check that a single new instance opens at the chosen size and position after the old one exits and no sign-in action runs.
6. Move Mini to a smaller monitor at a different scale and back. Check that the preferred size returns. Exit near the bottom-right corner, then reduce the resolution or disconnect the second monitor. Relaunch and check that all four window edges are inside the work area.

## Prepare a GitHub release

1. **Check the source.** For an approved version change, synchronize [Directory.Build.props](../Directory.Build.props), the four-part [app manifest](../src/Mini.App/app.manifest), [user guide](../USER-GUIDE.md) including the checksum example, and [third-party notices](../THIRD-PARTY-NOTICES.md). Preserve historical [sign-in approval ranges](../src/Mini.App/Platform/SignInPlan.cs). Compare dependency and runtime versions with the notices.
2. **Build from the reviewed commit.** Start with a clean checkout. Record `git rev-parse HEAD`. With the upstream checkout available, run `.\Build.ps1 -InstallerOnly -ArtifactsDirectory artifacts\release` in a fresh output directory. Review the suite results and the extracted MSI file checks. WiX may warn about same-version replacement because the installer deliberately supports it.
3. **Check the candidate on Windows.** Try installation and upgrade, [check the Start shortcut](#check-the-start-shortcut-on-windows), verify saved settings and confirm that the overlay shows live FPS in a game after leaving its sample preview. Check GPU selection, idle load and missing readings. Record which devices and scenarios were actually tested. Keep test logs and local file paths out of release assets.
4. **Review the draft.** Match the tag, target commit, installer filename, release notes and source links to the build. Attach the MSI and its `SHA256SUMS-<version>.txt` together. If the commit changes, rebuild and replace both files. Verify uploaded hashes against the local copies and ensure users can reach the corresponding source and build instructions. Review the license and notices with the final payload before publishing.
