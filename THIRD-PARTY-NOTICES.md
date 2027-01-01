# UXTU Mini 0.2.1 · third-party notices

This inventory accompanies the personal Windows x64 build and its source. Keep the [root license](LICENSE) and the [license files](licenses/) with each package. The MSI is built with [WiX Toolset SDK 5.0.2](https://www.nuget.org/packages/WixToolset.Sdk/5.0.2). Public distribution still needs a review of corresponding source and redistribution terms, including the native Microsoft libraries.

## Universal x86 Tuning Utility

© UXTU Team 2020–2026. Mini is an independent modification of [Universal x86 Tuning Utility 26.4.0](https://github.com/JamesCJ60/Universal-x86-Tuning-Utility/tree/555d9dec2918dc26033724b68980782fe1f76005), led by JamesCJ60. The [GNU General Public License, version 3](LICENSE) accompanies this project. See the [original UXTU releases](https://github.com/JamesCJ60/Universal-x86-Tuning-Utility/releases).

On 30 December 2026, Mini contributors adapted CPU identification, AMD and Intel control paths, hardware access, tray behavior and performance monitoring. Mini uses a new WPF interface, a limited set of typed requests, manual validation and separate recovery state. UXTU's AMD driver wrapper also credits [ZenStates-Core](https://github.com/irusanov/ZenStates-Core) by irusanov ([GPLv3](https://github.com/irusanov/ZenStates-Core/blob/master/LICENSE)).

## PawnIO modules

Copyright © 2025 namazso and contributors. The included modules are libraries under [LGPL-2.1-or-later](licenses/PawnIO.Modules-COPYING.txt). The separate PawnIO Windows driver and installer are outside the Mini package.

Mini uses two unchanged files from [the pinned UXTU assets](https://github.com/JamesCJ60/Universal-x86-Tuning-Utility/tree/555d9dec2918dc26033724b68980782fe1f76005/Universal%20x86%20Tuning%20Utility/Assets). Both SHA-256 values match the files in [PawnIO.Modules release 0.2.12](https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.12). The accompanying license is the `COPYING` file from that release. The [source tree](https://github.com/namazso/PawnIO.Modules/tree/40a95f0c812b09f78e05b2d5aa4614cbcef67b0a) includes the module sources, build files and headers.

| Tuning module and source | SHA-256 |
| --- | --- |
| [AMD/PawnIO/RyzenSMU.bin](https://github.com/namazso/PawnIO.Modules/blob/40a95f0c812b09f78e05b2d5aa4614cbcef67b0a/RyzenSMU.p) | `301D9CA397108E09F31BFBD5AC4C9BB4F352A5DE68532C32DB3BA7DDCDE93450` |
| [Intel/PawnIO/IntelMSR.bin](https://github.com/namazso/PawnIO.Modules/blob/40a95f0c812b09f78e05b2d5aa4614cbcef67b0a/IntelMSR.p) | `30A5A302283DE1E080DFEE99E686ECA91D7E53E911095CB91A320FB961F1CE12` |

LibreHardwareMonitorLib 0.9.6 also embeds its own monitoring modules. All 12 embedded binaries in its Windows x64 .NET 10 assembly match [PawnIO.Modules 0.2.2](https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.2) by SHA-256. See the [matching sources](https://github.com/namazso/PawnIO.Modules/tree/e12a858d952461ee2e919897cacbff7f905fe370) and [monitoring library notices](licenses/LibreHardwareMonitor-NOTICES.txt). These include AMDFamily0F, AMDFamily10, AMDFamily17, IntelMSR, IsaBridgeEC, LpcACPIEC, LpcCrOSEC, LpcIO, RyzenSMU, SmbusI801, SmbusNCT6793 and SmbusPIIX4.

## NuGet dependencies

The source archive records exact versions and content hashes in `src/Mini.App/packages.lock.json`. The runtime file `UXTU Mini.deps.json` identifies the Windows assets selected for the build. The following tables use the package publishers' license declarations.

### Hardware monitoring

The four Mozilla Public License packages below are unmodified. Their package metadata identifies the linked source revisions.

| Package | Author or project | License |
| --- | --- | --- |
| [LibreHardwareMonitorLib 0.9.6](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/3d331e3370efb858411f19511373eff65a218701) · direct | LibreHardwareMonitor | [MPL 2.0](licenses/MPL-2.0.txt) · [notices](licenses/LibreHardwareMonitor-NOTICES.txt) |
| [BlackSharp.Core 1.0.7](https://github.com/Blacktempel/BlackSharp/tree/c70b735c6cec123ee8a046ac4a0bc6c606f52cf0) | Florian K. | [MPL 2.0](licenses/MPL-2.0.txt) |
| [DiskInfoToolkit 1.1.2](https://github.com/Blacktempel/DiskInfoToolkit/tree/25319eae5781e75bcf141e844ceab2afe94d40ea) | Florian K. | [MPL 2.0](licenses/MPL-2.0.txt) |
| [RAMSPDToolkit-NDD 1.4.2](https://github.com/Blacktempel/RAMSPDToolkit/tree/3b47b960e0830fef344624ad5e389675d5f0a1ce) | Florian K. | [MPL 2.0](licenses/MPL-2.0.txt) |
| [HidSharp 2.6.4](https://www.nuget.org/packages/HidSharp/2.6.4) | © 2010–2025 James F. Bellinger | [Apache 2.0](licenses/HidSharp-LICENSE.txt) |
| [Mono.Posix.NETStandard 1.0.0](https://www.nuget.org/packages/Mono.Posix.NETStandard/1.0.0) | Microsoft and Mono contributors | [Mono license file](licenses/Mono-LICENSE.txt) · [upstream](https://github.com/mono/mono/blob/main/LICENSE) |

### Microsoft packages

© Microsoft Corporation and .NET Foundation contributors. These NuGet packages declare the [MIT license](licenses/DotNet-MIT.txt). The native helpers and projection libraries are identified separately below.

| Package or group | Version | Upstream project or notices |
| --- | --- | --- |
| Microsoft.Diagnostics.Tracing.TraceEvent · direct | 3.2.3 | [PerfView](https://github.com/microsoft/perfview/tree/v3.2.3) |
| System.Management · direct | 10.0.9 | [Runtime notices](licenses/System-10-NOTICES.txt) |
| Microsoft.Diagnostics.NETCore.Client | 0.2.510501 | [Diagnostics](https://github.com/dotnet/diagnostics/tree/8c08c89a0643d31db91e119b1adb463be3e0ffe5) |
| Microsoft.Extensions.DependencyInjection, Microsoft.Extensions.DependencyInjection.Abstractions, Microsoft.Extensions.Logging, Microsoft.Extensions.Logging.Abstractions, Microsoft.Extensions.Options, Microsoft.Extensions.Primitives | 6.0.0 | [Extension library notices](licenses/Extensions-6-NOTICES.txt) |
| System.IO.Ports and runtime.native.System.IO.Ports | 10.0.3 | [Runtime notices](licenses/System-10-NOTICES.txt) |
| System.IO.FileSystem.AccessControl | 5.0.0 | [Access control notices](licenses/AccessControl-5-NOTICES.txt) |
| System.Reflection.TypeExtensions | 4.7.0 | [Reflection notices](licenses/TypeExtensions-4-NOTICES.txt) |

The lock file also includes 16 `runtime.<RID>.runtime.native.System.IO.Ports` packages at 10.0.3 for Android, Linux, Mac Catalyst and macOS. Those platform assets are excluded from Windows x64 output. Some compatibility references resolve to the installed or bundled .NET runtime.

## Windows components

- The self-contained build includes Microsoft.NETCore.App and Microsoft.WindowsDesktop.App for Windows x64. See the [.NET MIT license](licenses/DotNet-MIT.txt), [runtime notices](licenses/Runtime-10-NOTICES.txt), [WPF notices](licenses/WindowsDesktop-NOTICES.txt) and [Windows Forms notices](licenses/WindowsForms-NOTICES.txt). The build uses the [.NET 10.0.16 sources](https://github.com/dotnet/dotnet/tree/v10.0.16) for this notice set.
- [Microsoft.Windows.SDK.NET.Ref 10.0.22621.57](https://www.nuget.org/packages/Microsoft.Windows.SDK.NET.Ref/10.0.22621.57) supplies Microsoft.Windows.SDK.NET.dll and WinRT.Runtime.dll. Its metadata points to the [Windows SDK license terms](https://aka.ms/WinSDKLicenseURL).
- The [TraceEvent package](https://www.nuget.org/packages/Microsoft.Diagnostics.Tracing.TraceEvent/3.2.3) supplies FastSerialization, Dia2Lib, TraceReloggerLib and the x64 helpers KernelTraceControl.dll and msdia140.dll. Preserve applicable Microsoft notices and check the native components' redistribution terms before publishing.

