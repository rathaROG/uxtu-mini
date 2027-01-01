#Requires -Version 5.1
[CmdletBinding()]
param(
    [switch] $Package,
    [switch] $InstallerOnly,
    [switch] $SkipUpstream,
    [string] $Upstream = (Join-Path $PSScriptRoot '..\Universal-x86-Tuning-Utility'),
    [ValidateNotNullOrEmpty()]
    [string] $ArtifactsDirectory = (Join-Path $PSScriptRoot 'artifacts')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# Resolve relative output paths against the caller's PowerShell location before
# changing to the repository. The chosen folder may not exist yet.
$outputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactsDirectory)
$artifacts = [IO.Directory]::CreateDirectory($outputPath).FullName
$props = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Directory.Build.props') -Raw)
$version = $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$packageBase = "UXTU-Mini-$version-win-x64"
function Invoke-MiniDotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $args failed." }
}

function Test-MiniArchive([string] $zip, [bool] $bundled) {
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    $hash = [Security.Cryptography.SHA256]::Create()
    try {
        $contents = @{}
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName.Replace('\','/')
            if ($contents.ContainsKey($name)) { throw "Duplicate zip entry $name" }
            $contents[$name] = $entry
        }
        foreach ($name in 'app-files.json','MiniMaintenance.exe','MiniMaintenance.sha256','README.md','Install.ps1','Uninstall.ps1','LICENSE','THIRD-PARTY-NOTICES.md',
            'app/UXTU Mini.exe','app/UXTU Mini.dll','app/UXTU Mini.runtimeconfig.json','app/UXTU Mini.deps.json',
            'app/MiniLauncher.exe','app/MiniLauncher.dll','app/MiniLauncher.runtimeconfig.json','app/MiniLauncher.deps.json',
            'app/Assets/Intel/PawnIO/IntelMSR.bin','app/Assets/AMD/PawnIO/RyzenSMU.bin') {
            if (!$contents.ContainsKey($name)) { throw "Missing $name" }
        }
        if ($contents.ContainsKey('app/coreclr.dll') -ne $bundled -or
            $contents.ContainsKey('app/System.Diagnostics.EventLog.dll') -ne $bundled -or
            $contents.ContainsKey('app/PresentationFramework.dll') -ne $bundled) {
            throw 'Unexpected desktop runtime packaging.'
        }
        $reader = [IO.StreamReader]::new($contents['app-files.json'].Open())
        try { $files = ConvertFrom-Json -InputObject ($reader.ReadToEnd()) } finally { $reader.Dispose() }
        foreach ($file in $files) {
            $entry = $contents['app/' + $file.Path]
            $stream = $entry.Open()
            try { $actual = [BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-','') }
            finally { $stream.Dispose() }
            if ($actual -ne $file.SHA256) { throw "Corrupt file $($file.Path)" }
        }
        if ($files.Count -ne @($contents.Keys | Where-Object { $_ -like 'app/*' -and !$_.EndsWith('/') }).Count) {
            throw 'Archive contains unexpected app files.'
        }
        Write-Host "PASS $($files.Count) application files verified in $zip"
    } finally { $archive.Dispose(); $hash.Dispose() }
}

function New-MiniMsi([string] $packageRoot, [string] $stageRoot) {
    $project = Join-Path $PSScriptRoot 'packaging\Mini.Setup.wixproj'
    $name = "$packageBase.msi"
    $msi = Join-Path $stageRoot $name
    # Each publish has its own payload. Cached WiX outputs can otherwise refer
    # to a previous staging directory when only harvested files changed.
    Invoke-MiniDotnet build $project -c Release "-p:PackageRoot=$packageRoot" "-p:IntermediateOutputPath=$stageRoot\wixobj/" -o $stageRoot

    # Export the embedded cabinet without launching Windows Installer. Reuse the
    # WiX version restored by the project, regardless of the NuGet cache path.
    $targets = Invoke-MiniDotnet msbuild $project '-getProperty:WixTargetsPath'
    $wix = Join-Path (Split-Path -LiteralPath $targets) 'net472\x64\wix.exe'
    $export = Join-Path $stageRoot 'export'
    & $wix msi decompile $msi -x $export -o (Join-Path $stageRoot 'verification.wxs')
    if ($LASTEXITCODE -ne 0) { throw 'Failed to export the Windows Installer payload.' }
    & .\tests\packaging\Test-MiniMsi.ps1 -Msi $msi -PackageRoot $packageRoot -ExtractedFiles (Join-Path $export 'File')
    Copy-Item -LiteralPath $msi -Destination (Join-Path $artifacts $name) -Force
}

function New-MiniPackage([bool] $bundled) {
    $suffix = if ($bundled) { '-self-contained' } else { '' }
    $base = "$packageBase$suffix"
    $leaf = 'stage-' + [guid]::NewGuid().ToString('N')
    $stage = New-Item -ItemType Directory -Path (Join-Path $artifacts $leaf)
    $folder = (New-Item -ItemType Directory -Path (Join-Path $stage.FullName 'package')).FullName
    $app = Join-Path $folder 'app'
    $zip = Join-Path $stage.FullName "$base.zip"
    try {
        $bundle = $bundled.ToString().ToLowerInvariant()
        $publish = @('-c','Release','--self-contained',$bundle,'-p:RestoreLockedMode=true','-p:DebugType=None','-p:DebugSymbols=false')
        Invoke-MiniDotnet publish src/Mini.App/Mini.App.csproj @publish -o $app
        # Share the app runtime. Publishing separately prevents a second publish
        # from replacing a runtime file or adding an unchecked dependency.
        $launcher = Join-Path $stage.FullName 'launcher'
        Invoke-MiniDotnet publish src/Mini.Launcher/Mini.Launcher.csproj @publish -o $launcher
        foreach ($file in Get-ChildItem -LiteralPath $launcher -File -Recurse) {
            $relative = $file.FullName.Substring($launcher.Length + 1)
            $target = Join-Path $app $relative
            if ($relative -in 'MiniLauncher.exe','MiniLauncher.dll','MiniLauncher.runtimeconfig.json','MiniLauncher.deps.json') {
                [IO.File]::Copy($file.FullName, $target, $false)
            } elseif (!(Test-Path -LiteralPath $target -PathType Leaf) -or
                (Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
                throw "Launcher dependency does not match app payload: $relative"
            }
        }
        & .\tests\packaging\Test-MiniDependencies.ps1 -AppDirectory $app
        # The repository overview links to source-only screenshots and guides.
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'USER-GUIDE.md') -Destination (Join-Path $folder 'README.md')
        foreach ($item in 'Install.ps1','Uninstall.ps1','THIRD-PARTY-NOTICES.md','LICENSE','licenses') {
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot $item) -Destination $folder -Recurse
        }
        & .\packaging\Build-Maintenance.ps1 -Destination $folder
        $inventory = @(Get-ChildItem -LiteralPath $app -Force -File -Recurse | Sort-Object FullName | ForEach-Object {
            $path = $_.FullName.Substring($app.Length+1).Replace('\','/')
            [ordered]@{ Path = $path; SHA256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
        })
        ConvertTo-Json -InputObject $inventory | Set-Content -LiteralPath (Join-Path $folder 'app-files.json') -Encoding UTF8
        $count = & (Join-Path $folder 'Install.ps1') -VerifyOnly
        if ($count -ne $inventory.Count) { throw 'The packaged installer did not verify every app file.' }
        Write-Host "PASS Installer verification of $count files under PowerShell $($PSVersionTable.PSVersion)"
        if (!$InstallerOnly) {
            [IO.Compression.ZipFile]::CreateFromDirectory($folder, $zip)
            Test-MiniArchive $zip $bundled
            Copy-Item -LiteralPath $zip -Destination (Join-Path $artifacts "$base.zip") -Force
        }
        if ($bundled) { New-MiniMsi $folder $stage.FullName }
    }
    finally {
        $dir = Get-Item -LiteralPath $stage.FullName
        if ($dir.Parent.FullName -eq $artifacts -and $dir.Name -eq $leaf -and
            !($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            Remove-Item -LiteralPath $dir.FullName -Recurse -Force
        }
    }
}

Push-Location -LiteralPath $PSScriptRoot
try {
    Invoke-MiniDotnet restore UxtuMini.slnx --locked-mode
    Invoke-MiniDotnet build UxtuMini.slnx -c Release --no-restore
    $appOutput = Invoke-MiniDotnet msbuild src/Mini.App/Mini.App.csproj '-p:Configuration=Release' '-getProperty:TargetDir'
    $launcherOutput = Invoke-MiniDotnet msbuild src/Mini.Launcher/Mini.Launcher.csproj '-p:Configuration=Release' '-getProperty:TargetDir'
    & .\tests\packaging\Test-MiniDependencies.ps1 -AppDirectory $appOutput -LauncherDirectory $launcherOutput
    Invoke-MiniDotnet run --project tests/Mini.Tests -c Release --no-build -- --support-catalog (Join-Path $artifacts "cpu-support-$version.csv")
    Invoke-MiniDotnet run --project tests/Mini.UiTests -c Release --no-build -- $artifacts
    if ($SkipUpstream) {
        Write-Output 'SKIP Upstream comparison omitted by -SkipUpstream. Local tests still run.'
    } else {
        & .\tests\upstream\Test-UpstreamReference.ps1 -Upstream $Upstream
    }
    & .\packaging\Build-Maintenance.ps1 -Destination (Join-Path $PSScriptRoot 'packaging\obj\maintenance-tests') -Test
    & .\tests\packaging\Test-ZipShortcut.ps1
    if ($Package -or $InstallerOnly) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        foreach ($item in 'Install.ps1','Uninstall.ps1') {
            $errors = $null
            $null = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot $item), [ref]$null, [ref]$errors)
            if ($errors) { throw $errors }
        }
        if (!$InstallerOnly) { New-MiniPackage $false }
        New-MiniPackage $true
        # A previous build or a renamed backup can share the same filename prefix.
        $packages = @("$packageBase.msi")
        if (!$InstallerOnly) { $packages += "$packageBase.zip", "$packageBase-self-contained.zip" }
        $packages | ForEach-Object { Get-FileHash -LiteralPath (Join-Path $artifacts $_) -Algorithm SHA256 } |
            ForEach-Object { "$($_.Hash)  $(Split-Path -Leaf $_.Path)" } |
            Set-Content -LiteralPath (Join-Path $artifacts "SHA256SUMS-$version.txt") -Encoding ASCII
    }
}
finally { Pop-Location }
