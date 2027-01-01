# Run in PowerShell with a local Git checkout and .NET 10 SDK.
# Builds a disposable, offline console project. No UI, command interpreter or PawnIO.
[CmdletBinding()]
param(
    [string] $Upstream = (Join-Path $PSScriptRoot '..\..\..\Universal-x86-Tuning-Utility'),
    [switch] $ReferenceOnly
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Upstream).Path
$commit = '8069506e77641911105294c5135a6538c5b80095' # UXTU 27.1.0

function Read-UxtuReference([string] $path) {
    $spec = $commit + ':Universal x86 Tuning Utility/' + $path
    $lines = git --no-replace-objects -C $root cat-file blob $spec
    if ($LASTEXITCODE -ne 0) { throw "Cannot read $spec from $root" }
    return $lines -join [Environment]::NewLine
}

# Keep only pure reference code between named declarations. Never fall back to a
# whole source file if a boundary moves when updating the pinned revision.
function Get-UxtuSection([string] $source, [string] $from, [string] $until = '') {
    $start = $source.IndexOf($from, [StringComparison]::Ordinal)
    if ($start -lt 0) { throw "Missing reference declaration '$from'." }
    if (!$until) { return $source.Substring($start) }
    $end = $source.IndexOf($until, $start, [StringComparison]::Ordinal)
    if ($end -le $start) { throw "Missing reference boundary '$until' after '$from'." }
    return $source.Substring($start, $end - $start)
}

function Get-UxtuProperties([string] $source, [string] $name) {
    $pattern = '(?ms)^public interface ' + $name + '\b[^{]*\{(.*?)^\}'
    $properties = [regex]::Match($source, $pattern).Groups[1].Value
    if (!$properties) { throw "Cannot extract the reference interface '$name'." }
    return $properties
}

$parent = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\','/')
$leaf = 'UxtuMiniReference-' + [guid]::NewGuid().ToString('N')
$lab = (New-Item -ItemType Directory -Path (Join-Path $parent $leaf)).FullName
$cliHome = $env:DOTNET_CLI_HOME
$telemetry = $env:DOTNET_CLI_TELEMETRY_OPTOUT
$certificate = $env:DOTNET_GENERATE_ASPNET_CERTIFICATE
$noLogo = $env:DOTNET_NOLOGO
Push-Location -LiteralPath $lab
try {
    $env:DOTNET_CLI_HOME = $lab
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_NOLOGO = '1'
    # The temporary project normally lives outside the repository. Use Mini's
    # SDK selection for the comparison, preserving .NET 9 for the baseline alone.
    if (!$ReferenceOnly) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\..\global.json') -Destination $lab
    }
    $sdk = dotnet --version
    $major = ($sdk | Select-Object -Last 1).Split('.')[0]
    if ($LASTEXITCODE -ne 0 -or $major -notin '9','10') { throw 'Use the .NET 9 or 10 SDK.' }
    $mini = ''
    '<configuration><packageSources><clear /></packageSources></configuration>' |
        Set-Content -LiteralPath NuGet.Config -Encoding UTF8
    $stub = 'namespace RyzenSmu { public static class SMUCommands { public static bool UseHsmp => false; } }'
    if (!$ReferenceOnly) {
        if ($major -ne '10') { throw 'Use the .NET 10 SDK to compare Mini or -ReferenceOnly for the baseline.' }
        $core = (Resolve-Path (Join-Path $PSScriptRoot '..\..\src\Mini.Core')).Path
        dotnet build (Join-Path $core 'Mini.Core.csproj') --configuration Release --configfile NuGet.Config -p:NuGetAudit=false
        if ($LASTEXITCODE -ne 0) { throw 'Mini.Core build failed.' }
        Copy-Item (Join-Path $core 'bin\Release\net10.0\Mini.Core.dll') $lab
        $mini = '<ItemGroup><Reference Include="Mini.Core"><HintPath>Mini.Core.dll</HintPath></Reference></ItemGroup>'
        $stub = ''
        # Only the address tables. The classes in AmdComparison collect the routes in memory.
        $smu = Read-UxtuReference 'Scripts/AMD Backend/RyzenSmu.cs'
        $addresses = Get-UxtuSection $smu 'namespace RyzenSmu' 'static class SMUCommands'
        @('using Universal_x86_Tuning_Utility.Scripts;', $addresses, '}') |
            Set-Content -LiteralPath Addresses.cs -Encoding UTF8
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'AmdComparison.cs') -Destination $lab
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'IntelComparison.cs') -Destination $lab
    }
    Write-Output "Upstream $commit on .NET $major with simulated registers"
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net$major.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  $mini
</Project>
"@ | Set-Content -LiteralPath Reference.csproj -Encoding UTF8

    foreach ($path in @(
        'Services/PresetCommandBuilder.cs',
        'Scripts/AMD Backend/RyzenManualTuning.cs',
        'Scripts/AMD Backend/Smu8Commands.cs',
        'Scripts/AMD Backend/Smu8Margin.cs',
        'Scripts/Intel Backend/IntelTuningCommands.cs',
        'Scripts/Intel Backend/IntelRegisterTuning.cs'
    )) {
        Read-UxtuReference $path | Set-Content -LiteralPath ([IO.Path]::GetFileName($path)) -Encoding UTF8
    }

    # Replace live CPU detection with fixture inputs. Keep upstream's actual
    # signature decoder, family mappings and desktop/APU classification.
    $amd = Read-UxtuReference 'Scripts/Family.cs'
    $family = Get-UxtuSection $amd 'namespace Universal_x86_Tuning_Utility.Scripts' 'public static void setCpuFamily('
    $decoder = Get-UxtuSection $amd 'internal static (int Family, int Model, int Stepping) DecodeSignature('
    @"
$family
        public static void Identify(int family, int model, string name)
        {
            CPUFamily = family;
            CPUModel = model;
            CPUName = name;
            FAM = IdentifyAmd(family, model, name);
            TYPE = AmdProcessorType(FAM);
        }
        $decoder
"@ | Set-Content -LiteralPath Family.cs -Encoding UTF8

    $translator = Read-UxtuReference 'Scripts/RyzenAdj_To_UXTU.cs'
    $margin = Get-UxtuSection $translator 'private static uint ConvertHsmpPsmMargin(' 'private static void ADLX('
    $margin = $margin.Replace('private static', 'public static')

    # The preset state inherits the scaling options. Include the command formatter
    # but omit the parser and the graphics subsystem.
    $options = Read-UxtuReference 'Services/SuperResolutionOptions.cs'
    $scaling = Get-UxtuSection $options 'namespace Universal_x86_Tuning_Utility.Services;' 'internal static SuperResolutionProfile Parse('
    @($scaling, '}') | Set-Content -LiteralPath SuperResolutionOptions.cs -Encoding UTF8
    $builder = Get-Content -Raw -LiteralPath PresetCommandBuilder.cs
    $state = (Get-UxtuProperties $builder 'ICustomPresetCommandState') + (Get-UxtuProperties $scaling 'ISuperResolutionState')
    $state = $state.Replace(' { get; }',' { get; set; }')
    $state = $state.Replace('IntelAdvancedSettings { get; set; }','IntelAdvancedSettings { get; set; } = new Dictionary<string, string>();')
    $state = $state.Replace('SuperResolution { get; set; }','SuperResolution { get; set; } = new();')
    $state = $state -replace '(Visibility \w+ \{ get; set; \})','$1 = Visibility.Collapsed;'
    $state = $state -replace '(?m)^    (\w+.*\{ get; set; \})','    public $1'
    @"
using Universal_x86_Tuning_Utility.Services;
using System.Windows;
namespace System.Windows { public enum Visibility { Visible, Hidden, Collapsed } }
namespace Universal_x86_Tuning_Utility.Services
{
    internal static class AutomationCommands
    {
        public static bool IsSupportedRaw(string name, string value) =>
            throw new InvalidOperationException("Raw automation is outside the reference harness.");
    }
}
$stub
public sealed class State : ICustomPresetCommandState { $state
$margin
}
"@ | Set-Content -LiteralPath Stubs.cs -Encoding UTF8
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ReferenceCases.cs') -Destination $lab
    if (!$ReferenceOnly) {
        Add-Content -LiteralPath ReferenceCases.cs -Value "AmdComparison.Run(); IntelComparison.Run();"
    }
    dotnet run --project Reference.csproj --configuration Release
    if ($LASTEXITCODE -ne 0) { throw 'Reference assertions or build failed.' }
}
finally {
    Pop-Location
    $env:DOTNET_CLI_HOME = $cliHome
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = $telemetry
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = $certificate
    $env:DOTNET_NOLOGO = $noLogo
    $target = Get-Item -LiteralPath $lab
    if ($target.Parent.FullName -eq $parent -and $target.Name -eq $leaf -and
        !($target.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $target.FullName -Recurse -Force
    }
}
