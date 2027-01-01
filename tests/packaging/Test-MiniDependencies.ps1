#Requires -Version 5.1
# Check both ordinary Release output and each fresh publish before packaging.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $AppDirectory,
    [string] $LauncherDirectory = $AppDirectory
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Check the manifests embedded in the actual apphosts, including fresh publishes.
function Test-MiniExecutionLevel([string] $path, [string] $level) {
    $image = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($path))
    $levels = [regex]::Matches($image, '<requestedExecutionLevel\s+level="([^"]+)"\s+uiAccess="false"\s*/>')
    if ($levels.Count -ne 1 -or $levels[0].Groups[1].Value -cne $level) {
        throw "Expected $level with uiAccess disabled in $path."
    }
}
Test-MiniExecutionLevel (Join-Path $LauncherDirectory 'MiniLauncher.exe') 'asInvoker'
Test-MiniExecutionLevel (Join-Path $AppDirectory 'UXTU Mini.exe') 'requireAdministrator'
Write-Output 'PASS Start launcher uses asInvoker and Mini requires administrator approval.'

# A CodeView record stores "RSDS", a 16-byte GUID, a 4-byte age and the PDB
# path. Read one character per byte so the offset holds even for binary data.
function Test-MiniDebugPath([string] $path) {
    $image = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($path))
    if ($image -match '(?s)RSDS.{20}[^\0]*[\\/][^\0]*\.pdb\0') {
        throw "Embedded PDB directory in $path."
    }
}
Test-MiniDebugPath (Join-Path $LauncherDirectory 'MiniLauncher.dll')
Test-MiniDebugPath (Join-Path $AppDirectory 'UXTU Mini.dll')
Test-MiniDebugPath (Join-Path $AppDirectory 'Mini.Core.dll')
Write-Output 'PASS Mini assemblies contain no embedded PDB directories.'

$excluded = 'Microsoft.Windows.SDK.NET.dll', 'WinRT.Runtime.dll', 'KernelTraceControl.dll', 'msdia140.dll'
$managed = 'Microsoft.Diagnostics.Tracing.TraceEvent.dll', 'Microsoft.Diagnostics.FastSerialization.dll',
    'Dia2Lib.dll', 'TraceReloggerLib.dll'

# The native TraceEvent helpers are copied into architecture-specific folders
# by NuGet build props and may never appear in the runtime dependency manifest.
foreach ($file in Get-ChildItem -LiteralPath $AppDirectory -Recurse -File -Force -Filter '*.dll') {
    if ($file.Name -in $excluded) { throw "Unexpected dependency in output: $($file.FullName)" }
}
$manifest = Get-Content -LiteralPath (Join-Path $AppDirectory 'UXTU Mini.deps.json') -Raw -Encoding UTF8
foreach ($name in $excluded) {
    if ($manifest.IndexOf($name, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        throw "Unexpected dependency in UXTU Mini.deps.json: $name"
    }
}
foreach ($name in $managed) {
    if (!(Test-Path -LiteralPath (Join-Path $AppDirectory $name) -PathType Leaf) -or
        $manifest.IndexOf($name, [StringComparison]::OrdinalIgnoreCase) -lt 0) {
        throw "Missing managed TraceEvent dependency: $name"
    }
}
Write-Output 'PASS Managed frame capture dependencies present without WinRT projections or native TraceEvent helpers.'
