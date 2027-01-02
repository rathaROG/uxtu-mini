# UXTU Mini hardware support

Mini checks CPU voltage and maximum temperature independently. A laptop may offer temperature control while voltage is unavailable. The overlay can still display available sensors when both tuning controls are unavailable.

**Settings → Device → Show details** shows the CPU family and model in hexadecimal. For example, `Family 6h · Model BDh` corresponds to `06_BD` in the [offline catalog](hardware-results.md). On AMD, match the full Ryzen product name as well. The ranges below describe what Mini can request. The manufacturer may impose tighter limits, and no setting is guaranteed stable.

| Platform | Temperature target | Voltage control | How Mini checks a request |
| --- | --- | --- | --- |
| Intel | 31 model IDs | Flat Core and Cache offsets on 26 model IDs | Compares the selected register fields with the requested values |
| AMD Ryzen | 454 product names | All-core Curve Optimizer on 166 candidate products | Checks firmware acknowledgements without reading the targets back |

The counts come from software rules exercised in [offline tests](hardware-results.md). They do not measure physical device compatibility.

## How Mini decides which controls to show

1. [CpuDetection](../src/Mini.Core/CpuDetection.cs) decodes the vendor, family, model, stepping and brand from CPUID. [SystemInfo](../src/Mini.App/Platform/SystemInfo.cs) selects the adapter. A development copy outside the protected Program Files directory runs in monitoring mode.
2. The [controls refresh](../src/Mini.App/MainWindow.xaml.cs) checks [PawnIO availability](../src/Mini.App/Platform/PawnStatus.cs), recovery history and competing tuners. An open driver handle alone cannot establish that the processor accepts tuning. The [module loader](../src/Mini.Core/Intel/PawnModule.cs) checks the length and SHA-256 digest of the bundled IntelMSR or RyzenSMU module before passing it to PawnIO.
3. Each adapter returns a [range and availability reason](../src/Mini.Core/Contracts.cs) for Core, Cache and temperature. Intel probes accessible fields independently. AMD checks the product rules and module access without sending a test command.
4. On Apply, [TuningSession](../src/Mini.Core/TuningSession.cs) checks the selected temperature and voltage separately and records the request in the [write journal](../src/Mini.App/Platform/SessionJournal.cs) before tuning. Temperature runs first, then Core and Cache on Intel or the all-core curve on AMD. A known failure affects that control only. An uncertain reply stops all further writes. See [result interpretation](hardware-results.md#interpret-results) for how Mini handles incomplete replies.

## Intel

Mini matches the decoded CPUID display model for vendor `GenuineIntel`, family `06`. All 37 model IDs below are hexadecimal. Product names help identify the platform, but Mini uses the model ID to select the controls.

| Model IDs | Product family | Temperature offset field | Core and Cache |
| --- | --- | --- | --- |
| B5 | Core Ultra 200U, Arrow Lake U | [6 bits](https://cdrdv2-public.intel.com/842704/842704-002.pdf#page=135) | Unavailable |
| BD | Core Ultra 200V, Lunar Lake | [6 bits](https://cdrdv2-public.intel.com/829568/829568-004.pdf#page=128) | Unavailable |
| CC | Core Ultra Series 3, Panther Lake | [6 bits](https://cdrdv2-public.intel.com/872188/872188-002.pdf#page=137) | Unavailable |
| D5 | Core Series 3, Wildcat Lake | [6 bits](https://www.mouser.com/pdfDocs/913965_0012.pdf#page=115) | Unavailable |
| BE | Alder Lake-N and Twin Lake | [6 bits](https://cdrdv2-public.intel.com/759603/759603-002.pdf#page=134) | Unavailable |
| 66, 7D, 7E, 8A, 96, 9C | Cannon Lake, Ice Lake, Lakefield, Elkhart Lake and Jasper Lake | 6 bits | Unavailable |
| AA, AC, C5, C6 | Meteor Lake and Arrow Lake H/HX/S | 7 bits | If accessible |
| 3D, 47, 4E, 5E, 8C, 8D, 8E, 97, 9A, 9E, A5, A6, A7, B7, BA, BF | Broadwell and other client models | 6 bits | If accessible |
| 3C, 3F, 45, 46, 4F, 56 | Selected Haswell and Broadwell models | Unavailable | If accessible |

The [model table](../src/Mini.Core/Intel/IntelModels.cs) uses [Intel’s processor mapping](https://www.intel.com/content/www/us/en/developer/topic-technology/software-security-guidance/trusted-computing-base-recovery-attestation.html), [Intel SDM volume 4, table 2-1](https://cdrdv2-public.intel.com/929363/335592-093-sdm-vol-4.pdf#page=11), the [Linux x86 family IDs](https://github.com/torvalds/linux/blob/8dcef8882aad8f1b8668d1c39968cde99312aa3c/arch/x86/include/asm/intel-family.h) and the [Intel TCC table](https://github.com/torvalds/linux/blob/8dcef8882aad8f1b8668d1c39968cde99312aa3c/drivers/thermal/intel/intel_tcc.c#L33-L110). Unknown models have no default register width.

### Temperature

Mini reads the Thermal Control Circuit (TCC) configuration. The processor must report that the offset is programmable in MSR `0xCE` bit 30. Firmware must leave the lock in MSR `0x1A2` bit 31 clear. Bits 23–16 of `0x1A2` supply the factory reference, which Mini accepts only within 40–127 °C.

Mini allows targets from the higher of 40 °C and the reference minus 63 °C up to the reference itself. The 63 °C offset limit applies even to seven-bit fields. On B5, BD, CC and D5, the product datasheets and the wider [SDM register layout](https://cdrdv2-public.intel.com/929363/335592-093-sdm-vol-4.pdf#page=454) agree only when bit 30 of `0x1A2` is clear. Mini rejects an ambiguous value and reports an unknown result if that bit appears after a write.

Mini preserves the time window and unrelated bits, checks for changes before dispatch and verifies the reference and offset afterward. A nonzero time window can average readings, so a sensor may briefly exceed the requested throttling target.

### Voltage and sensors

[Mini’s Intel adapter](../src/Mini.Core/Intel/IntelAdapter.cs) supports flat offsets from −250 to 0 mV. It does not expose per-ratio voltage curves. **Link cache** appears when both domains are accessible. If only one responds, the editor names that domain. A temperature-only request validates and applies only temperature, even on models with both controls. A general controls refresh also checks supported voltage domains.

The [register code](../src/Mini.Core/Intel/IntelRegisters.cs) sends queries through MSR `0x150` using command `0x10`. Command `0x11` requests a change. Core uses domain 0 and Cache uses domain 2. Temperature-only models never use this mailbox. Mini compares the exact signed 11-bit offset in bits 31–21 of the reply. Two offsets can round to the same whole mV while differing by one hardware step.

Under **Show details**, **Latest Intel check** shows two 64-bit mailbox values from the latest probe. The first is the mailbox state before the query and may belong to another operation. The second is the reply. **Last request** can show three 32-bit values for a voltage operation, labeled **before**, **requested** and **read back**. A zero offset in a reply cannot establish what the BIOS configured or why a request failed.

When [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/v0.9.6/LibreHardwareMonitorLib/Hardware/Cpu/IntelCpu.cs#L204-L223) has no temperature for a temperature-only model, Mini checks CPUID leaf 6 EAX bit 6. If available, it reads [package thermal status](https://cdrdv2-public.intel.com/929363/335592-093-sdm-vol-4.pdf#page=34) via [PawnIO IntelMSR](https://github.com/namazso/PawnIO.Modules/blob/40a95f0c812b09f78e05b2d5aa4614cbcef67b0a/IntelMSR.p#L71-L102). The sensor subtracts the distance reported by `0x1B1` from the factory reference. A locked target can still have a temperature reading. Empty or implausible replies yield a dash.

## AMD Ryzen

Mini matches the complete product name, including suffixes such as HX, PRO and GE, against the [Ryzen product table](../src/Mini.Core/Amd/AmdSkuTable.cs). The [CPUID family and model](../src/Mini.Core/Amd/AmdPlatform.cs) must also select an allowed platform, and [PawnIO RyzenSMU](https://github.com/namazso/PawnIO.Modules/blob/40a95f0c812b09f78e05b2d5aa4614cbcef67b0a/RyzenSMU.p#L95-L173) must recognize the processor. The software catalog excludes aliases `17_12` and `19_3F` absent from the bundled module.

| CPUID family and model (hex) | Platform | Examples |
| --- | --- | --- |
| 1A_20, 1A_24 | Strix Point | AI 9 HX 370, AI 9 365, AI 9 HX 470/475 |
| 1A_60, 1A_68 | Krackan Point variants | AI 7 350/450, AI 5 330/435 and AM5 G/GE variants |
| 1A_70 | Strix Halo | AI Max 390, AI Max+ 395, AI Max+ PRO 495 |
| 1A_44 | Fire Range or Granite Ridge | 9955HX, 9955HX3D, 9850X3D, 9950X3D2 |
| 19_74, 19_75, 19_78, 19_7C | Phoenix and Hawk Point variants | 7840U, 8845HS, Ryzen 200, desktop 8000G |
| 19_61 | Dragon Range or Raphael | 7945HX3D, 8945HX, 7800X3D |
| 19_50 | Cezanne and Barcelo | 5800H, 7730U |
| 19_44 | Rembrandt | 6800H, 7735HS |
| 19_21 | Vermeer | 5600X, 5800X3D |
| 17_71 | Matisse | 3600, 3950X |
| 17_60, 17_68 | Renoir and Lucienne | 4800H, 5700U |
| 17_11, 17_18, 17_20 | Raven Ridge, Picasso and Dali | 2500U, 3500U, 3250U |
| 17_01, 17_08 | Summit Ridge and Pinnacle Ridge | 1700, 2600 |

Public CPUID examples include [AI 9 465](https://browser.geekbench.com/v6/cpu/19403997), [AI 7 450](https://browser.geekbench.com/v6/compute/6868149), [AI 5 430](https://browser.geekbench.com/v6/compute/6955006), [Gorgon Halo](https://browser.geekbench.com/v7/gpu/487148) and [desktop Phoenix](https://browser.geekbench.com/v6/cpu/8875914). Some secondary family assignments are inferred from a shared die and command path. A CPUID match alone cannot establish that a specific product shipped or that it supports tuning.

### Limits and firmware replies

Mini uses whole-degree ceilings from **Max. Operating Temperature (Tjmax)** in [AMD Processor Specifications](https://www.amd.com/en/products/specifications/processors.html). For example, the Ryzen 9 PRO 6950HS ceiling rounds down from 94.99 °C to 94 °C. The range starts at 60 °C and cannot exceed the lower of the product ceiling and the platform cap of 95 °C for desktop routes or 105 °C for mobile routes. Products without a matching documented ceiling remain monitoring-only.

[Curve Optimizer eligibility](../src/Mini.Core/Amd/AmdLimits.cs) depends on the platform command and product exclusions. AMD lists different support for [AI 7 450](https://www.amd.com/en/products/processors/laptop/ryzen/ai-400-series/amd-ryzen-ai-7-450.html), [AI 7 450G](https://www.amd.com/en/products/processors/desktops/ryzen/ai-400-series/amd-ryzen-ai-7-450g.html) and [AI 9 HX 475](https://www.amd.com/en/products/processors/laptop/ryzen/ai-400-series/amd-ryzen-ai-9-hx-475.html). Mini offers recognized PRO products temperature control only. Eligible products use −50 to 0 all-core steps. These units do not convert directly to millivolts.

For example, the Ryzen 9 9955HX matches Fire Range at `1A_44`. Mini offers 60–100 °C and −50 to 0 all-core steps. The Ryzen 9 9950X shares the CPUID but follows the Granite Ridge desktop route with a 95 °C ceiling. Neither exposes a separate Cache offset.

The [AMD adapter](../src/Mini.Core/Amd/AmdAdapter.cs) distinguishes a required secondary command from an alternate command. Fire Range requires both Tctl and cHTC for one temperature target. If only Tctl succeeds, Mini cannot treat the new limit as accepted. A definite rejection still allows an independent curve request. An explicit **Busy** reply can wait for the [next interval](state.md#periodic-reapply). An alternate route is tried only when the first command returns **Unknown command** (`0xFE`) and that route defines an alternate. A lost reply never triggers this fallback.

The **Accepted** badge means firmware acknowledged the request. The field note can show **Last sent … · unverified**. Mini cannot confirm that AMD enforced the target or that the system is stable.
