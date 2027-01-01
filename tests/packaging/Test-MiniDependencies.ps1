#Requires -Version 5.1
# Check both ordinary Release output and each fresh publish before packaging.
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $AppDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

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
