#Requires -Version 5.1
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination, [switch]$Test)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# Use Windows' in-box compiler and framework. The helper is independent of
# the desktop runtime files that setup is about to replace or remove.
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$flags = @('/nologo','/platform:x64','/optimize+','/warnaserror+','/utf8output',
    '/r:Microsoft.CSharp.dll','/r:System.Runtime.Serialization.dll','/r:System.Xml.dll')
$inputs = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Maintenance') -File -Filter '*.cs' | ForEach-Object { $_.FullName })
$root = [IO.Directory]::CreateDirectory($Destination).FullName
if ($Test) {
    $cases = Join-Path $PSScriptRoot '..\tests\packaging'
    $inputs = @($inputs | Where-Object { [IO.Path]::GetFileName($_) -ne 'Program.cs' })
    $inputs += Get-ChildItem -LiteralPath $cases -File -Filter '*.cs' | ForEach-Object { $_.FullName }
    $target = Join-Path $root 'MaintenanceTests.exe'
    & $compiler @flags /target:exe "/out:$target" @inputs
    if ($LASTEXITCODE) { throw 'Maintenance fixture compilation failed.' }
    & $target
    if ($LASTEXITCODE) { throw 'Maintenance fixture tests failed.' }
} else {
    $target = Join-Path $root 'MiniMaintenance.exe'
    & $compiler @flags /target:winexe "/out:$target" @inputs
    if ($LASTEXITCODE) { throw 'Maintenance helper compilation failed.' }
    (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash |
        Set-Content -LiteralPath (Join-Path $root 'MiniMaintenance.sha256') -Encoding ASCII
}
