#Requires -Version 5.1
# Read-only Windows Installer database inspection. No installation or extraction.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Msi,
    [Parameter(Mandatory)] [string] $PackageRoot,
    [string] $ExtractedFiles
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$package = Get-Item -LiteralPath $Msi
if ($package.PSIsContainer -or $package.Extension -ne '.msi') { throw 'Expected an MSI file.' }
$root = (Get-Item -LiteralPath $PackageRoot).FullName
$app = Join-Path $root 'app'

# Compare hashes only against files enumerated inside staging. Never use a path
# supplied by an MSI or manifest to open an arbitrary file on the system.
$manifest = @{}
foreach ($entry in (Get-Content -LiteralPath (Join-Path $root 'app-files.json') -Raw -Encoding UTF8 | ConvertFrom-Json)) {
    $manifest.Add($entry.Path.Replace('/', '\'), $entry.SHA256)
}
$expected = @{}
foreach ($source in Get-ChildItem -LiteralPath $app -File -Recurse -Force) {
    $path = $source.FullName.Substring($app.Length + 1)
    if (!$manifest.ContainsKey($path)) { throw "Unlisted staged application file $path" }
    if ((Get-FileHash -LiteralPath $source.FullName -Algorithm SHA256).Hash -ne $manifest[$path]) {
        throw "Staged application hash mismatch for $path"
    }
    $expected.Add($path, $source)
}
if ($manifest.Count -ne $expected.Count) { throw 'Staged application files are missing.' }
foreach ($path in 'UXTU Mini.exe','coreclr.dll','PresentationFramework.dll','System.Diagnostics.EventLog.dll',
    'MiniLauncher.exe','MiniLauncher.dll','MiniLauncher.runtimeconfig.json','MiniLauncher.deps.json',
    'Assets\AMD\PawnIO\RyzenSMU.bin','Assets\Intel\PawnIO\IntelMSR.bin') {
    if (!$expected.ContainsKey($path)) { throw "Self-contained payload missing $path" }
}
foreach ($doc in 'README.md','LICENSE','THIRD-PARTY-NOTICES.md') {
    $expected.Add($doc, (Get-Item -LiteralPath (Join-Path $root $doc)))
}
$licenses = @(Get-ChildItem -LiteralPath (Join-Path $root 'licenses') -File -Recurse -Force)
if (!$licenses.Count) { throw 'License directory is empty.' }
foreach ($source in $licenses) {
    $expected.Add($source.FullName.Substring($root.Length + 1), $source)
}

function Close-MiniCom($Object) {
    if ($null -ne $Object) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($Object) }
}

function Read-MiniRows([string] $Sql, [string[]] $Columns) {
    $view = $database.OpenView($Sql)
    try {
        [void]$view.Execute()
        while ($null -ne ($record = $view.Fetch())) {
            try {
                $values = @{}
                for ($i = 0; $i -lt $Columns.Count; $i++) {
                    $values[$Columns[$i]] = $record.StringData($i + 1)
                }
                [pscustomobject]$values
            } finally { Close-MiniCom $record }
        }
    } finally { [void]$view.Close(); Close-MiniCom $view }
}

# MSI names can be short|long, with target:source in the Directory table.
function Get-MiniTargetName([string] $Name) {
    $leaf = $Name.Split(':')[0].Split('|')[-1]
    if (!$leaf -or $leaf -eq '..' -or $leaf -match '[\\/]') { throw "Invalid target name $Name" }
    return $leaf
}

function Get-MiniRelativeDirectory([string] $Id) {
    $path = ''
    $visited = @{}
    while ($Id -ne 'INSTALLFOLDER') {
        if (!$folders.ContainsKey($Id) -or $visited.ContainsKey($Id)) {
            throw "Component does not resolve under INSTALLFOLDER at $Id"
        }
        $visited[$Id] = $true
        $node = $folders[$Id]
        $leaf = Get-MiniTargetName $node.Name
        if ($leaf -ne '.') { $path = $leaf + '\' + $path }
        $Id = $node.Parent
    }
    return $path
}

$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $null
$summary = $null
try {
    # msiOpenDatabaseModeReadOnly = 0. No ConfigureProduct, InstallProduct or Commit.
    $database = $installer.OpenDatabase($package.FullName, 0)
    $summary = $installer.SummaryInformation($package.FullName, 0)
    if ($summary.Property(7) -notmatch '^x64;') { throw 'MSI template is not x64.' }
    $compressed = ([int]$summary.Property(15) -band 2) -ne 0
    $properties = @{}
    foreach ($row in Read-MiniRows 'SELECT `Property`, `Value` FROM `Property`' 'Name','Value') {
        $properties[$row.Name] = $row.Value
    }
    if ($properties['ALLUSERS'] -ne '1') { throw 'MSI is not per-machine.' }
    # The current release line has its own identity so that old private build
    # numbers can never permit an actual downgrade of a future release.
    $upgrade = '{EF4112CD-864C-41AA-93BD-7B9C156B1408}'
    $privateUpgrade = '{CBE62776-8098-4685-91A5-8BCA7C65CB34}'
    $rules = @(Read-MiniRows 'SELECT `UpgradeCode`, `VersionMin`, `VersionMax`, `Attributes`, `ActionProperty` FROM `Upgrade`' 'Code','Min','Max','Flags','Action')
    $version = $properties['ProductVersion']
    $project = Join-Path $PSScriptRoot '..\..\Directory.Build.props'
    $expectedVersion = ([xml](Get-Content -LiteralPath $project -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    $appVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $app 'UXTU Mini.exe')).FileVersion
    $launcherVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $app 'MiniLauncher.exe')).FileVersion
    $appManifest = Join-Path $PSScriptRoot '..\..\src\Mini.App\app.manifest'
    $manifestVersion = ([xml](Get-Content -LiteralPath $appManifest -Raw)).assembly.assemblyIdentity.version
    if ($version -ne $expectedVersion -or $appVersion -ne "$version.0" -or $manifestVersion -ne $appVersion -or
        $launcherVersion -ne $appVersion -or $package.Name -ne "UXTU-Mini-$version-win-x64.msi" -or
        $properties['UpgradeCode'] -ne $upgrade -or $rules.Count -ne 4) {
        throw 'Unexpected app version, package version, file name or upgrade identity.'
    }
    foreach ($doc in 'README.md','THIRD-PARTY-NOTICES.md') {
        $contents = Get-Content -LiteralPath (Join-Path $root $doc) -Encoding UTF8 -Raw
        if (!$contents.StartsWith("# UXTU Mini $version") -or $contents -match '(?i)(implementation|proposal)-review') {
            throw "Check the version or review links in $doc."
        }
    }
    $secure = $properties['SecureCustomProperties'] -split ';'
    $onlyDetect = 0x002
    $minInclusive = 0x100
    $maxInclusive = 0x200
    foreach ($line in @(
        @{ Code=$upgrade; Limit=$version; Replace='WIX_UPGRADE_DETECTED'; Block='WIX_DOWNGRADE_DETECTED' }
        @{ Code=$privateUpgrade; Limit='0.4.0'; Replace='MINI_PRIVATE_UPGRADE'; Block='MINI_PRIVATE_NEWER' }
    )) {
        $replace = @($rules | Where-Object {
            $_.Code -eq $line.Code -and $_.Action -eq $line.Replace -and !$_.Min -and $_.Max -eq $line.Limit -and
            ([int]$_.Flags -band $maxInclusive) -and !([int]$_.Flags -band $onlyDetect)
        })
        $block = @($rules | Where-Object {
            $_.Code -eq $line.Code -and $_.Action -eq $line.Block -and $_.Min -eq $line.Limit -and !$_.Max -and
            !([int]$_.Flags -band $minInclusive) -and ([int]$_.Flags -band $onlyDetect)
        })
        if ($replace.Count -ne 1 -or $block.Count -ne 1 -or $secure -notcontains $line.Replace -or
            $secure -notcontains $line.Block) {
            throw "Expected replacement through $($line.Limit) and downgrade detection for $($line.Code)."
        }
    }
    $conditions = @(Read-MiniRows 'SELECT `Condition` FROM `LaunchCondition`' 'Expression' |
        ForEach-Object { $_.Expression })
    # Check the case-sensitive property from the registry lookup through to the
    # launch condition. Windows Installer also defines a property called WindowsBuild.
    $buildSearch = @(Read-MiniRows 'SELECT `Property`, `Signature_` FROM `AppSearch`' 'Name','Id' |
        Where-Object { $_.Name -ceq 'MINI_OS_BUILD' })
    $buildKey = @(Read-MiniRows 'SELECT `Signature_`, `Root`, `Key`, `Name`, `Type` FROM `RegLocator`' 'Id','Root','Key','Name','Type' |
        Where-Object { $_.Root -eq '2' -and $_.Key -eq 'SOFTWARE\Microsoft\Windows NT\CurrentVersion' -and
            $_.Name -eq 'CurrentBuildNumber' -and $_.Type -eq '18' }) # HKLM, raw value in the 64-bit view
    if ($buildSearch.Count -ne 1 -or $buildKey.Count -ne 1 -or $buildSearch[0].Id -cne $buildKey[0].Id -or
        $secure -cnotcontains 'MINI_OS_BUILD' -or
        $conditions -cnotcontains 'Installed OR (VersionNT64 AND 17763 <= MINI_OS_BUILD)') {
        throw 'Expected a 64-bit Windows build check for 17763 or later with maintenance allowed.'
    }
    if ($conditions -notcontains 'NOT WIX_DOWNGRADE_DETECTED' -or
        $conditions -notcontains 'NOT MINI_PRIVATE_NEWER' -or ($conditions -match 'EXISTINGMINI')) {
        throw 'The verified ZIP migration must be allowed and downgrades refused.'
    }
    if ($properties['MINICLEAN'] -or $secure -notcontains 'MINICLEAN') {
        throw 'Clean install requires explicit consent passed to the elevated sequence.'
    }
    $defaults = @{}
    foreach ($row in Read-MiniRows 'SELECT `Dialog`, `Control_Default`, `Control_Cancel` FROM `Dialog`' 'Dialog','Default','Cancel') {
        $defaults[$row.Dialog] = "$($row.Default):$($row.Cancel)"
    }
    $errorText = @(Read-MiniRows 'SELECT `Dialog_`, `Control`, `Text` FROM `Control`' 'Dialog','Control','Text' |
        Where-Object { $_.Dialog -eq 'MiniError' -and $_.Control -eq 'Detail' })
    if ($errorText.Count -ne 1 -or $errorText[0].Text -notlike '*UXTU Mini Setup*1001*EventData*') {
        throw 'Setup failure dialog must explain how to find helper errors.'
    }
    $events = @(Read-MiniRows 'SELECT `Dialog_`, `Control_`, `Event`, `Argument` FROM `ControlEvent`' 'Dialog','Button','Event','Value' |
        ForEach-Object { "$($_.Dialog) $($_.Button) $($_.Event) $($_.Value)" })
    if ($defaults.MiniChoice -ne 'Upgrade:Cancel' -or $defaults.MiniConfirmClean -ne 'Back:Back' -or
        $events -notcontains 'MiniChoice Upgrade [MINICLEAN] 0' -or
        $events -notcontains 'MiniChoice Cancel EndDialog Exit' -or
        $events -notcontains 'MiniChoice Clean NewDialog MiniConfirmClean' -or
        $events -notcontains 'MiniConfirmClean Back NewDialog MiniChoice' -or
        $events -notcontains 'MiniConfirmClean Install [MINICLEAN] 1' -or
        @($events -match '\[MINICLEAN\] 1$').Count -ne 1) {
        throw 'Upgrade must be the default and only an explicit second click can select clean install.'
    }
    foreach ($sequence in 'InstallUISequence','InstallExecuteSequence') {
        $actions = @{}
        $gates = @{}
        foreach ($row in Read-MiniRows ('SELECT `Action`, `Sequence`, `Condition` FROM `' + $sequence + '`') 'Action','Sequence','Gate') {
            $actions[$row.Action] = [int]$row.Sequence
            $gates[$row.Action] = $row.Gate
        }
        if ($sequence -eq 'InstallUISequence') {
            if ($actions.MiniChoice -le $actions.AppSearch -or $actions.MiniChoice -ge $actions.ExecuteAction -or
                $gates.MiniChoice -ne 'UILevel = 5 AND NOT REMOVE AND NOT REINSTALL AND NOT PATCH AND (Installed OR WIX_UPGRADE_DETECTED OR MINI_PRIVATE_UPGRADE OR EXISTINGMINI OR MINIDATA OR MINIPREFS)') {
                throw 'Expected a setup choice for interactive updates only.'
            }
        } else {
            $last = 0
            foreach ($action in 'InstallInitialize','MiniStop','MiniUndoPrepare','MiniPrepare','InstallExecute',
                        'RemoveExistingProducts','RemoveFiles','InstallFiles','MiniCleanup','MiniCleanupDirect',
                        'MiniFinish','MiniFinishDirect','InstallFinalize') {
                if ($actions[$action] -le $last) { throw "Missing or misplaced action $action" }
                $last = $actions[$action]
            }
            $clean = 'AND NOT UPGRADINGPRODUCTCODE AND ((Installed AND REMOVE~="ALL") OR (NOT REMOVE AND MINICLEAN="1"))'
            if ($gates.MiniCleanup -ne "NOT RollbackDisabled $clean" -or $gates.MiniCleanupDirect -ne "RollbackDisabled $clean" -or
                $gates.MiniStop -ne 'Installed OR WIX_UPGRADE_DETECTED OR MINI_PRIVATE_UPGRADE' -or
                $gates.MiniPrepare -ne 'NOT Installed AND NOT WIX_UPGRADE_DETECTED AND NOT MINI_PRIVATE_UPGRADE' -or
                $gates.MiniUndoPrepare -ne ($gates.MiniPrepare + ' AND NOT RollbackDisabled') -or
                $gates.MiniFinish -ne $gates.MiniUndoPrepare -or
                $gates.MiniFinishDirect -ne ($gates.MiniPrepare + ' AND RollbackDisabled')) {
                throw 'Cleanup must be excluded from MSI replacement and ordinary repair.'
            }
        }
        if (!$actions['FindRelatedProducts'] -or $actions['FindRelatedProducts'] -ge $actions['LaunchConditions']) {
            throw "Upgrade detection must run before launch conditions in $sequence."
        }
        # Equal-version files must be removed before Windows Installer copies the replacement payload.
        if ($sequence -eq 'InstallExecuteSequence' -and
            (!$actions['RemoveExistingProducts'] -or !$actions['InstallFiles'] -or
             $actions['RemoveExistingProducts'] -ge $actions['InstallFiles'])) {
            throw 'RemoveExistingProducts must run before InstallFiles.'
        }
    }
    Write-Output "PASS MSI and application version $version. Upgrade rules cover private builds through 0.4.0 and block newer releases."
    $tables = @(Read-MiniRows 'SELECT `Name` FROM `_Tables`' 'Name' | ForEach-Object { $_.Name })
    $expectedActions = @{
        MiniStop='3074 stop'; MiniUndoPrepare='3330 rollback'; MiniPrepare='3074 prepare'
        MiniCleanup='3586 cleanup'; MiniCleanupDirect='3074 cleanup'
        MiniFinish='3586 finish'; MiniFinishDirect='3074 finish'
    }
    foreach ($row in Read-MiniRows 'SELECT `Action`, `Type`, `Source`, `Target` FROM `CustomAction`' 'Id','Type','Source','Target') {
        if ($row.Id -eq 'SetREINSTALLMODE' -and $row.Type -eq 51 -and $row.Source -eq 'REINSTALLMODE' -and $row.Target -eq 'amus') { continue }
        if ($row.Source -ne 'MiniMaintenance' -or $expectedActions[$row.Id] -ne "$($row.Type) $($row.Target)") {
            throw "Unexpected custom action $($row.Id)"
        }
        $expectedActions.Remove($row.Id)
    }
    if ($expectedActions.Count) { throw 'Missing MSI maintenance actions.' }
    $bins = @(Read-MiniRows 'SELECT `Name` FROM `Binary`' 'Name')
    if ($bins.Count -ne 1 -or $bins[0].Name -ne 'MiniMaintenance') { throw 'Expected one embedded helper.' }
    if ($ExtractedFiles) {
        $helper = Join-Path (Split-Path $ExtractedFiles -Parent) 'Binary\MiniMaintenance'
        if ((Get-FileHash -LiteralPath $helper).Hash -ne (Get-FileHash -LiteralPath (Join-Path $root 'MiniMaintenance.exe')).Hash) {
            throw 'Embedded helper differs from the verified ZIP helper.'
        }
    }
    Write-Output 'PASS MSI default upgrade, clean-install confirmation, automatic exit, uninstall guards and helper.'
    $folders = @{}
    foreach ($row in Read-MiniRows 'SELECT `Directory`, `Directory_Parent`, `DefaultDir` FROM `Directory`' 'Id','Parent','Name') {
        $folders.Add($row.Id, $row)
    }
    if ($folders['INSTALLFOLDER'].Parent -ne 'ProgramFiles64Folder') {
        throw 'Expected INSTALLFOLDER directly under ProgramFiles64Folder.'
    }
    $installationName = Get-MiniTargetName $folders['INSTALLFOLDER'].Name
    if ($installationName -ne 'UXTU Mini') { throw "Unexpected installation folder $installationName" }
    $components = @{}
    foreach ($row in Read-MiniRows 'SELECT `Component`, `Directory_`, `Attributes`, `KeyPath` FROM `Component`' 'Id','Folder','Flags','KeyPath') {
        $components.Add($row.Id, $row)
    }

    $streams = @(Read-MiniRows 'SELECT `Name` FROM `_Streams`' 'Name' | ForEach-Object { $_.Name })
    $media = @(Read-MiniRows 'SELECT `Cabinet`, `LastSequence` FROM `Media`' 'Cabinet','Last')
    if (!$media.Count) { throw 'MSI contains no cabinet.' }
    $last = 0
    foreach ($disk in $media) {
        if (!$disk.Cabinet.StartsWith('#') -or $streams -notcontains $disk.Cabinet.Substring(1)) {
            throw "Missing embedded cabinet $($disk.Cabinet)"
        }
        $last = [Math]::Max($last, [int]$disk.Last)
    }

    $fileIds = @{}
    $installed = @{}
    $files = Read-MiniRows 'SELECT `File`, `Component_`, `FileName`, `FileSize`, `Attributes`, `Sequence` FROM `File`' 'Id','Component','Name','Size','Flags','Sequence'
    foreach ($row in $files) {
        $component = $components[$row.Component]
        $path = (Get-MiniRelativeDirectory $component.Folder) + (Get-MiniTargetName $row.Name)
        if (!$expected.ContainsKey($path)) { throw "Unexpected installed file $path" }
        if ($path -match '\.(ps1|cmd|bat|vbs|js|wsf)$') { throw "Unexpected installed script $path" }
        if ([long]$row.Size -ne $expected[$path].Length) { throw "MSI file size mismatch for $path" }
        if (!([int]$component.Flags -band 256)) { throw "File component not marked 64-bit for $path" }
        if (([int]$row.Flags -band 8192) -or (!$compressed -and !([int]$row.Flags -band 16384)) -or
            [int]$row.Sequence -lt 1 -or [int]$row.Sequence -gt $last) {
            throw "File is not covered by an embedded cabinet: $path"
        }
        $installed.Add($path, $row.Id)
        $fileIds.Add($row.Id, $path)
    }
    foreach ($path in $expected.Keys) {
        if (!$installed.ContainsKey($path)) { throw "Missing installed file $path" }
    }

    # WiX authors a feature reference. DISABLEADVTSHORTCUTS makes Windows Installer
    # write a regular link to the component's key file, independent of ProductCode.
    if ($properties.Keys -cnotcontains 'DISABLEADVTSHORTCUTS' -or $properties['DISABLEADVTSHORTCUTS'] -ne '1') {
        throw 'The MSI must install a regular Start shortcut so pins survive product replacement.'
    }
    $links = @(Read-MiniRows 'SELECT `Shortcut`, `Name`, `Directory_`, `Component_`, `Target`, `WkDir`, `Arguments`, `Icon_`, `IconIndex` FROM `Shortcut`' 'Id','Name','Folder','Component','Target','Working','Args','Icon','IconIndex')
    if ($links.Count -ne 1) { throw 'Expected a single Start menu shortcut.' }
    $link = $links[0]
    if ((Get-MiniTargetName $link.Name) -ne 'UXTU Mini' -or $link.Folder -ne 'ProgramMenuFolder' -or
        $link.Target -cne 'Mini' -or $link.Working -ne 'INSTALLFOLDER' -or $link.Args -or
        $components[$link.Component].KeyPath -ne $installed['MiniLauncher.exe']) {
        throw 'Invalid Start menu shortcut or launcher target.'
    }
    if ($link.Icon -or [int]$link.IconIndex -ne 0) {
        throw 'The Start shortcut must use the launcher icon without a product-specific icon path.'
    }
    $icons = @(Read-MiniRows 'SELECT `Name` FROM `Icon`' 'Name' | ForEach-Object { $_.Name })
    if ($properties['ARPPRODUCTICON'] -cne 'Mini.ico' -or $icons -cnotcontains 'Mini.ico') {
        throw 'Installed Apps must retain the Mini icon.'
    }
    $features = @(Read-MiniRows 'SELECT `Feature_`, `Component_` FROM `FeatureComponents`' 'Id','Component' |
        Where-Object { $_.Id -eq $link.Target } | ForEach-Object { $_.Component })
    if ($features -notcontains $link.Component) { throw 'Shortcut component missing from Mini feature.' }
    $shortcutProperties = @(Read-MiniRows 'SELECT `Shortcut_`, `PropertyKey`, `PropVariantValue` FROM `MsiShortcutProperty`' 'Link','Key','Value')
    if ($shortcutProperties.Count -ne 1 -or $shortcutProperties[0].Link -ne $link.Id -or
        $shortcutProperties[0].Key -cne 'System.AppUserModel.ID' -or
        $shortcutProperties[0].Value -cne 'UXTUMini.Desktop') {
        throw 'Start shortcut must use the same AppUserModelID as Mini and the launcher.'
    }
    Write-Output 'PASS MSI requests a regular Start shortcut with the MiniLauncher.exe target, embedded icon and shared taskbar identity.'

    if ($ExtractedFiles) {
        # The build may have already exported cabinet members to their File
        # table identifiers. Read the actual directory, never join an MSI key.
        $members = @(Get-ChildItem -LiteralPath $ExtractedFiles -Force -File -Recurse)
        $verified = @{}
        foreach ($member in $members) {
            $id = $member.Name
            if (!$fileIds.ContainsKey($id)) { throw "Extra cabinet member $id" }
            $path = $fileIds[$id]
            $sourceHash = (Get-FileHash -LiteralPath $expected[$path].FullName -Algorithm SHA256).Hash
            if ((Get-FileHash -LiteralPath $member.FullName -Algorithm SHA256).Hash -ne $sourceHash) {
                throw "Cabinet content mismatch for $path"
            }
            $verified.Add($id, $true)
        }
        if ($verified.Count -ne $fileIds.Count) { throw 'Missing extracted cabinet files.' }
        Write-Output "PASS $($verified.Count) extracted cabinet files match staging by SHA-256."
    }
    Write-Output "PASS MSI $($package.Name) has $($installed.Count) matching file paths and sizes, x64 per-machine layout and embedded media."
} finally {
    Close-MiniCom $summary
    Close-MiniCom $database
    Close-MiniCom $installer
}
