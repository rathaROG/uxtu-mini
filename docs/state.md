# CPU settings, sign-in and recovery

Use the [user guide](../USER-GUIDE.md) for user steps and the [hardware guide](hardware.md) for CPU support. This guide follows the state a maintainer needs to trace a request.

**Four values can differ.** A draft is an unsent edit. A saved input is a remembered target. A readback is a hardware observation. A sign-in approval grants permission for specific targets and an optional repeat interval. Keep these separate when changing the editor, startup or storage code.

## Where state lives

| Location | Role |
| --- | --- |
| `%LocalAppData%\UXTU Mini\preferences.json` | Per-user window size and position, tray, close, theme, color, [overlay](overlay.md#visibility-and-capture), skip reminder and repeat interval preferences. Mini saves your chosen readings. Compact view and sample values are temporary. Missing, invalid or oversized files fall back to defaults. |
| Task Scheduler `\UXTU Mini - <SID>` | **Start Mini with Windows** reflects the actual task. [StartupTask](../src/Mini.App/Platform/StartupTask.cs) checks the source, user, trigger, principal, executable, working directory and `--startup` argument. It leaves mismatched tasks alone. |
| `%ProgramData%\UXTU Mini\last-dispatch.json` | One machine-wide [SessionJournal](../src/Mini.App/Platform/SessionJournal.cs) entry. Saved inputs and consent require the matching Windows SID and full [CPU identity](../src/Mini.Core/Contracts.cs). A dispatch from another account can replace the record. A same-boot unresolved write blocks all accounts. |
| `HKLM\SOFTWARE\UXTU Mini Session\Token` | [BootMarker](../src/Mini.App/Platform/BootMarker.cs) stores a GUID in a volatile, protected key. It identifies the kernel session across sign-outs and app restarts. |
| `%ProgramData%\UXTU Mini\<SID>\results.json` | [OperationReport](../src/Mini.App/Platform/OperationReport.cs) keeps the latest 64 diagnostic reports. Mini does not load this file for badges or the **Device** section in Settings. |
| `%ProgramData%\UXTU Mini\<SID>\frames.owner` | [FrameMonitor](../src/Mini.App/Overlay/FrameMonitor.cs) tracks ownership of the overlay’s event tracing session. |

[Storage](../src/Mini.App/Platform/Storage.cs) checks the protected directories and writes JSON through a flushed temporary file followed by replacement. A corrupt report history can be moved aside automatically. A malformed journal blocks tuning. Preferences and reports never authorize writes.

[PlatformDiagnostics](../src/Mini.App/Platform/PlatformDiagnostics.cs) reads the BIOS version string, Windows build and PawnIO package version for display and reports. The BIOS version has no role in approval. [PawnStatus](../src/Mini.App/Platform/PawnStatus.cs) separately tests whether Mini can open the driver. [Settings → Device](../src/Mini.App/MainWindow.Settings.cs) shows a summary of the CPU, driver, latest request and warnings. **Show details** expands the latest probe and request with current system metadata. **Copy details** uses the full text in either view. If the clipboard is busy, Mini expands and selects the report for manual copying. **Check again** refreshes capabilities.

## Home and Settings

The [main window](../src/Mini.App/MainWindow.Home.cs) defaults to 460 × 680 logical pixels with a minimum size of 460 × 560. Mini restores `WindowWidth` and `WindowHeight` from [preferences](../src/Mini.App/Platform/Storage.cs) before showing the window, including after a hidden sign-in launch. Missing or out-of-range dimensions use their defaults independently.

Mini saves the dimensions that changed when a manual resize ends. Moving, maximizing, hiding or closing the window leaves the saved size intact. When the work area or display scale changes, Mini fits the preferred size to the new work area and temporarily lowers the minimum if needed. Moving back to a larger display restores the preferred dimensions, including the original height after a width-only resize.

`WindowLeft` and `WindowTop` identify the normal window’s top-left corner in physical desktop pixels. Coordinates can be negative on secondary displays. Mini saves a move and resize together at the end of a drag and checks for other position changes on close.

When creating the native window, Mini [checks the whole saved rectangle](../src/Mini.App/Platform/MonitorBounds.cs) for overlap with a connected monitor. A missing coordinate or no overlap keeps centered startup. On first display, [Mini fits the window](../src/Mini.App/MainWindow.xaml.cs) inside the work area after `Show()` returns. The first visibility event can occur before Windows restores the saved coordinates.

After minimizing or maximizing, Windows can report the restored position while WPF still has the previous dimensions. Mini suspends screen fitting until the window returns to normal and the dispatcher processes the restored size. It then checks the current work area once, including when reopening from the tray.

Switching pages, unlinking cache and expanding sign-in options preserve the current window size. Long pages scroll inside the window. Home keeps its footer visible. **Discard** is visible while edits are pending, including invalid edits. **Reset and restart…** lives under **Settings → CPU settings**.

**Now** is a sensor reading. The [editor](../src/Mini.App/FieldView.xaml) shows **Current** or **Current limit** when the Intel readback differs from the entered value. Failure notes carry the target and available readback. A verified match needs only the badge. AMD notes distinguish last-sent targets from saved values whose current state is unknown.

Home hides unavailable sliders and keeps a short reason under the remaining control. With both unavailable, the recovery panel explains the cause and **Game overlay** opens the editor without enabling it. Failed or uncertain requests, approval controls and safety notices can still be visible in this state.

## From edit to hardware

1. [MainWindow.RefreshAsync](../src/Mini.App/MainWindow.xaml.cs) checks PawnIO, journal state, competing tuners and adapter capabilities. [SystemInfo.Create](../src/Mini.App/Platform/SystemInfo.cs) selects a monitoring-only adapter outside the protected Program Files location.
2. [Draft.Build](../src/Mini.App/Draft.cs) includes only edited fields. A null field means omit it. Zero is an explicit setting. Intel **Link cache** mirrors an edited voltage into both domains. Switching the link alone sends nothing. AMD uses the Core field for all-core Curve Optimizer steps.
3. With no pending edits, `Draft.SavedRequest` can offer a saved temperature and eligible negative offsets. It excludes zero offsets. Intel compares live values including exact offset encoding. AMD lacks target readback, so the app relies on matching journal and in-process sends since wake. Reopening or resuming can offer the saved values again. Both manual paths require confirmation.
4. `SubmitAsync` uses `RunExclusive` to acquire the in-process sensor gate, then the machine mutex `Global\UxtuMini.CpuWriter.v1`. Journal-only operations use `WithJournal` and the same mutex. [SystemInfo.Conflict](../src/Mini.App/Platform/SystemInfo.cs) checks for Ryzen Master on AMD, XTU and ThrottleStop on Intel, and cross-platform tools on both.
5. [TuningSession.ExecuteControls](../src/Mini.Core/TuningSession.cs) validates the requested temperature and voltage separately. Both manual and automatic requests use this path. Before writing, the journal saves a `Pending` entry with the previous saved inputs and active or paused choices intact. Mini checks cancellation before each control.
6. Temperature runs first. AMD’s two limit commands form one control. Intel Core and Cache belong to the voltage control. A known failure in one control leaves the other eligible. An uncertain reply stops dispatch immediately. [FieldResult](../src/Mini.App/FieldResult.cs) summarizes the most severe outcome per row. Reports retain the individual steps.

### How completion changes the journal

| Result | Effect |
| --- | --- |
| No command sent | Failed validation creates no dispatch record. After `Begin`, a confirmed `NotSent` with only optional `Skipped` steps restores the prior entry if present, including the claimed logon. |
| Known outcome | `Complete` merges successful fields into `SavedInputs` and same-boot `LastSent`. Intel requires `Verified` and AMD requires `Accepted`. A partial AMD temperature request never becomes a new saved limit. The previous selected limit remains available. |
| Explicit busy response | Keep the selection for the [next interval](#periodic-reapply). A busy repeat of an already accepted AMD limit can restore the prior record even when the second command was busy. |
| Uncertain write or failed journal completion | `Unknown` or a surviving `Pending` blocks all writes on this boot. The last confirmed choices survive a restart. No pending target becomes a sign-in choice through recovery. |

A successful manual change updates only fields that the user already selected, including an explicit zero and selections that are currently paused. Omitted, failed and unselected fields leave the sign-in choice unchanged. Saving a diagnostic report cannot change the hardware outcome.

### Showing the previous Intel request

After an ordinary exit or an installer upgrade, `RefreshAsync` reads `SessionJournal.PreviousIntelRequestFor` under the writer lock. Only a completed dispatch for the same Windows boot, CPU and account qualifies. The snapshot uses the actual `Request` and `Results`. The merged `SavedInputs` and `LastSent` can include unrelated earlier settings. **Settings → Device** labels the snapshot **Previous request** and omits the build and system metadata that the journal does not store.

`FieldResult.FromPrevious` checks the saved target and fresh readback for each verified field, including the exact encoding for negative offsets. A linked pair needs both requested domains to match. Failed and skipped steps identify their original targets. Editing a field temporarily hides its badge. A new request takes precedence, and wake or Reset clears the view. AMD results stay local to the running instance since wake. Displaying history cannot dispatch a request or change sign-in approval.

## Apply at sign-in

[MainWindow.SignIn](../src/Mini.App/MainWindow.SignIn.cs) manages the [Apply at sign-in switches](../USER-GUIDE.md#apply-at-sign-in). [MainWindow.Repeat](../src/Mini.App/MainWindow.Repeat.cs) handles the reminder preference and **Reapply every** dropdown. [SignInPlan](../src/Mini.App/Platform/SignInPlan.cs) validates the selection against the protected record.

| Action | Consequence |
| --- | --- |
| Enable Windows startup | Registers or enables the task. This alone grants no permission to tune. |
| Turn on **Apply at sign-in** | Enables startup if needed. Revalidates a matching paused selection or waits for a new selection. With neither target selected, the switch returns to off next launch. |
| Change **Voltage offset** (AMD **Curve Optimizer**) or **Temperature limit** | Saves the selection immediately. Removing the last choice removes approval. Adding a target checks the task, driver, relevant tuners and current capabilities. |
| **Show reminder** | `ShowSkipReminder` defaults to true. Turning it off hides the popup and preserves the ten-second window for Shift. |
| **Reapply every** | `ReapplySeconds` accepts **None** (0), 5, 10, 30 or 60 seconds. New and older approvals default to 0. Only the interval in the protected approval can schedule repeats. Changing it revises that approval under the writer lock and preserves the exact targets. |
| Turn off **Apply at sign-in** | Stops repeats and collapses the choices. A **Paused** summary retains the selected targets and interval. Windows startup stays enabled. Turning it back on restores matching choices for the next sign-in. |
| Disable Windows startup | Remove the task first. If removal fails, keep the active or paused selection. |

`SessionJournal.CanReapply` uses successful saved inputs for the matching CPU and user. A failed voltage request cannot disqualify an accepted temperature. A selected zero offset is valid even though **Apply saved** omits zero offsets.

When Intel offset history is missing, Mini can offer exactly reproducible negative readbacks. Importing these requires explicit selection and a fresh matching probe. It stores the offsets without recording a dispatch. Reset prevents reimport of the old offsets.

## Opening Mini

The Start shortcut runs [MiniLauncher.exe](../src/Mini.Launcher/Program.cs) with the caller’s privileges (`asInvoker`). It signals a [show-only event](../src/Mini.App/Platform/WindowActivation.cs) for the [same Windows account and session](../src/Mini.Launcher/WindowInstance.cs), then exits. This can restore a tray window without another elevation prompt. The event carries no arguments or tuning commands.

Both processes set the [same taskbar identity](../src/Mini.Launcher/TaskbarIdentity.cs) before showing any UI. MSI and ZIP setup set `System.AppUserModel.ID` to `UXTUMini.Desktop` on the Start shortcut. The stable [AppUserModelID](https://learn.microsoft.com/en-us/windows/win32/shell/appids) lets Windows associate a running window with its launcher shortcut, including after sign-in.

The [MSI](../packaging/Mini.Setup.wxs) uses [DISABLEADVTSHORTCUTS](https://learn.microsoft.com/en-us/windows/win32/msi/disableadvtshortcuts) to turn its feature shortcut into a regular link at installation time. The link uses `MiniLauncher.exe` and its embedded icon. This avoids depending on a previous MSI product code or its cached icon after an upgrade. Setup leaves existing taskbar pins alone. Users may need to replace a legacy pin once from Start.

Only the process that owns the instance mutex creates the auto-reset event. It ignores pre-existing events and grants the current user permission to signal the new event at medium integrity. The handler dispatches `MainWindow.Open` on the UI thread. The mutex and installer exit signal keep their original permissions. Foreground activation is best effort and restricted to a matching executable path in the current session.

If the event is unavailable, the launcher requests normal Windows elevation for `UXTU Mini.exe` in its own directory. It forwards no arguments. The app still requires an administrator and enforces a single instance. The elevated sign-in task runs `UXTU Mini.exe --startup` directly.

On a normal exit, Mini stops accepting show requests before it shuts down the overlay and releases the device. It keeps the instance mutex until cleanup finishes. A new manual launch can wait for that mutex while the previous window closes. Hiding in the tray keeps the listener active. During installer maintenance, the app keeps the listener and ignores show requests so that opening Start does not interrupt setup.

## One sign-in attempt

1. [App.OnStartup](../src/Mini.App/App.xaml.cs) recognizes only the exact `--startup` argument list. A second manual launch opens the existing window for that user and desktop session. A duplicate startup launch exits quietly. [Tray](../src/Mini.App/Platform/Tray.cs) startup creates a window handle without showing the main window. If tray registration is still unavailable after 15 seconds, Mini waits for pending sign-in work and opens the window so it remains accessible.
2. `RunSignInAsync` calls `SignInPlan.Reserve` under the writer mutex. The [authentication ID](../src/Mini.App/Platform/SignInIdentity.cs) from the Windows token and Mini’s [boot marker](../src/Mini.App/Platform/BootMarker.cs) identify the current sign-in. Mini records this pair before the countdown. With a token ID, a duplicate startup after **Skip** or **Exit** cannot claim the same sign-in again, even in a new process. If that ID is unavailable, Mini still honors the selected values and limits the countdown to once per process.
3. If another process holds the writer mutex or locks the journal, Mini waits outside the mutex and retries the reservation or approval check. For an approved request, Mini waits for the active, unlocked input desktop. Time on the Welcome screen does not count.
4. [SignInCountdown](../src/Mini.App/SignInCountdown.xaml.cs) counts ten seconds from the first rendered prompt. With the reminder off, `WaitForShiftAsync` uses the same clock without creating a window. A locked or secure desktop pauses the clock. Each sample advances it by at most 100 ms so a stall extends the countdown. Another window covering the prompt has no effect. Holding Shift for one second or at expiry, choosing **Skip** or exiting Mini cancels automatic tuning for this sign-in. Hiding the main window in the tray keeps the countdown alive.
5. A reminder preference change applies to the next countdown. A successful interval edit by this window updates the reserved revision and countdown summary without starting a second clock. Before dispatch Mini checks the protected approval, restart guard, driver, desktop and cancellation state. **Exit** cancels unsent work. If a command is already in progress, Mini records the result before closing.

### Periodic reapply

Only the process that completed the sign-in countdown can start [periodic checks](../src/Mini.App/MainWindow.Repeat.cs) using the interval in the protected approval. A temporary conflict or busy response on the initial request can defer work until the first interval. With **None**, there is no retry. A manual launch, saved preferences or a skipped countdown cannot start repeats.

- Each interval runs from the end of the last check. Changing the interval replaces a pending delay without sending a request. **None** stops repeats and keeps the sign-in selection.
- A locked or secure desktop, suspend, a pending Reset dialog, a competing tuner or hardware contention delays a check. Mini resumes after unlock or wake. There is no catch-up burst.
- Check the current approval and driver before a request. On Intel, exclude each target that already matches its readback exactly. AMD lacks readback and resends eligible targets. The repeat path does not poll Task Scheduler or read Windows startup history.
- A file lock or a failed CPU read before dispatch delays a check. The next interval requires a fresh protected approval. Each control validates separately, so a failed voltage read leaves the temperature limit eligible. A missing or revoked approval never permits a retry from cached values.
- A definite rejection stops only the affected control. A successful manual correction to that selected control resumes its schedule after a completed countdown, even when it was the only control. A failed correction, a partial AMD limit or changing the other control cannot resume it. An uncertain result blocks all writes until a new boot.
- Keep the CPU editor and sign-in controls interactive during a check. An unsent edit, **Link cache**, **Check again** or **Discard** never changes the approved targets. Preserve pending edits through sleep and refresh. Only the successful fields of a confirmed manual request can update an existing selection.
- The [status label](../USER-GUIDE.md#change-or-stop-repeats) shows the current schedule. [ReapplyNotification](../src/Mini.App/ReapplyNotification.xaml.cs) shows failures for three seconds without taking focus or intercepting clicks. It operates independently of the game overlay. A restart warning can also appear through [TrayFeedback](../src/Mini.App/Platform/Tray.cs) while Mini is hidden.

### Upgrades

Compatible upgrades keep active and paused selections, saved values and the interval. Mini ignores obsolete shutdown and BIOS fields in the JSON record. For an existing 0.3.1 approval, `Reserve` recognizes the authentication ID at the end of the old logon string when the boot marker matches. No Windows event log, crash history or clean shutdown signal is needed. A choice already removed by a previous version requires explicit selection again.

Journal schema 2 and approval `ReleaseSeries` are independent. Legacy unresolved schema 0 records become restart guards. Approval series 0 covers private builds 0.2.0 through 0.4.0. Series 1 accepts canonical three-part versions from 0.1.0 through the running version. Review both ranges when changing compatibility.

## Reset and recovery

[ResetAsync](../src/Mini.App/MainWindow.xaml.cs) cancels an initial sign-in countdown and asks for confirmation. The modal dialog blocks repeat ticks while open. Cancel leaves an existing schedule alone. Confirm stops repeats. Under the writer mutex Mini checks that the journal still matches the captured reset token. A pending or unknown record requires a verified different boot. A changed record or failed save stops the restart.

Reset clears saved targets, dispatch history and active or paused choices for the matching account and CPU. It discards edits, keeps any current Intel readback and calls [ResetServices](../src/Mini.App/Platform/ResetServices.cs) to request a Windows restart. It never sends a CPU command or calls the adapter’s restore path. If Windows declines, the cleared state persists. Firmware settings, startup task, preferences and stored reports remain intact.

## Offline regression tests

Use [the build guide](build.md) to run the simulated tests. [Program.cs](../tests/Mini.UiTests/Program.cs) exercises the window and tray. For narrower cases, start with the relevant fixtures.

- [Window position, manual resize and relaunch](../tests/Mini.UiTests/WindowSizeCases.cs)
- [Compact fields and inline readback](../tests/Mini.UiTests/FieldDesignCases.cs), [Settings, diagnostics and reset](../tests/Mini.UiTests/SettingsDesignCases.cs)
- [Saved inputs](../tests/Mini.UiTests/SavedInputsCases.cs) and [Intel readback](../tests/Mini.UiTests/ReadbackCases.cs)
- [Intel result badges and device details after reopening](../tests/Mini.UiTests/IntelReopenCases.cs)
- [Sign-in plans](../tests/Mini.UiTests/SignInPlanCases.cs), [countdown](../tests/Mini.UiTests/CountdownCases.cs) and [platform checks](../tests/Mini.UiTests/PlatformCases.cs)
- [Switches and interval layout](../tests/Mini.UiTests/ReapplyOptionsCases.cs), [periodic reapply](../tests/Mini.UiTests/PeriodicReapplyCases.cs), [keyboard focus](../tests/Mini.UiTests/RepeatFocusCases.cs) and [badges after cancellation](../tests/Mini.UiTests/RepeatBadgeCases.cs)
- [Intel Link cache changes during a repeat](../tests/Mini.UiTests/RepeatLinkCases.cs) and [independent repeat recovery](../tests/Mini.UiTests/RepeatRecoveryCases.cs)
- [Failure notifications](../tests/Mini.UiTests/ReapplyNotificationCases.cs) and [tray warnings](../tests/Mini.UiTests/TrayStatusCases.cs)
- [Approval upgrades](../tests/Mini.UiTests/ApprovalUpgradeCases.cs) and [older records](../tests/Mini.UiTests/LegacyUpgradeCases.cs)
- [Reset journal](../tests/Mini.UiTests/ResetJournalCases.cs) and [restart behavior](../tests/Mini.UiTests/ResetRestartCases.cs)
