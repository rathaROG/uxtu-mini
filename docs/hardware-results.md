# Checking hardware support offline

Mini’s tests use simulated CPU registers and firmware replies. They can identify unsupported models, unexpected commands and incorrect results without loading PawnIO or changing CPU settings. Physical compatibility, temperature enforcement and stability still depend on the machine.

## Run the checks

Use 64-bit PowerShell on Windows with the .NET 10 SDK and Desktop Runtime. From the Mini source directory, run the local suites without the optional reference comparison. See the [build guide](build.md) for prerequisites, offline restore and focused reruns.

```powershell
.\Build.ps1 -SkipUpstream -ArtifactsDirectory artifacts\checks
```

This builds the solution, runs the core and off-screen UI suites, and tests the maintenance helper. It produces a support catalog and UI previews under `artifacts\checks` without creating or installing packages.

## Look up a model

The [catalog generator](../tests/Mini.Tests/SupportCatalog.cs) emits one row per Intel model or AMD product. The current snapshot has 491 rows, comprising 37 Intel model IDs and 454 Ryzen product names across 22 AMD family/model pairs. One Ryzen row may list several CPUID pairs separated by ` / `. The [hardware guide](hardware.md) explains the additional runtime checks.

```powershell
[xml]$props = Get-Content -LiteralPath .\Directory.Build.props -Raw
$version = $props.Project.PropertyGroup.Version
$catalog = Import-Csv -LiteralPath ".\artifacts\checks\cpu-support-$version.csv"
$catalog | Where-Object { $_.'CPUID family/model (hex)' -eq '06_BD' } | Format-List
$catalog | Where-Object { $_.'CPU or platform' -eq 'AMD Ryzen 9 9955HX' } | Format-List
```

Expect a programmable TCC requirement and unavailable voltage for `06_BD`. For the 9955HX, expect `1A_44`, 60–100 °C and Curve Optimizer subject to firmware acceptance. The CSV excludes the two AMD aliases missing from the bundled module. The reference comparison below can still exercise their software routes.

## Interpret results

| Test case | Expected behavior |
| --- | --- |
| Intel temperature-only model | The temperature request uses the supported field width. Mini never queries the voltage mailbox. |
| Intel thermal offset locked by firmware | The temperature control stays unavailable. Voltage eligibility is checked independently. |
| Intel Core offset readback differs | Core shows **Failed**. Mini skips a pending Cache request. Differences outside the offset bits alone do not fail verification. |
| Intel readback already matches | Mini returns **Verified** with **Already set** and skips the tuning write. |
| AMD name and CPUID disagree | Mini offers monitoring only and sends no tuning command. |
| AMD temperature needs two commands | Both must succeed for a new target. If the second fails, Mini flags a partial target and skips a pending curve request. |
| AMD firmware acknowledges a request | Mini shows **Accepted** and reports **Accepted (unverified)** under **Settings → Device → Show details**. The resulting target cannot be read back. |
| Busy hardware during periodic reapply | Contention before a write or AMD `0xFC` with all subsequent steps skipped can defer the request until the next interval. After an accepted step, Mini requires an identical, fully accepted automatic request in the same session. A rejection or lost reply still stops repeats. |
| Invalid input or a pre-dispatch failure | **Not sent** means Mini did not send the affected tuning command. **Skipped** marks an operation left out when the batch stopped. |
| Lost response after dispatch or failed journal completion | **Unknown** blocks further writes until Mini can verify a new Windows boot. Reopening Mini cannot clear a pending machine-wide record. |

The [SMU response decoder](../src/Mini.Core/Amd/SmuTransport.cs) distinguishes an explicit AMD failure from a missing response. `0x01` means accepted. `0xFC` means busy, `0xFD` indicates an unmet prerequisite, `0xFE` means unknown command and `0xFF` means rejected. Only `0xFE` allows a configured alternate route. A timeout before the command is sent yields **Not sent**. A timeout waiting for the result yields **Unknown**.

## Where to add regression tests

| What changed | Fixtures and checks |
| --- | --- |
| CPU signatures, validation or write recovery | [SessionCases](../tests/Mini.Tests/Program.cs) exercises signature decoding, preflight order, cancellation and pending records after a simulated failure. |
| Intel model eligibility or register layout | [IntelCases](../tests/Mini.Tests/IntelCases.cs) covers exact voltage encodings and mailbox errors. [IntelThermalCases](../tests/Mini.Tests/IntelThermalCases.cs) covers writable masks, ambiguous fields, package sensors and unrelated register access. |
| Ryzen product or route | [AmdSkuCases](../tests/Mini.Tests/AmdSkuCases.cs) checks exact names, family matches, limits and exclusions. [AmdCases](../tests/Mini.Tests/AmdCases.cs) checks command order, fallback, timeouts and lock contention. |
| User-visible results or saved values | [ReadbackCases](../tests/Mini.UiTests/ReadbackCases.cs), [ReportDetailsCases](../tests/Mini.UiTests/ReportDetailsCases.cs) and [SavedInputsCases](../tests/Mini.UiTests/SavedInputsCases.cs) exercise the app with simulated devices. |

Use the [IntelAdapter](../src/Mini.Core/Intel/IntelAdapter.cs) constructor with in-memory read and write delegates or [AmdAdapter.Simulate](../src/Mini.Core/Amd/AmdAdapter.cs). The constructors taking only a CPU identity use the live transport. For a new model, include a matching case and a rejected case, check which operations were sent and regenerate the CSV. Keep the counts and model tables in the hardware guide in sync.

## Optional reference comparison

By default, `.\Build.ps1` also compares Mini with a sibling Git checkout of [Universal x86 Tuning Utility 27.1.0 at 8069506](https://github.com/JamesCJ60/Universal-x86-Tuning-Utility/tree/8069506e77641911105294c5135a6538c5b80095). The [reference script](../tests/upstream/Test-UpstreamReference.ps1) runs selected source files at that commit against simulated transports. It never launches the full application. See [comparison commands](build.md#optional-upstream-comparison).

- [IntelComparison](../tests/upstream/IntelComparison.cs) checks all 256 model IDs and compares 208 register traces. Mini enables temperature on 13 additional models. For those, the test compares the six-bit register operation with the upstream helper. Upstream does not enable these models in its own temperature table.
- [AmdComparison](../tests/upstream/AmdComparison.cs) compares family selection, command routes and argument encoding against upstream, including range endpoints. Mini’s product table supplies the temperature ceilings and product eligibility rules.
- UXTU 27.1.0 recognizes additional pre-Zen AMD processors and routes SMU8 commands on Carrizo, Bristol Ridge and Stoney Ridge. Eight signature fixtures check the upstream decoder and verify that Mini exposes no tuning route for those older families.

One [Coffee Lake-H fixture](../tests/upstream/IntelComparison.cs) starts with `0x000185DD`, requests `0xF34185DD` and receives the original value again. Both implementations reject the unchanged offset. This comparison checks how Mini handles a mismatch. The same trace cannot identify a BIOS lock, a Windows policy or an active firmware offset.
