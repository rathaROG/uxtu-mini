# Checking hardware support offline

Mini’s tests use simulated CPU registers and firmware replies. They can identify unsupported models, unexpected commands and incorrect results without loading PawnIO or changing CPU settings. Physical compatibility, temperature enforcement and stability still depend on the machine.

## Run the checks

Use 64-bit PowerShell on Windows with the .NET 10 SDK and Desktop Runtime. Start in the Mini source directory. The first restore needs NuGet access or a populated package cache. For a standalone checkout, run the local suites without the optional reference comparison.

```powershell
.\Build.ps1 -SkipUpstream
```

The build produces `artifacts/cpu-support-0.1.0.csv`. Filter by Intel CPUID model or the full Ryzen product name. Each row lists the temperature and voltage controls Mini can consider. The [hardware guide](hardware.md) explains the additional runtime checks. The UI tests cover saved values, sign-in behavior and the overlay using simulated devices.

## Interpret results

| Test case | Expected behavior |
| --- | --- |
| Intel temperature-only model | The temperature request uses the supported field width. Mini never queries the voltage mailbox. |
| Intel thermal offset locked by firmware | The temperature control stays unavailable. Voltage eligibility is checked independently. |
| Intel voltage readback differs | Core shows **Failed**. Mini skips a pending Cache request. |
| AMD name and CPUID disagree | Mini offers monitoring only and sends no tuning command. |
| AMD temperature needs two commands | Both must succeed. A partial response cannot establish the target. |
| AMD firmware acknowledges a request | Mini reports **Accepted · unverified**. The resulting target cannot be read back. |

## Optional reference comparison

By default, `.\Build.ps1` also compares Mini with a sibling Git checkout of Universal x86 Tuning Utility containing [commit 555d9de](https://github.com/JamesCJ60/Universal-x86-Tuning-Utility/tree/555d9dec2918dc26033724b68980782fe1f76005). Use `-Upstream` to specify another checkout directory. The script reads selected source files at that commit and runs them against simulated transports. It never launches the full application.

One [Coffee Lake-H fixture](../tests/upstream/IntelComparison.cs) starts with `0x000185DD`, requests `0xF34185DD` and receives the original value again. Both implementations reject the unchanged offset. This comparison checks how Mini handles a mismatch. The same trace cannot identify a BIOS lock, a Windows policy or an active firmware offset.
