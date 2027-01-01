#Requires -Version 5.1
# Exercise the ZIP installer's shortcut code without loading either installer
# entry point. All shell links and inert target files live inside the fixture.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-MiniShortcutFunctions([string]$scriptName, [string[]]$names) {
    $scriptPath = Join-Path $PSScriptRoot "..\..\$scriptName"
    $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$null, [ref]$errors)
    if ($errors) { throw $errors[0] }
    $source = foreach ($name in $names) {
        $functions = @($ast.EndBlock.Statements | Where-Object {
            $_ -is [Management.Automation.Language.FunctionDefinitionAst] -and $_.Name -eq $name
        })
        if ($functions.Count -ne 1) { throw "Expected one $name in $scriptName." }
        $functions[0].Extent.Text
    }
    [scriptblock]::Create($source -join [Environment]::NewLine)
}
. (Get-MiniShortcutFunctions 'Install.ps1' @(
    'Assert-MiniRegularPath','Get-MiniPreviousShortcutHash','Initialize-MiniShortcutStore','Set-MiniStartShortcut'))
. (Get-MiniShortcutFunctions 'Uninstall.ps1' @('Remove-MiniStartShortcut'))

$root = Join-Path ([IO.Path]::GetTempPath()) ('MiniShortcut-' + [guid]::NewGuid().ToString('N'))
$programs = Join-Path $root 'Programs'
$folder = Join-Path $root 'UXTU Mini'
$previous = Join-Path $root 'UXTU Mini.previous-zip'
$inventory = '.uxtu-mini-install.json'
$marker = Join-Path $previous $inventory
$shortcut = Join-Path $programs 'UXTU Mini.lnk'
$app = Join-Path $folder 'UXTU Mini.exe'
$launcher = Join-Path $folder 'MiniLauncher.exe'
$shell = New-Object -ComObject WScript.Shell
function Get-TestShortcutHash {
    (Get-FileHash -LiteralPath $shortcut -Algorithm SHA256).Hash
}
function Get-TestShortcutId {
    # Check via the Shell independently of the installer's native property store.
    (New-Object -ComObject Shell.Application).NameSpace($programs).ParseName('UXTU Mini.lnk').ExtendedProperty('System.AppUserModel.ID')
}
function Set-TestShortcut([string]$target, [string]$arguments) {
    $link = $shell.CreateShortcut($shortcut)
    $link.TargetPath = $target
    $link.WorkingDirectory = $folder
    $link.Arguments = $arguments
    $link.Save()
    $hash = Get-TestShortcutHash
    @{ Product='UXTU Mini'; Schema=1; ShortcutSHA256=$hash } |
        ConvertTo-Json | Set-Content -LiteralPath $marker -Encoding UTF8
    return $hash
}

New-Item -ItemType Directory -Path $root | Out-Null
try {
    New-Item -ItemType Directory -Path $folder, $programs, $previous | Out-Null
    foreach ($path in $app, $launcher) { [IO.File]::WriteAllText($path, 'inert fixture') }

    Initialize-MiniShortcutStore
    $fresh = Set-MiniStartShortcut $programs $folder $null
    $link = $shell.CreateShortcut($shortcut)
    if ($link.TargetPath -ne $launcher -or $link.WorkingDirectory -ne $folder -or $link.Arguments -or
        $fresh -ne (Get-TestShortcutHash) -or (Get-TestShortcutId) -cne 'UXTUMini.Desktop') {
        throw 'New ZIP install must create a plain launcher shortcut with the Mini AppUserModelID.'
    }
    if ((Set-MiniStartShortcut $programs $folder $fresh) -ne $fresh) { throw 'Lost existing launcher ownership.' }
    Remove-MiniStartShortcut $programs $folder $fresh
    if (Test-Path -LiteralPath $shortcut) { throw 'Launcher shortcut not removed.' }

    foreach ($oldTarget in $app, $launcher) {
        $old = Set-TestShortcut $oldTarget ''
        if (Get-TestShortcutId) { throw 'Legacy shortcut fixture already has an AppUserModelID.' }
        $owned = Get-MiniPreviousShortcutHash $previous $inventory $shortcut
        $updated = Set-MiniStartShortcut $programs $folder $owned
        $link = $shell.CreateShortcut($shortcut)
        if ($owned -ne $old -or $updated -eq $old -or $updated -ne (Get-TestShortcutHash) -or
            $link.TargetPath -ne $launcher -or $link.Arguments -or (Get-TestShortcutId) -cne 'UXTUMini.Desktop') {
            throw "ZIP upgrade failed to migrate Start shortcut from $oldTarget."
        }
        Remove-MiniStartShortcut $programs $folder $old
        if ((Get-TestShortcutHash) -ne $updated) { throw 'Old inventory removed the new shortcut.' }
        Remove-MiniStartShortcut $programs $folder $updated
    }

    $old = Set-TestShortcut $launcher ''
    [void][UxtuMini.ShortcutStore]::AppId($shortcut, 'Custom.Desktop')
    $edited = Get-TestShortcutHash
    if ($old -eq $edited -or (Get-MiniPreviousShortcutHash $previous $inventory $shortcut) -or
        (Set-MiniStartShortcut $programs $folder $old) -or (Set-MiniStartShortcut $programs $folder $edited)) {
        throw 'ZIP upgrade claimed a launcher with a custom AppUserModelID.'
    }
    Remove-MiniStartShortcut $programs $folder $old
    if ((Get-TestShortcutHash) -ne $edited -or (Get-TestShortcutId) -cne 'Custom.Desktop') {
        throw 'Customized launcher changed by upgrade or uninstall.'
    }
    [IO.File]::Delete($shortcut)

    $old = Set-TestShortcut $app ''
    $link = $shell.CreateShortcut($shortcut)
    $link.Description = 'User edit'
    $link.Save()
    $edited = Get-TestShortcutHash
    if ($old -eq $edited -or (Get-MiniPreviousShortcutHash $previous $inventory $shortcut) -or
        (Set-MiniStartShortcut $programs $folder $old)) { throw 'Changed shortcut claimed by ZIP upgrade.' }
    Remove-MiniStartShortcut $programs $folder $old
    if ((Get-TestShortcutHash) -ne $edited) { throw 'Changed shortcut removed by uninstall.' }

    foreach ($case in @(
        @{ Target=$app; Arguments='--startup' },
        @{ Target=$launcher; Arguments='--other' },
        @{ Target=(Join-Path $root 'Other.exe'); Arguments='' }
    )) {
        $hash = Set-TestShortcut $case.Target $case.Arguments
        if (Set-MiniStartShortcut $programs $folder $hash) { throw 'Unexpected target or arguments accepted.' }
        Remove-MiniStartShortcut $programs $folder $hash
        if ((Get-TestShortcutHash) -ne $hash) { throw 'Unexpected shortcut was changed.' }
    }
    $old = Set-TestShortcut $app ''
    if ((Set-MiniStartShortcut $programs $folder $null) -or (Get-TestShortcutHash) -ne $old) {
        throw 'Unowned direct shortcut replaced.'
    }
    Remove-MiniStartShortcut $programs $folder $old
    if (Get-ChildItem -LiteralPath $programs -Force) { throw 'Legacy shortcut or temporary file left behind.' }
    Write-Output 'PASS ZIP Start shortcut creation, AppUserModelID, upgrade, ownership and uninstall.'
}
finally {
    foreach ($path in $app, $launcher, $marker, $shortcut) { [IO.File]::Delete($path) }
    foreach ($path in $folder, $programs, $previous, $root) {
        if ([IO.Directory]::Exists($path)) { [IO.Directory]::Delete($path, $false) }
    }
}
