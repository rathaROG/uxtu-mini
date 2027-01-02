<p align="center">
  <img src="src/Mini.App/Assets/mark.svg" width="72" height="72" alt="">
</p>

<h1 align="center">UXTU Mini</h1>

<p align="center">
  CPU temperature limits, voltage offsets, and a game overlay for Windows x64.
</p>

<p align="center">
  <a href="#get-started"><strong>Get started</strong></a> &nbsp;·&nbsp;
  <a href="docs/hardware.md">CPU support</a> &nbsp;·&nbsp;
  <a href="USER-GUIDE.md">User guide</a>
</p>

<p align="center">
  <img src="docs/images/amd-result-compact.png" width="48%" alt="Dark theme on AMD Ryzen showing Curve Optimizer and a temperature limit accepted by firmware">
  &nbsp;
  <img src="docs/images/lunar-lake-signin-compact.png" width="48%" alt="Light theme on Intel Core Ultra showing a verified temperature limit and Apply at sign-in">
  <br>
  <sub>AMD Ryzen &nbsp;·&nbsp; Intel Core Ultra &nbsp;·&nbsp; Simulated readings</sub>
</p>

## Get started

Check [GitHub Releases](https://github.com/rathaROG/uxtu-mini/releases) for the **Windows x64 MSI**, or [build it from source](docs/build.md#build-packages-when-requested). The unsigned installer includes the .NET runtime. [Verify the download](USER-GUIDE.md#verify-the-installer), run the MSI from an administrator account, then open **UXTU Mini** from Start.

- **Monitor a game.** Select the graph icon beside Settings and turn on **Enable overlay**. The [game overlay](#game-overlay) works even when CPU tuning is unavailable.
- **Tune your CPU.** Close other tuning tools and install [PawnIO](https://pawnio.eu/) if needed. Choose **Check again** to refresh the available controls.

Mini supports **Windows 11 x64**. Windows 10 x64 support is experimental and requires build 17763 or later.

[Install or upgrade](USER-GUIDE.md#install-and-start) · [Reopen Mini from Start](USER-GUIDE.md#reopen-mini-from-start) · [See what the overlay measures](USER-GUIDE.md#game-overlay)

## CPU controls

On Home, **Now** shows the live temperature and **Temperature limit** sets the throttling target. You can adjust the limit and voltage independently.

> [!WARNING]
> Save your work before tuning. An unstable offset can cause crashes or data loss. A successful request doesn’t guarantee stability. The values above are examples only.

Edit a value, choose **Apply**, then check the targets before confirming. Mini sends only your edits. Hover over a result badge for details.

| Platform | Voltage control | What the badge means |
| --- | --- | --- |
| [AMD Ryzen](docs/hardware.md#amd-ryzen) | All-core Curve Optimizer in steps | **Accepted** means firmware acknowledged the command. Mini cannot read the target back. |
| [Intel](docs/hardware.md#intel) | Core and Cache offsets in mV | **Verified** means the CPU register matched the request. |

On Intel, turn off **Link cache** to edit the offsets separately. Some CPUs offer only a temperature limit. [Check your model](docs/hardware-results.md#look-up-a-model) or [interpret a failed request](USER-GUIDE.md#understand-the-result).

### Apply at sign-in

Once you’ve tested your settings, turn on **Apply at sign-in** and select temperature, voltage or both. Mini applies them once by default. To keep checking after the sign-in countdown, set **Reapply every** to 5, 10, 30, or 60 seconds. Opening Mini manually never starts repeats.

During the ten-second countdown, choose **Skip**, exit Mini or hold <kbd>Shift</kbd> for one second to [skip this sign-in](USER-GUIDE.md#skip-this-sign-in). Shift works even with **Show reminder** off. Mini keeps your selections for the next sign-in, even after a crash.

## Game overlay

<p align="center">
  <img src="docs/images/overlay-grouped.png" alt="Example overlay showing FPS, frame time, and grouped CPU and GPU temperature, utilization, and power">
</p>

Start with FPS, frame time, and CPU and GPU temperatures. Add power, usage, memory, or a frame graph that plots the slowest frame each second. **SAMPLE** marks the preview while you edit. Switch back to your game for live readings.

| Default shortcut | Action |
| --- | --- |
| <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>F9</kbd> | Show or hide the overlay. |
| <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>F10</kbd> | Switch the visible overlay between compact and custom readings. |

[Choose readings and shortcuts](USER-GUIDE.md#game-overlay) · [Adjust the layout](USER-GUIDE.md#display) · [How frame capture works](docs/overlay.md#where-the-numbers-come-from)

## Help and development

| Using Mini | Working on Mini |
| --- | --- |
| [User guide](USER-GUIDE.md) | [Build and test](docs/build.md) |
| [Reset saved values](USER-GUIDE.md#saved-values-and-reset) | [Hardware checks](docs/hardware-results.md) |
| [Change or stop repeats](USER-GUIDE.md#change-or-stop-repeats) | [Saved settings and sign-in](docs/state.md) |
| [Troubleshooting](USER-GUIDE.md#settings-and-troubleshooting) | [Overlay internals](docs/overlay.md) |

The automated checks use simulated hardware. They cannot establish stability on your CPU or compatibility with a particular game.

---

UXTU Mini is an independent modification of [Universal x86 Tuning Utility](https://github.com/JamesCJ60/Universal-x86-Tuning-Utility/tree/555d9dec2918dc26033724b68980782fe1f76005). [GPL v3](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)
