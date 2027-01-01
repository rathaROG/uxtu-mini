#Requires -Version 5.1
# Run .\Uninstall.ps1 in 64-bit PowerShell as administrator. This closes Mini
# and removes its files, sign-in tasks, settings and recovery data across accounts.
# PawnIO stays installed.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$user = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not [Environment]::Is64BitProcess -or
    -not ([Security.Principal.WindowsPrincipal]::new($user)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Open 64-bit PowerShell as administrator and run .\Uninstall.ps1 again.'
}

$programFiles = [Environment]::GetFolderPath('ProgramFiles')
$folder = Join-Path $programFiles 'UXTU Mini'
$marker = Join-Path $folder '.uxtu-mini-install.json'
$exe = Join-Path $folder 'UXTU Mini.exe'
if (-not (Test-Path -LiteralPath $folder)) { Write-Host 'UXTU Mini is not installed.'; return }

function Assert-MiniRegularPath([string]$Path) {
    if ((Get-Item -LiteralPath $Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Unexpected link at $Path."
    }
}

$helper = Join-Path $PSScriptRoot 'MiniMaintenance.exe'
$checksum = Join-Path $PSScriptRoot 'MiniMaintenance.sha256'
foreach ($file in $helper, $checksum) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file. Extract the complete package." }
    Assert-MiniRegularPath $file
}
$expectedHash = [string](Get-Content -LiteralPath $checksum -Raw -Encoding UTF8)
if ($expectedHash -notmatch '\A[0-9A-F]{64}(?:\r?\n)?\z') { throw 'Invalid MiniMaintenance.sha256.' }
$expectedHash = $expectedHash.TrimEnd()

function Invoke-MiniMaintenance([string]$Command) {
    # Hold the verified file open for reading until this invocation exits.
    Assert-MiniRegularPath $helper
    $stream = [IO.File]::OpenRead($helper)
    try {
        if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -ne $expectedHash) {
            throw 'MiniMaintenance.exe failed verification. Extract a clean copy.'
        }
        $process = Start-Process -FilePath $helper -ArgumentList $Command -WindowStyle Hidden -Wait -PassThru
        if ($process.ExitCode -ne 0) {
            $hint = switch ($process.ExitCode) {
                5  { 'Run 64-bit PowerShell as administrator.' }
                87 { 'Run this script from the extracted ZIP package.' }
                default { 'Check the installation and close Mini before trying again.' }
            }
            if ($process.ExitCode -eq 1) {
                $hint += ' In Event Viewer > Windows Logs > Application, find UXTU Mini Setup (event ID 1001) and check Details > EventData.'
            }
            throw "Mini maintenance '$Command' failed (exit code $($process.ExitCode)). $hint"
        }
    }
    finally { $stream.Dispose() }
}

# Refuse to act on an unrecognized installation or an untrusted inventory.
Assert-MiniRegularPath $programFiles
foreach ($item in $folder, $marker) {
    Assert-MiniRegularPath $item
    $acl = Get-Acl -LiteralPath $item
    if ($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin 'S-1-5-32-544','S-1-5-18') {
        throw "Unexpected owner at $item. No changes were made."
    }
    if ($item -eq $folder -and -not $acl.AreAccessRulesProtected) {
        throw 'Installation directory protection changed. No changes were made.'
    }
}
$record = ConvertFrom-Json -InputObject (Get-Content -LiteralPath $marker -Raw -Encoding UTF8)
if ($record -isnot [pscustomobject] -or $record.Product -ne 'UXTU Mini' -or
    $record.Schema -ne 1 -or $record.Files -isnot [array]) {
    throw 'Unrecognized UXTU Mini inventory. No changes were made.'
}

# Validate all paths before deleting anything. Directory removal is never recursive.
$files = @{}
$seen = @{}
$directories = @{}
foreach ($entry in $record.Files) {
    if ($entry -isnot [pscustomobject] -or -not $entry.PSObject.Properties['Path'] -or
        -not $entry.PSObject.Properties['SHA256']) { throw 'Malformed inventory entry.' }
    $relative = $entry.Path
    if ($relative -isnot [string] -or $relative -match '[:\\*?"<>|\x00-\x1f]' -or
        $relative -match '(^|/)([.]*|[^/]*[. ])(/|$)' -or $entry.SHA256 -isnot [string] -or
        $entry.SHA256 -notmatch '^[0-9A-F]{64}\z' -or
        $relative -eq '.uxtu-mini-install.json') {
        throw "Invalid inventory entry '$relative'."
    }
    $path = [IO.Path]::GetFullPath((Join-Path $folder $relative))
    if (-not $path.StartsWith($folder + '\', [StringComparison]::OrdinalIgnoreCase) -or $seen.ContainsKey($path)) {
        throw "Unexpected path '$path'."
    }
    $seen[$path] = $true
    $parent = $folder
    foreach ($segment in $relative.Split('/')) {
        $parent = Join-Path $parent $segment
        if (-not (Test-Path -LiteralPath $parent)) { break }
        Assert-MiniRegularPath $parent
        if ($parent -ne $path) { $directories[$parent] = $true }
    }
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -eq $entry.SHA256) {
            $files[$path] = $true
        } else {
            Write-Warning "Keeping modified file $path."
        }
    }
}
if (-not $seen.ContainsKey($exe)) {
    throw 'Missing executable in the UXTU Mini inventory. No changes were made.'
}

Invoke-MiniMaintenance 'stop'

function Remove-MiniStartShortcut([string]$programs, [string]$folder, [string]$expectedHash) {
    $shortcut = Join-Path $programs 'UXTU Mini.lnk'
    if (-not $expectedHash -or -not (Test-Path -LiteralPath $shortcut -PathType Leaf)) { return }
    Assert-MiniRegularPath $programs
    Assert-MiniRegularPath $shortcut
    if ((Get-FileHash -LiteralPath $shortcut -Algorithm SHA256).Hash -eq $expectedHash) {
        $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
        $targets = (Join-Path $folder 'UXTU Mini.exe'), (Join-Path $folder 'MiniLauncher.exe')
        if ($link.TargetPath -in $targets -and -not $link.Arguments) { Remove-Item -LiteralPath $shortcut }
    }
}
Remove-MiniStartShortcut ([Environment]::GetFolderPath('CommonPrograms')) $folder $record.ShortcutSHA256

foreach ($path in $files.Keys) { Remove-Item -LiteralPath $path -Force }
Remove-Item -LiteralPath $marker
$directories[$folder] = $true
foreach ($directory in ($directories.Keys | Sort-Object Length -Descending)) {
    if ((Test-Path -LiteralPath $directory -PathType Container) -and
        -not (Get-ChildItem -LiteralPath $directory -Force | Select-Object -First 1)) {
        [IO.Directory]::Delete($directory, $false)
    }
}
if (Test-Path -LiteralPath $folder) { Write-Warning "Untracked or modified items remain in $folder." }
Invoke-MiniMaintenance 'cleanup'
Write-Host 'Removed Mini package files, sign-in tasks, settings and recovery data. PawnIO was left in place.'
