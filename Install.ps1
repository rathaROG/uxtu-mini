#Requires -Version 5.1
# Extract the complete developer ZIP. Open 64-bit PowerShell as administrator
# in the extracted folder and run .\Install.ps1. Keep Uninstall.ps1 for removal.
# The package includes a maintenance helper for ZIP upgrades. Hashes check for
# incomplete copies, so only use a package you built or trust.
# .\Install.ps1 -VerifyOnly checks the extracted payload without elevation or
# installation and returns the number of unique application files verified.
# For an existing ZIP install, -Upgrade keeps Mini data and sign-in tasks.
# -CleanInstall removes Mini data and sign-in tasks across accounts after
# installation completes. Both options leave PawnIO installed.
[CmdletBinding()]
param([switch]$VerifyOnly, [switch]$Upgrade, [switch]$CleanInstall)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (($Upgrade -and $CleanInstall) -or ($VerifyOnly -and ($Upgrade -or $CleanInstall))) {
    throw 'Choose only one of -VerifyOnly, -Upgrade or -CleanInstall.'
}
if (-not $VerifyOnly) {
    $user = [Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not [Environment]::Is64BitProcess -or
        -not ([Security.Principal.WindowsPrincipal]::new($user)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Open 64-bit PowerShell as administrator and run .\Install.ps1 again.'
    }
}

$source = Join-Path $PSScriptRoot 'app'
$manifest = Join-Path $PSScriptRoot 'app-files.json'
if (-not (Test-Path -LiteralPath $manifest -PathType Leaf) -or -not (Test-Path -LiteralPath $source -PathType Container)) {
    throw 'Run this script from the extracted developer ZIP containing app-files.json and the app folder.'
}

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
        if ($Command -eq 'verify') { return }
        $process = Start-Process -FilePath $helper -ArgumentList $Command -WindowStyle Hidden -Wait -PassThru
        if ($process.ExitCode -ne 0) {
            $hint = switch ($process.ExitCode) {
                5  { 'Run 64-bit PowerShell as administrator.' }
                87 { 'Run this script from the extracted ZIP package.' }
                default {
                    if ($Command -eq 'prepare') {
                        'Check for modified or unrelated files. To upgrade an MSI installation, run the new MSI directly.'
                    } else { 'Check the installation and close Mini before trying again.' }
                }
            }
            if ($process.ExitCode -eq 1) {
                $hint += ' In Event Viewer > Windows Logs > Application, find UXTU Mini Setup (event ID 1001) and check Details > EventData.'
            }
            throw "Mini maintenance '$Command' failed (exit code $($process.ExitCode)). $hint"
        }
    }
    finally { $stream.Dispose() }
}

Invoke-MiniMaintenance 'verify'
Assert-MiniRegularPath $manifest
Assert-MiniRegularPath $source
# Windows PowerShell 5.1 emits a JSON array as one pipeline item. Assign it
# directly so wrapping the pipeline in @() cannot create a nested array.
$files = ConvertFrom-Json -InputObject (Get-Content -LiteralPath $manifest -Raw -Encoding UTF8)
if ($files -isnot [array] -or $files.Count -eq 0) { throw 'Expected an array of package files.' }
$seen = @{}
foreach ($entry in $files) {
    if ($entry -isnot [pscustomobject] -or -not $entry.PSObject.Properties['Path'] -or
        -not $entry.PSObject.Properties['SHA256']) { throw 'Malformed package entry.' }
    $relative = $entry.Path
    if ($relative -isnot [string] -or $relative -match '[:\\*?"<>|\x00-\x1f]' -or
        $relative -match '(^|/)([.]*|[^/]*[. ])(/|$)' -or $entry.SHA256 -isnot [string] -or
        $entry.SHA256 -notmatch '^[0-9A-F]{64}\z' -or
        $relative -eq '.uxtu-mini-install.json' -or $seen.ContainsKey($relative)) {
        throw "Invalid package entry '$relative'."
    }
    $seen[$relative] = $entry.SHA256
}
foreach ($required in 'UXTU Mini.exe','UXTU Mini.dll','UXTU Mini.runtimeconfig.json','UXTU Mini.deps.json',
    'MiniLauncher.exe','MiniLauncher.dll','MiniLauncher.runtimeconfig.json','MiniLauncher.deps.json',
    'Assets/Intel/PawnIO/IntelMSR.bin','Assets/AMD/PawnIO/RyzenSMU.bin') {
    if (-not $seen.ContainsKey($required)) { throw "Missing $required in the package." }
}

# Walk one level at a time so PowerShell 5.1 never follows a directory junction.
# Require both sets to match before creating any installation files.
$verified = @{}
function Test-MiniPayload([string]$Directory) {
    foreach ($item in Get-ChildItem -LiteralPath $Directory -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Unexpected link at $($item.FullName)."
        }
        if ($item.PSIsContainer) {
            Test-MiniPayload $item.FullName
            continue
        }
        $relative = $item.FullName.Substring($source.Length + 1).Replace('\','/')
        if (-not $seen.ContainsKey($relative) -or $verified.ContainsKey($relative)) {
            throw "Unexpected package file '$relative'."
        }
        if ((Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -ne $seen[$relative]) {
            throw "Package file '$relative' failed verification. Extract a clean copy."
        }
        $verified[$relative] = $true
    }
}
Test-MiniPayload $source
foreach ($relative in $seen.Keys) {
    if (-not $verified.ContainsKey($relative)) { throw "Missing package file '$relative'." }
}
if ($VerifyOnly) { return $verified.Count }

$programFiles = [Environment]::GetFolderPath('ProgramFiles')
$folder = Join-Path $programFiles 'UXTU Mini'
$previous = Join-Path $programFiles 'UXTU Mini.previous-zip'
$leaf = 'UXTU Mini.stage-' + [guid]::NewGuid().ToString('N')
$stage = Join-Path $programFiles $leaf
$inventory = '.uxtu-mini-install.json'
$marker = Join-Path $stage $inventory
$exe = Join-Path $folder 'UXTU Mini.exe'
$admin = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
Assert-MiniRegularPath $programFiles
if (Test-Path -LiteralPath $folder) { Assert-MiniRegularPath $folder }

# Validate all package files before asking. An unattended run always preserves
# settings unless the caller explicitly requests a clean install.
if (-not $Upgrade -and -not $CleanInstall) {
    $machineData = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'UXTU Mini'
    $userData = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'UXTU Mini'
    $existing = (Test-Path -LiteralPath $exe) -or (Test-Path -LiteralPath (Join-Path $folder $inventory)) -or
        (Test-Path -LiteralPath $previous) -or (Test-Path -LiteralPath $machineData) -or (Test-Path -LiteralPath $userData)
    if ($existing) {
        $interactive = [Environment]::UserInteractive -and
            -not ($Host.Name -eq 'ConsoleHost' -and [Console]::IsInputRedirected) -and
            -not ([Environment]::GetCommandLineArgs() -match '^[-/]NonI\w*$')
        if ($interactive) {
            $options = [System.Management.Automation.Host.ChoiceDescription[]]@(
                [System.Management.Automation.Host.ChoiceDescription]::new('&1 Upgrade')
                [System.Management.Automation.Host.ChoiceDescription]::new('&2 Clean install')
                [System.Management.Automation.Host.ChoiceDescription]::new('&3 Cancel')
            )
            $message = 'Upgrade keeps Mini settings and sign-in tasks. Clean install removes Mini settings, ' +
                'sign-in tasks and recovery data for all users. PawnIO stays installed.'
            $choice = $Host.UI.PromptForChoice('UXTU Mini setup', $message, $options, 0)
            if ($choice -eq 1) { $CleanInstall = $true }
            elseif ($choice -ne 0) { Write-Host 'Installation cancelled. No changes were made.'; return }
        } else {
            Write-Host 'Upgrading with existing settings and sign-in tasks.'
        }
    }
}

# The directory is new. Give ordinary users read/execute only, including children.
$acl = [Security.AccessControl.DirectorySecurity]::new()
$acl.SetAccessRuleProtection($true, $false)
$acl.SetOwner($admin)
foreach ($sid in 'S-1-5-32-544','S-1-5-18','S-1-5-32-545') {
    $principal = [Security.Principal.SecurityIdentifier]::new($sid)
    $rights = if ($sid -eq 'S-1-5-32-545') { 'ReadAndExecute' } else { 'FullControl' }
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $principal, $rights, 'ContainerInherit, ObjectInherit', 'None', 'Allow'))
}

function Set-MiniFileOwner([string]$Path) {
    $security = Get-Acl -LiteralPath $Path
    $security.SetOwner($admin)
    Set-Acl -LiteralPath $Path -AclObject $security
}

function Assert-MiniStage {
    $directory = Get-Item -LiteralPath $stage -Force
    if (-not $directory.PSIsContainer -or $directory.Name -cne $leaf -or
        $directory.Parent.FullName -ne $programFiles -or
        ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected installation staging path.'
    }
}

# Only remove the directory this invocation created. Check each child for
# links explicitly because Windows PowerShell 5.1 may traverse junctions.
function Remove-MiniStage([string]$Directory) {
    foreach ($item in Get-ChildItem -LiteralPath $Directory -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Unexpected link at $($item.FullName)."
        }
        if ($item.PSIsContainer) { Remove-MiniStage $item.FullName }
        else { Remove-Item -LiteralPath $item.FullName -Force }
    }
    [IO.Directory]::Delete($Directory, $false)
}

$programs = [Environment]::GetFolderPath('CommonPrograms')
$shortcut = Join-Path $programs 'UXTU Mini.lnk'
function Get-MiniPreviousShortcutHash([string]$previous, [string]$inventory, [string]$shortcut) {
    if (-not (Test-Path -LiteralPath $previous -PathType Container) -or
        -not (Test-Path -LiteralPath $shortcut -PathType Leaf)) { return }
    Assert-MiniRegularPath $previous
    $oldMarker = Join-Path $previous $inventory
    Assert-MiniRegularPath $oldMarker
    $old = ConvertFrom-Json -InputObject (Get-Content -LiteralPath $oldMarker -Raw -Encoding UTF8)
    if ($old.Product -ne 'UXTU Mini' -or $old.Schema -ne 1 -or
        -not $old.PSObject.Properties['ShortcutSHA256'] -or $old.ShortcutSHA256 -isnot [string] -or
        $old.ShortcutSHA256 -notmatch '^[0-9A-F]{64}\z') { return }
    Assert-MiniRegularPath $shortcut
    if ((Get-FileHash -LiteralPath $shortcut -Algorithm SHA256).Hash -eq $old.ShortcutSHA256) {
        return $old.ShortcutSHA256
    }
}

# WScript.Shell cannot set System.AppUserModel.ID. Use the link's own property
# handler so a generated Shell ID cannot be mistaken for an explicit one.
function Initialize-MiniShortcutStore {
    if ('UxtuMini.ShortcutStore' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace UxtuMini
{
    public static class ShortcutStore
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Key { public Guid Format; public uint Id; }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        struct PropVariant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public IntPtr Text;
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            void GetCount(out uint count);
            void GetAt(uint index, out Key key);
            void GetValue(ref Key key, out PropVariant value);
            void SetValue(ref Key key, ref PropVariant value);
            void Commit();
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
        static extern void SHGetPropertyStoreFromParsingName(string path, IntPtr context, uint flags,
            ref Guid iid, out IPropertyStore store);
        [DllImport("ole32.dll")]
        static extern int PropVariantClear(ref PropVariant value);

        // Read unless a new ID was supplied for a staged shortcut.
        public static string AppId(string path, string newId = null)
        {
            const uint GPS_HANDLERPROPERTIESONLY = 1, GPS_READWRITE = 2;
            const ushort VT_LPWSTR = 31;
            var key = new Key { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
            Guid iid = typeof(IPropertyStore).GUID;
            IPropertyStore store;
            SHGetPropertyStoreFromParsingName(path, IntPtr.Zero,
                newId == null ? GPS_HANDLERPROPERTIESONLY : GPS_READWRITE, ref iid, out store);
            var value = new PropVariant();
            try
            {
                if (newId == null)
                {
                    store.GetValue(ref key, out value);
                    if (value.Type == 0) return null;
                    if (value.Type != VT_LPWSTR) throw new InvalidOperationException("Unexpected shortcut ID type.");
                    return Marshal.PtrToStringUni(value.Text);
                }
                value.Type = VT_LPWSTR;
                value.Text = Marshal.StringToCoTaskMemUni(newId);
                store.SetValue(ref key, ref value);
                store.Commit();
                return newId;
            }
            finally
            {
                PropVariantClear(ref value);
                Marshal.ReleaseComObject(store);
            }
        }
    }
}
'@
}

function Set-MiniStartShortcut([string]$programs, [string]$folder, [string]$previousHash) {
    Assert-MiniRegularPath $programs
    $path = Join-Path $programs 'UXTU Mini.lnk'
    $launcher = Join-Path $folder 'MiniLauncher.exe'
    $appId = 'UXTUMini.Desktop'
    $replace = Test-Path -LiteralPath $path
    if ($replace) {
        # A previous ZIP install can own either a direct link or a launcher link.
        if (-not $previousHash -or -not (Test-Path -LiteralPath $path -PathType Leaf)) { return }
        Assert-MiniRegularPath $path
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $previousHash) { return }
        $existing = (New-Object -ComObject WScript.Shell).CreateShortcut($path)
        if ($existing.Arguments -or $existing.TargetPath -notin $launcher, (Join-Path $folder 'UXTU Mini.exe')) { return }
        $existingId = [UxtuMini.ShortcutStore]::AppId($path)
        if ($existingId -and $existingId -cne $appId) { return }
        if ($existing.TargetPath -eq $launcher -and $existingId -ceq $appId) { return $previousHash }
    }

    $temporary = Join-Path $programs ('UXTU Mini.stage-' + [guid]::NewGuid().ToString('N') + '.lnk')
    if (Test-Path -LiteralPath $temporary) { throw 'Unexpected temporary shortcut.' }
    try {
        $link = (New-Object -ComObject WScript.Shell).CreateShortcut($temporary)
        $link.TargetPath = $launcher
        $link.WorkingDirectory = $folder
        $link.Description = 'UXTU Mini'
        $link.Save()
        [void][UxtuMini.ShortcutStore]::AppId($temporary, $appId)
        if ([UxtuMini.ShortcutStore]::AppId($temporary) -cne $appId) { throw 'Could not save the Start shortcut ID.' }
        $hash = (Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash
        if ($replace) {
            # Recheck ownership after staging, then replace the old link atomically.
            Assert-MiniRegularPath $path
            if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $previousHash) { return }
            [IO.File]::Replace($temporary, $path, [System.Management.Automation.Language.NullString]::Value)
        } else {
            # Refuse to overwrite a shortcut that appeared since the check.
            [IO.File]::Move($temporary, $path)
        }
        return $hash
    }
    finally {
        if (Test-Path -LiteralPath $temporary -PathType Leaf) { Remove-Item -LiteralPath $temporary -Force }
    }
}

$record = [ordered]@{
    Product = 'UXTU Mini'
    Schema = 1
    # WinPS 5.1 can serialize the original pipeline array as { value, Count }.
    # Store only validated fields in a fresh array shared by both script hosts.
    Files = @($files | ForEach-Object { [ordered]@{ Path = $_.Path; SHA256 = $_.SHA256 } })
    ShortcutSHA256 = $null
}

# Leave the running installation untouched until a protected, verified
# replacement is ready for a same-volume rename.
Assert-MiniRegularPath $programs
Initialize-MiniShortcutStore
$committed = $false
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    Assert-MiniStage
    Set-Acl -LiteralPath $stage -AclObject $acl
    foreach ($entry in $files) {
        $destination = Join-Path $stage $entry.Path
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
        [IO.File]::Copy((Join-Path $source $entry.Path), $destination, $false)
        if ((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -ne $entry.SHA256) {
            throw "Copy failed for $($entry.Path)."
        }
    }
    Set-MiniFileOwner (Join-Path $stage 'UXTU Mini.exe')
    Set-MiniFileOwner (Join-Path $stage 'MiniLauncher.exe')
    $record | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $marker -Encoding UTF8
    Set-MiniFileOwner $marker

    Invoke-MiniMaintenance 'prepare'
    try {
        $record.ShortcutSHA256 = Get-MiniPreviousShortcutHash $previous $inventory $shortcut
        if ($record.ShortcutSHA256) {
            $record | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $marker -Encoding UTF8
        }
        Assert-MiniStage
        [IO.Directory]::Move($stage, $folder)
        $committed = $true
    }
    catch {
        $failure = $_
        try { Invoke-MiniMaintenance 'rollback' }
        catch { throw "Installation failed ($failure). Could not restore the previous ZIP installation. $_" }
        throw $failure
    }
    Invoke-MiniMaintenance 'finish'
}
finally {
    if (-not $committed -and (Test-Path -LiteralPath $stage)) {
        Assert-MiniStage
        Remove-MiniStage $stage
    }
}

$shortcutHash = Set-MiniStartShortcut $programs $folder $record.ShortcutSHA256
if ($record.ShortcutSHA256 -ne $shortcutHash) {
    $record.ShortcutSHA256 = $shortcutHash
    $record | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $folder $inventory) -Encoding UTF8
}
if ($CleanInstall) {
    Invoke-MiniMaintenance 'cleanup'
    Write-Host 'Removed Mini settings, sign-in tasks and recovery data. PawnIO was left in place.'
}
if ($shortcutHash) {
    Write-Host "Installed $exe. Open UXTU Mini from Start when ready."
} else {
    Write-Warning 'An existing Start menu shortcut was left alone.'
    Write-Host "Installed $exe. Open $folder\MiniLauncher.exe when ready."
}
