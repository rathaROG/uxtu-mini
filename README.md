# UXTU Mini 0.1.0

UXTU Mini is a Windows x64 app for setting a CPU voltage offset and a maximum CPU temperature. You can use either control independently, reapply tested settings at sign-in, and display performance readings over a game. The overlay also works on systems where CPU tuning is unavailable.

**Save your work before tuning.** An unstable offset can cause a crash or data loss. Mini checks requests and firmware responses, but it cannot tell you whether an offset is stable. This build has been tested offline with simulated hardware.

## Install and start

1. Use an administrator account on Windows 11 x64 or Windows 10 x64 build 17763 or later. Windows 10 support is experimental. Run `winver` to check your build.
2. Run `UXTU-Mini-0.1.0-win-x64.msi`. The unsigned installer includes the .NET runtime and installs Mini in `%ProgramFiles%\UXTU Mini`. Only run a copy you trust.
3. Open **UXTU Mini** from Start and approve the elevation prompt. CPU tuning and sign-in startup require the installed copy.
4. CPU tuning needs [PawnIO](https://pawnio.eu/). If the driver is missing, Mini offers **Open PawnIO homepage**. Install it separately, then choose **Check again**. The notice disappears when the driver is ready.
5. Exit other tuning tools before using CPU controls. Mini checks for conflicts with tools such as full UXTU, AMD Ryzen Master and the Intel XTU service. After resolving a conflict, choose **Settings → Check again**.

### Updating an existing installation

Run the MSI directly over an existing Mini installation. Setup closes Mini, including a copy hidden in the tray, and waits for active CPU writes. If Windows reports files in use, choose **Continue**. Reopen Mini after setup.

| Setup option | What happens |
| --- | --- |
| **Upgrade** (default) | Replaces Mini and preserves preferences, saved values, compatible sign-in approvals, startup tasks and reports. Mini checks the CPU, firmware and shutdown history before reapplying anything. |
| **Clean install** | After confirmation, clears Mini settings, saved values, approvals, reports and startup tasks for all Windows users. PawnIO stays installed. |

Setup recognizes earlier private MSI builds and ZIP installations with a valid inventory. An unattended MSI installation preserves data unless you pass `MINICLEAN=1`. If you want to keep settings, choose **Upgrade** and leave the existing installation in place.

## Set a temperature or voltage

1. Move a slider or type a value. **Apply** becomes available when a valid value changes. **Discard** cancels pending edits.
2. Choose **Apply** and check the values in the confirmation. Mini sends only changed values, starting with temperature. A failed operation can leave earlier changes active.
3. Read the badge and message next to each control. Hover over the badge for details. Closing Mini leaves applied changes in effect.

The maximum temperature is a throttling target. A live sensor reading can differ from it. The available range depends on the processor and firmware. A manufacturer may configure a lower limit than the maximum offered in Mini.

| CPU | Temperature | Voltage |
| --- | --- | --- |
| Intel | A supported, writable thermal offset is required. Mini displays the target in °C and enforces a 40 °C floor. | On supported models, **Link cache** applies one offset in mV to both Core and Cache. Turn it off to edit or inspect them separately. |
| AMD Ryzen | The exact product and CPU family must match. Targets start at 60 °C and stop at the model-specific ceiling. | Eligible products use all-core Curve Optimizer steps from −50 to 0. Steps have no fixed conversion to mV. |

Some Intel models, including Core Ultra 200U, 200V and Series 3 Panther Lake, offer temperature control only. An unavailable voltage row does not prevent you from using a supported temperature control. Mini checks each model independently. Firmware can also reject a request on a recognized CPU.

### Understand the result

- **Verified** means the Intel register matched the request. A negative offset that reads back as 0 mV failed verification. The result alone cannot identify a BIOS lock or Windows policy.
- **Accepted · unverified** means AMD firmware acknowledged the request. Mini cannot read the applied target back. Some processors require two temperature commands. Check the message to see whether both succeeded.
- **Failed** or **Skipped** identifies a request that failed or a step left out of the sequence. With **Link cache** on, the voltage row summarizes both domains. Turn it off to inspect each result.
- **State unknown** means a write may have reached the device. Restart Windows before another request. Use **Restart** because Fast Startup can preserve a Windows session across shutdown.

### Saved values and Reset

Mini remembers successful inputs for the same CPU and Windows account. The editor shows the saved value separately from the Intel **Read back** value. A saved number does not establish what is active after a restart.

When there are no pending edits, **Apply saved** offers eligible saved values that may need restoring. If only temperature needs restoring, the button shows the target, such as **Apply 80 °C**. AMD targets can be offered again after opening Mini or waking the computer. Check the confirmation before sending them. To request a zero voltage offset, enter `0` manually and choose **Apply**.

**Reset → Reboot and reset** clears saved CPU values, pending edits and active or paused reapply choices for this CPU and account. It then asks Windows to restart. Mini sends no CPU command during Reset. Firmware initializes the CPU using its configured settings. Mini cannot infer the motherboard’s factory defaults.

Reset leaves the BIOS, Windows startup preference, overlay settings and reports intact. If Mini cannot clear the record, it skips the restart. If Windows declines to restart, reapply stays off and you can restart manually. After an interrupted write, Mini must verify a new Windows boot before Reset can clear the warning.

## Reapply at sign-in

Automatic tuning starts off. Enable it only for values you have tested for stability.

1. Apply the values manually and check the results.
2. Turn on **Reapply at sign-in** below the sliders. Mini also enables **Start at Windows sign-in**.
3. Select **CPU voltage**, **Max CPU temperature**, or both. Each checkbox saves its own choice immediately. With neither selected, Mini starts without sending any CPU settings. The empty switch returns to off next launch.

Turning the master switch off pauses reapply and remembers your choices. Mini still starts with Windows. To stop automatic startup, turn off **Settings → Start at Windows sign-in**. This clears reapply approval.

At sign-in, Mini waits for your desktop to unlock. The **10-second countdown** begins when the prompt and **Skip** button are visible. Choose **Skip** or hold **Shift** for one second to cancel this sign-in. Closing the main window to the tray keeps the countdown running. Exiting, editing a CPU value, suspending or locking the desktop during the countdown cancels the attempt. Mini does not retry in the same logon.

The tray status shows the outcome. A temporary conflict can skip one sign-in. A BIOS change, missed startup, unverifiable shutdown, partial write or failed request can turn reapply off. Applying a different value, adding an unapproved setting or requesting a zero offset clears approval. Repeating an approved setting successfully keeps the selection.

If Mini cannot verify the session in which an undervolt was applied, it leaves the affected fields blank and excludes voltage from **Apply saved**. A previously approved temperature may still reapply after a clean upgrade. Check stability before entering voltage again. A temperature-only request cannot clear a voltage warning. Use **Reset** if you want to discard the saved settings.

## Game overlay

Open the graph icon beside Settings. **Enable overlay** turns on the feature, including its tray command and configured shortcuts. **Show overlay** controls current visibility. **Show when Mini starts** sets visibility on the next launch.

| Action | Default shortcut |
| --- | --- |
| Show or hide overlay | **Ctrl+Shift+F9** |
| Toggle contents | **Ctrl+Shift+F10** |

Under **Enable global shortcuts**, click a shortcut button and press a new combination. Escape cancels. To assign F1–F12 alone or with Shift, press the combination twice to confirm that Mini may capture it in other apps. Disabling shortcuts keeps your bindings.

- **Readings** starts with FPS, frame time, CPU temperature and GPU temperature. **CPU name** and **GPU name** are optional. **Use compact set** restores the four readings and hides the names.
- **Dedicated only** excludes integrated graphics. Otherwise Mini follows the busiest GPU by reported load. All GPU readings refer to the same adapter. This choice affects monitoring only. A dash means no reading is available.
- **Display** offers four corners and **Top center**. The overlay follows the foreground monitor.
- **Max width** limits the overlay to 10–100% of that display’s width. Short rows stay compact. Additional readings wrap onto centered rows. Mini leaves space at the sides and scales down the overlay if needed to fit the work area.
- **Edge margin** sets a vertical gap of 5–500 physical pixels from the top or bottom of the Windows work area, depending on the selected position. If the gap would push the overlay off-screen, Mini reduces it temporarily.

**Reset display and position** restores top left, 50% maximum width, a 16 px edge margin, 100% scale, 50% opacity and a 500 ms refresh interval. Windows high contrast keeps the display opaque.

Frame statistics use Windows event tracing for the foreground process and can work without PawnIO. Sensor availability varies. If exclusive fullscreen hides the overlay, try borderless or windowed mode. Mini does not inject code into games. In-game compatibility and FPS accuracy remain unverified.

## Settings and troubleshooting

**Appearance** follows Windows or uses a fixed light or dark theme. **Color vibe** offers Mint Aura, Ice Cool and Frost Nova. The selected palette also applies to the overlay.

**Start in the system tray at sign-in** keeps the main window hidden. Open Mini from the tray or Start. Closing the window defaults to **Minimize to tray**. To quit, use the power button beside **Settings**, the tray menu, or choose **Exit** under **When I close the window**.

**Settings → Device details** shows the CPU, BIOS, driver, Windows security status, available Intel mailbox readings and the latest request. It also explains recent startup-history read failures. Select the text and press **Ctrl+C** to copy. **Check again** refreshes controls without applying settings.

Mini stores preferences in `%LocalAppData%\UXTU Mini` and protected recovery records in `%ProgramData%\UXTU Mini`. It keeps up to 64 local reports per account. Reports never authorize CPU changes.

If setup fails, open **Event Viewer → Windows Logs → Application** and look for **UXTU Mini Setup** (event **1001**) at the time of failure. **Details → EventData** contains the reason when the helper could log it. Close any program holding Mini files. Check Windows Settings → Apps before retrying because final cleanup can fail after file replacement.

If setup finds an unrecognized installation folder, check for an installed MSI first. Back up any old manual copy and move it aside before retrying. Setup leaves unrecognized files in place.

## Uninstall

Remove **UXTU Mini** from **Windows Settings → Apps**. Uninstall closes Mini and removes its files, startup tasks, saved values, preferences and reports across local profiles. PawnIO and BIOS settings remain intact. If a CPU write was interrupted, Mini retains an anonymous restart guard until Windows restarts. Uninstall sends no tuning command and does not reboot Windows. Restart manually to let firmware initialize the CPU.

## Build from source

Use Windows x64, 64-bit PowerShell and a stable .NET 10 SDK. The first restore needs NuGet access or a populated package cache. From the repository root, build a standalone MSI and run the local offline tests with this command.

```powershell
.\Build.ps1 -SkipUpstream -InstallerOnly -ArtifactsDirectory artifacts\v0.1.0
```

Omit `-InstallerOnly` to run the build and tests without packaging. Use `-Package` instead to produce both developer ZIPs and the MSI. The self-contained MSI bundles the runtime. The framework-dependent ZIP needs the x64 .NET 10 Desktop Runtime.

For a separate comparison against the original UXTU source, use Git and a local checkout containing commit `555d9dec2918dc26033724b68980782fe1f76005`. The default build includes this comparison.

```powershell
.\Build.ps1 -Upstream ..\Universal-x86-Tuning-Utility
```

The source tree includes the hardware reference in `docs/hardware.md` and the test guide in `docs/hardware-results.md`. The tests simulate CPU operations and inspect installer files. They do not install Mini, operate drivers or change system settings.

## License and credits

UXTU Mini is an independent modification of [Universal x86 Tuning Utility](https://github.com/JamesCJ60/Universal-x86-Tuning-Utility/tree/555d9dec2918dc26033724b68980782fe1f76005). See the [GNU GPL v3 license](LICENSE) and [third-party notices](THIRD-PARTY-NOTICES.md).
