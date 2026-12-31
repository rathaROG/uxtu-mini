# Run in PowerShell with a local Git checkout and .NET 10 SDK.
# Builds a disposable, offline console project. No UI, command interpreter or PawnIO.
[CmdletBinding()]
param(
    [string] $Upstream = (Join-Path $PSScriptRoot '..\..\..\Universal-x86-Tuning-Utility'),
    [switch] $ReferenceOnly
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Upstream).Path
$commit = '555d9dec2918dc26033724b68980782fe1f76005'

function Read-UxtuReference([string] $path) {
    $spec = $commit + ':Universal x86 Tuning Utility/' + $path
    $lines = git --no-replace-objects -C $root cat-file blob $spec
    if ($LASTEXITCODE -ne 0) { throw "Cannot read $spec from $root" }
    return $lines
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
        @('using Universal_x86_Tuning_Utility.Scripts;') + $smu[26..604] + @('}') |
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
        'Scripts/Intel Backend/IntelTuningCommands.cs',
        'Scripts/Intel Backend/IntelRegisterTuning.cs'
    )) {
        Read-UxtuReference $path | Set-Content -LiteralPath ([IO.Path]::GetFileName($path)) -Encoding UTF8
    }

    # Extract the enum definitions and pure AMD branch from the pinned revision.
    # Skip Windows detection, registry access and hardware initialization.
    $amd = Read-UxtuReference 'Scripts/Family.cs'
    $family = $amd[12..67] -join [Environment]::NewLine
    $map = $amd[120..189] -join [Environment]::NewLine
    $margin = ((Read-UxtuReference 'Scripts/RyzenAdj_To_UXTU.cs')[298..304] -join [Environment]::NewLine).Replace('private static','public static')
    $builder = Get-Content -Raw -LiteralPath PresetCommandBuilder.cs
    $pattern = '(?s)public interface ICustomPresetCommandState\s*\{(.*?)\}[\r\n]+public sealed record'
    $state = [regex]::Match($builder, $pattern).Groups[1].Value
    if (!$state) { throw 'Cannot extract the reference preset interface.' }
    $state = $state.Replace(' { get; }',' { get; set; }')
    $state = $state.Replace('IntelAdvancedSettings { get; set; }','IntelAdvancedSettings { get; set; } = new Dictionary<string, string>();')
    $state = $state -replace '(Visibility \w+ \{ get; set; \})','$1 = Visibility.Collapsed;'
    $state = $state -replace '(?m)^    (\w+.*\{ get; set; \})','    public $1'
    @"
using Universal_x86_Tuning_Utility.Services;
using System.Windows;
namespace System.Windows { public enum Visibility { Visible, Hidden, Collapsed } }
$stub
public sealed class State : ICustomPresetCommandState { $state
$margin
}
$family
public static void Identify(int family, int model, string name) {
  FAM=RyzenFamily.Unknown; CPUFamily=family; CPUModel=model; CPUName=name;
  $map
}
}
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
