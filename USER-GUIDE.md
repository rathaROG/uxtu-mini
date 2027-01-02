# UXTU Mini 0.4.0

UXTU Mini is a Windows x64 app for setting a CPU voltage offset and a maximum CPU temperature. You can use either control independently, apply tested settings at sign-in, and display performance readings over a game. The overlay also works on systems where CPU tuning is unavailable.

**Save your work before tuning.** An unstable offset can cause a crash or data loss. Mini checks requests and firmware responses, but it cannot tell you whether an offset is stable. This build has been tested offline with simulated hardware.

[Installation](#install-and-start) · [CPU controls](#set-a-temperature-or-voltage) · [Reset](#saved-values-and-reset) · [Sign-in](#apply-at-sign-in) · [Game overlay](#game-overlay) · [Troubleshooting](#settings-and-troubleshooting) · [Uninstall](#uninstall) · [Source](#build-from-source)

## Install and start

1. Use an administrator account on Windows 11 x64 or Windows 10 x64 build 17763 or later. Windows 10 support is experimental. Run `winver` to check your build.
2. [Verify the installer](#verify-the-installer) and run `UXTU-Mini-0.4.0-win-x64.msi`. The unsigned installer includes the .NET runtime and installs Mini in `%ProgramFiles%\UXTU Mini`. Only run a copy you trust.
3. Open **UXTU Mini** from Start. Approve the Windows User Account Control (UAC) prompt if it appears. CPU tuning and sign-in startup require the installed copy.
4. CPU tuning needs [PawnIO](https://pawnio.eu/). Mini shows **Open PawnIO homepage** and **Check again** on the main page if PawnIO is missing or installed but inactive. Install the driver separately if needed, then choose **Check again**. The notice disappears when Mini can open the driver. If access is denied or unavailable, Mini offers a recheck without the link.
5. Exit other tuning tools before using CPU controls. Mini checks for conflicts with full UXTU and other tools that can tune your processor, including Ryzen Master on AMD and the XTU service on Intel. After resolving a conflict, choose **Settings → Check again**.

### Reopen Mini from Start

Starting with 0.3.1, choose **UXTU Mini** in Start or use its taskbar pin to bring back the same window without another UAC prompt, even from the tray. This works in the same Windows account and session. If Mini has exited, is shutting down or cannot be reached, Windows requests elevation as usual.

If Windows says **Can’t open this item** after an upgrade, the old taskbar pin may still point to the previous installation. Older pins can also prompt for elevation while Mini is running or open a second taskbar icon. Remove the affected pin, find **UXTU Mini** in Start, right-click it and choose **Pin to taskbar**. The new Start shortcut points directly to `MiniLauncher.exe`.

### Verify the installer

For a published build, get the Windows x64 MSI and the matching `SHA256SUMS-<version>.txt` from the same [GitHub release](https://github.com/rathaROG/uxtu-mini/releases). The source archives contain the project files. Use the MSI for setup.

Open PowerShell in the download folder and run the following command, substituting your installer's filename if needed.

```powershell
Get-FileHash -LiteralPath '.\UXTU-Mini-0.4.0-win-x64.msi' -Algorithm SHA256
```

Compare the full hash with the line for that MSI. If the values differ, stop and check the download. A match confirms the file agrees with the checksum list. It does not establish who built the installer.

### Updating an existing installation

Run the MSI directly over an existing Mini installation. Setup closes Mini, including a copy hidden in the tray, and waits for active CPU writes. If Windows reports files in use, choose **Continue**. Reopen Mini after setup.

| Setup option | What happens |
| --- | --- |
| **Upgrade** (default) | Replaces Mini and preserves preferences, saved values, compatible sign-in selections, startup tasks and reports. |
| **Clean install** | After confirmation, clears Mini settings, saved values, approvals, reports and startup tasks for all Windows users. PawnIO stays installed. |

Setup recognizes earlier private MSI builds and ZIP installations with a valid inventory. An unattended MSI installation preserves data unless you pass `MINICLEAN=1`. If you want to keep settings, choose **Upgrade** and leave the existing installation in place.

## Set a temperature or voltage

Home shows the available controls. **Now** is the live CPU temperature. Hover over it for the sensor name. **Temperature limit** is the target where the CPU throttles. The two values can differ.

1. Move a slider or enter a whole number. In the input box, Up and Down adjust the value by one. **Apply** becomes available when a valid value changes. **Discard** appears while you have pending edits and cancels them without sending a request.
2. Choose **Apply** and check the values in the confirmation. Mini sends only your edits. With **Link cache** on, one voltage edit requests both Intel Core and Cache. Temperature runs first, followed by voltage. A failure can leave earlier changes active.
3. Read the badge and message next to each control. Hover over the badge for details. Closing Mini leaves applied changes in effect.

The available range depends on the processor and firmware. A manufacturer may configure a lower limit than the maximum offered in Mini.

| CPU | Temperature | Voltage |
| --- | --- | --- |
| Intel | A supported, writable thermal offset is required. Enter the target in °C. The range starts at 40 °C or higher, depending on the processor. | Flat offsets range from −250 to 0 mV. With both domains available, turn off **Link cache** to split **Voltage offset** into **Core offset** and **Cache offset**. |
| AMD Ryzen | The exact product and CPU family must match. Targets start at 60 °C and stop at the model-specific ceiling. | Eligible products use all-core Curve Optimizer steps from −50 to 0. Steps have no fixed conversion to mV. |

Some Intel models, including Core Ultra 200U, 200V and Series 3 Panther Lake, offer temperature control only. When only one control is available, Mini explains why the other is missing below the slider. If neither is available, **Monitoring only** offers a **Game overlay** link that opens the editor without enabling it. Mini checks each model independently. Firmware can also reject a request on a recognized CPU.

### Understand the result

| Badge | Meaning |
| --- | --- |
| **Verified** | The Intel register matched the request. This checks the offset or temperature target. It cannot confirm stability or measure the voltage delivered under load. |
| **Accepted** | AMD firmware acknowledged the command. The note says **Last sent … · Unverified** because Mini cannot read the target back. Some processors need two temperature commands. Check the message if only one succeeded. |
| **Not sent** | Mini stopped before sending the request or command. Check the reason before trying again. |
| **Failed** | A command failed or verification disagreed. For example, a requested negative offset that still reads back as 0 mV failed verification. The result alone cannot identify a BIOS lock or Windows policy. |
| **Skipped** | Mini left a later step out of the sequence, usually after an earlier problem. |
| **Unknown** | The command may have reached the device. Restart Windows before another request. Use **Restart** because Fast Startup can preserve a Windows session across shutdown. |

With **Link cache** on, the voltage row summarizes both domains. Turn it off to inspect each result. A new edit hides the badge for the previous value.

On Intel, Mini can show the previous request when you reopen it after an upgrade or a normal exit. This requires the same Windows boot, CPU and account. **Verified** returns only where a fresh readback matches the requested value exactly. **Failed** and **Skipped** show the earlier targets, which can differ from the values in the controls. Restoring badges sends no tuning commands. On AMD, reopening leaves the badges hidden because Mini cannot read the targets back.

### Saved values and Reset

Mini keeps one protected CPU record for the machine. Only the matching CPU and Windows account can reuse its saved inputs. A request from another account can replace that record. On Intel, **Current** or **Current limit** beside a field shows the CPU setting when it differs from the number in the editor. A failed request shows its target and any available readback in the message. If Mini warns that the exact offset differs, the rounded mV value can look identical. AMD can show a saved or last-sent target only.

When there are no pending edits, **Apply saved** offers eligible saved values that may need restoring. If only temperature needs restoring, the button shows the target, such as **Apply 80 °C**. AMD targets can be offered again after opening Mini or waking the computer. Check the confirmation before sending them. To request a zero voltage offset, enter `0` manually and choose **Apply**.

Open **Settings → CPU settings → Reset and restart…** to clear a matching CPU record. The action stays disabled if there is nothing to clear. Confirming **Reboot and reset** clears saved CPU values, pending edits and active or paused sign-in selections for this CPU and account. It then asks Windows to restart. Mini sends no CPU command during Reset. Firmware initializes the CPU using its configured settings. Mini cannot infer the motherboard’s factory defaults.

Reset leaves the BIOS, Windows startup preference, overlay settings and reports intact. If Mini cannot clear the record, it skips the restart. If Windows declines to restart, **Apply at sign-in** stays off and you can restart manually. After an interrupted write, Mini must verify a new Windows boot before Reset can clear the warning.

## Apply at sign-in

**Apply at sign-in** is off by default. Turn it on only for values you have tested for stability. Mini applies the selected values once when you sign in to Windows. **Reapply every** controls whether Mini repeats them afterward.

1. Apply the values manually and check the results.
2. Turn on **Apply at sign-in** on Home to reveal its options. Mini also enables **Start Mini with Windows**.
3. Check the targets beside the switches. Select **Voltage offset** (**Curve Optimizer** on AMD), **Temperature limit**, or both. Mini saves each selection immediately. If you leave both off, Mini sends no CPU settings and the main switch returns to off on the next launch.
4. Leave **Show reminder** on to see the countdown, or turn it off to hide the popup. You can still hold **Shift** to skip.
5. Leave **Reapply every** at **None** (the default) to apply once. Choose **5 seconds**, **10 seconds**, **30 seconds** or **60 seconds** to keep checking after the sign-in countdown. Opening Mini manually never starts repeats.

Temperature and voltage are independent. If the temperature limit succeeds and the voltage request fails, you can still select the limit. When you successfully apply a new value manually, Mini updates that value for sign-in if you already selected it, even while paused. Other selections stay as they were.

If a switch is unavailable, apply or discard pending edits and read the hint under **Apply at sign-in**. On Intel, Mini can also offer an existing negative offset that it can read and reproduce exactly when saved offsets are missing. Check which domains and numbers are listed before selecting voltage. On AMD, selecting a setting authorizes Mini to send the acknowledged target again even though readback is unavailable.

### Skip this sign-in

Mini waits for your desktop to unlock. During the **10-second countdown**, choose **Skip**, hold **Shift** for one second or exit Mini to cancel the initial request and all repeats for this sign-in. Shift works even if another window covers the popup or you turned off **Show reminder**. The clock pauses while Windows is locked or showing an administrator prompt.

**Skipping leaves your selections in place.** Mini will try them again at the next sign-in, even after a crash, forced shutdown or BIOS update. If you skipped an unstable undervolt, open Mini and turn off **Voltage offset** or **Curve Optimizer** before your next sign-in.

Changing **Show reminder** during the countdown takes effect at your next sign-in. Changing **Reapply every** sets the interval for this sign-in. Neither change restarts or skips the countdown.

### Change or stop repeats

Repeats run while Mini is open, including in the tray. On Intel, Mini skips each setting that already matches exactly. On AMD, it sends the selected values again because readback is unavailable. Each interval starts when the previous check finishes. Changing the interval restarts the timer without applying anything immediately.

When you select an interval, the word beside **Reapply every** shows its status. Hover over the word or dropdown for details.

| Status | Meaning |
| --- | --- |
| **Scheduled** | Repeats start after the countdown at your next sign-in. |
| **Running** | Mini is checking the selected values at the chosen interval. |
| **Waiting** | Mini skipped a check and will try again at the next interval. |
| **Stopped** | The schedule ended for this sign-in. Check the message in Mini. |
| **Paused** | You turned off **Apply at sign-in** and Mini remembers your selection. |
| **Off** | No values are selected for sign-in. |

If the CPU is busy, another tuning tool is running or Mini cannot read a setting, Mini tries again at the next interval. A missed voltage reading still lets Mini apply temperature. With **None**, Mini skips the affected request. Locking Windows, an administrator prompt or an open **Reset and restart…** dialog can also delay a check. Mini resumes without sending catch-up requests.

If another program briefly locks Mini’s saved settings, Mini waits before starting the countdown. During repeats it checks again at the next interval. It always reads your saved selection before sending a request.

After sleep, pending edits stay in the editor. Repeats resume once the desktop is unlocked. With **None**, check your settings after waking the computer.

| To do this | Choose |
| --- | --- |
| Stop repeats and keep the one-time sign-in request | Set **Reapply every** to **None**. |
| Pause automatic CPU changes and keep Mini starting with Windows | Turn off **Apply at sign-in**. Mini remembers your selections for the next time you enable it. |
| Stop Mini starting with Windows and clear active or paused selections | Turn off **Settings → Start Mini with Windows**. If Windows cannot remove the startup task, Mini keeps your selections. |

Background checks keep keyboard focus on the CPU inputs, sign-in switches, interval list and **Start Mini with Windows** in Settings. If you change a sign-in setting or the interval during a check, Mini finishes any request already sent before saving the change.

Mini repeats only the selected values. Typing in a field, switching **Link cache**, choosing **Discard** or using **Check again** leaves the schedule running. Repeats never send your pending edits.

**Exit Mini** stops repeats and cancels requests that have not yet been sent. Mini records any request already in progress before closing. Exiting leaves an applied undervolt in effect. Restarting Windows normally clears it.

### Check the outcome

If an automatic request fails, Mini shows **Reapply failed** for three seconds at the top of the desktop. It leaves keyboard and mouse input alone and works even with the game overlay and countdown reminder off. The reason remains in Mini. If Mini is hidden in the tray and **Apply at sign-in** turns off or you need to restart Windows, Mini also sends a tray notification. Temporary waits and deliberate skips do not show a failure popup.

If the CPU rejects one setting, Mini stops repeating that setting. The other can continue. To resume repeats for the rejected setting, successfully **Apply** a working value for it. Otherwise Mini tries the saved selection again at the next sign-in.

If Mini cannot determine whether a command reached the CPU, it blocks further changes until you restart Windows. Your selections remain saved. To clear them and restart Windows, see [Reset](#saved-values-and-reset).

## Game overlay

Open the graph icon beside Settings. **Enable overlay** starts off. Turning it on shows the overlay immediately. Turning it off hides the overlay and disables its settings, tray command and shortcuts while keeping your choices.

- **Show overlay** changes visibility now. The tray’s **Toggle overlay** command also works while Mini is minimized.
- **Show when Mini starts** is off by default. Turn it on to show the overlay on future launches. It does not start Mini with Windows.
- **Enable global shortcuts** defaults to on when the feature is enabled. Turning shortcuts off keeps your bindings. You can still use **Show overlay** and the tray command.

While the Game overlay page is active and the overlay is visible, **SAMPLE** marks example readings so you can check the layout without running a game. Switch to a game, leave this page or minimize Mini to see live readings. A dash in the live overlay means the reading is unavailable.

| Default shortcut | Action |
| --- | --- |
| **Ctrl+Shift+F9** | Show or hide the overlay. |
| **Ctrl+Shift+F10** | Switch between the four compact readings and your own selection. This shortcut is active only when the overlay is visible and your selection differs from the compact set. |

Compact view leaves your saved readings intact. Press the shortcut again to restore them. Hiding the overlay, turning off shortcuts or editing the selection also ends compact view.

To rebind a shortcut, click its button under **Enable global shortcuts** and press a different combination. Use F1–F24 or a letter or digit with Ctrl or Alt. Shift is optional. For F1–F12 alone or with Shift, press the combination twice to confirm global capture. Escape cancels. If Windows reports a conflict, choose a different combination.

### Readings

Select at least one reading. **Reset readings** replaces your selection with the four defaults in bold and hides the optional device names. Your GPU choice stays the same.

| Group | Available readings |
| --- | --- |
| Frames | **FPS**, 1% low FPS, 0.1% low FPS, **Frame time**, Graphics API, Frame graph |
| CPU | CPU name, **Temperature**, Usage, Average clock, Power, Power graph |
| GPU | GPU name, **Temperature**, Usage, Clock, Power, VRAM, Power graph |
| System | RAM, Battery charge, Time left, Battery power |

**Dedicated only** is off by default. Mini follows the GPU with the highest valid load. At full load, Mini allows for timing differences in Direct3D readings and caps them at 100% before choosing the GPU. Turn on **Dedicated only** to consider only adapters Mini recognizes as dedicated. This affects monitoring only.

All GPU readings come from the selected adapter. Mini tries alternative sensors on that adapter when a reading is missing or invalid. A dash means no usable reading was available. An idle GPU can still report 0% load or 0 W. Depending on the device, GPU power may describe the core, package or whole board.

Frame statistics use Windows event tracing for the foreground process and can work without PawnIO.

- **FPS** and **Frame time** reflect the last half-second of frames.
- **Frame graph** plots the slowest frame in each second, in milliseconds. A spike means a longer wait between frames. The graph covers up to a minute, even when **Refresh** is slower than once a second.
- **1% low FPS** uses up to five seconds of frames. **0.1% low FPS** uses up to 30 seconds. Both build up as frames arrive and start over when you switch windows.

If frame capture fails, open **Game overlay** to read the warning. It stays visible with **SAMPLE** readings. Hide and show the overlay to retry capture, then switch back to the game. If exclusive fullscreen hides the overlay, try borderless or windowed mode. Mini does not inject code into games. In-game compatibility and FPS accuracy remain unverified.

### Display

The overlay follows the active window’s monitor. Mini measures margins from the desktop work area or, for a full-screen window, the screen edges. **Reset display and position** restores the defaults below and keeps your readings, GPU choice and shortcuts.

To place the overlay on a visible bottom taskbar, choose a bottom position and set **Edge margin** below zero. For example, **−44 px** centers a 40 px overlay on a 48 px taskbar. Adjust **Scale** to fit the readings and choose a spot clear of your taskbar icons. Clicks pass through the overlay.

| Control | Default | Effect |
| --- | --- | --- |
| Position | Top left | Choose left, center or right along the top or bottom edge. |
| Max width | 50% | 10–100% of the display width. Mini reserves space for changing numbers, groups readings by device and wraps them onto centered rows. A device label repeats if its readings need more than one row. |
| Edge margin | 16 px | −100 to 500 physical pixels from the selected top or bottom edge. Zero sits flush with that edge. Negative values extend into the taskbar area and stop at the screen edge. |
| Scale | 100% | 50–200% of the normal content size. |
| Background | 70% | 25–100% background opacity. Text and graphs stay fully opaque. Upgrades keep your saved percentage. Windows high contrast keeps the entire overlay opaque. |
| Refresh | 500 ms | 100–5,000 ms between display updates. Hardware sensors normally refresh about once a second. |

## Settings and troubleshooting

Press **Esc** to return to the main page from Settings or Game overlay. When recording a shortcut, the first **Esc** cancels recording.

Mini first opens centered at 460 × 680 logical pixels. Drag the title bar to move it or drag an edge or corner to resize it down to 460 × 560. Restoring Mini after minimizing or maximizing brings back the previous size and position. Mini also remembers them when you exit and reopen it, even if you exited while maximized.

If part of the window would open off-screen, Mini moves it fully into view. If the entire window would be off-screen, Mini opens centered. Moving to a smaller display can temporarily shrink the window. Moving back restores your chosen size.

Home, Game overlay and Settings keep the same window size as you switch pages. Scroll within a page to reach more controls.

**Theme** defaults to **System**, with **Light** and **Dark** overrides. **Accent color** offers Mint Aura (default), Ice Cool and Frost Nova. The overlay uses the selected accent for FPS and graphs.

**Start in tray at sign-in** keeps the main window hidden on a startup launch. Open Mini from the tray or Start. Closing the window defaults to **Minimize to tray**. To quit, use **Exit Mini** in Settings, the tray menu, or choose **Exit** under **When I close the window**.

**Settings → Device** summarizes the CPU, driver, latest request and any warnings. **Show details** reveals the BIOS, PawnIO package, Windows security status and available Intel mailbox samples. On Intel, **Previous request** lists the time, targets and results from the earlier request. A new request replaces this section with **Last request**. Waking from sleep or resetting CPU settings clears the displayed history. **Copy details** copies the full report even when the details are collapsed. **Check again** refreshes controls and keeps pending edits.

Mini stores preferences in `%LocalAppData%\UXTU Mini\preferences.json` and the protected CPU record in `%ProgramData%\UXTU Mini\last-dispatch.json`. **Previous request** comes from this CPU record. Each account’s protected subfolder can hold up to 64 diagnostic reports in `results.json`. These reports never authorize CPU changes.

If setup fails, open **Event Viewer → Windows Logs → Application** and look for **UXTU Mini Setup** (event **1001**) at the time of failure. **Details → EventData** contains the reason when the helper could log it. Close any program holding Mini files. Check Windows Settings → Apps before retrying because final cleanup can fail after file replacement.

If setup finds an unrecognized installation folder, check for an installed MSI first. Back up any old manual copy and move it aside before retrying. Setup leaves unrecognized files in place.

## Uninstall

For an MSI installation, remove **UXTU Mini** from **Windows Settings → Apps**. For a developer ZIP installation, use its matching `Uninstall.ps1`. Removal closes Mini and clears its files, startup tasks, saved values, preferences and reports across local profiles on fixed drives. PawnIO and BIOS settings remain intact.

If a CPU write was interrupted, Mini can retain an anonymous restart guard until Windows restarts. Uninstall sends no tuning command and does not reboot Windows. Restart manually to let firmware initialize the CPU.

## Build from source

In a source checkout, start with `AGENTS.md` for the project map. Use Windows x64, 64-bit PowerShell and a stable .NET 10 SDK. Restore needs NuGet access or a populated package cache. From the Mini repository root, build and run the standalone checks without creating an installer.

```powershell
.\Build.ps1 -SkipUpstream
```

This checks application dependencies, runs simulated CPU and WPF tests and exercises installer maintenance offline. It writes the hardware catalog and UI previews under `artifacts\`. For the optional comparison with [UXTU 27.1.0](https://github.com/JamesCJ60/Universal-x86-Tuning-Utility/tree/8069506e77641911105294c5135a6538c5b80095), omit `-SkipUpstream` and provide a local Git checkout containing that commit. The default sibling directory is `..\Universal-x86-Tuning-Utility`.

For an MSI build, add `-InstallerOnly`. Use `-Package` instead for the MSI and both developer ZIPs. These modes inspect the generated installer without installing it. The MSI and self-contained ZIP include the runtime. The framework-dependent ZIP needs the x64 .NET 10 Desktop Runtime.

The source checkout includes `docs/build.md` for commands and packaging, `docs/hardware.md` and `docs/hardware-results.md` for CPU coverage, `docs/state.md` for saved inputs and sign-in, and `docs/overlay.md` for monitoring and layout. The installer and ZIPs include this user guide and the license files.

## License and credits

UXTU Mini is an independent modification of [Universal x86 Tuning Utility](https://github.com/JamesCJ60/Universal-x86-Tuning-Utility/tree/555d9dec2918dc26033724b68980782fe1f76005). See the [GNU GPL v3 license](LICENSE) and [third-party notices](THIRD-PARTY-NOTICES.md).
