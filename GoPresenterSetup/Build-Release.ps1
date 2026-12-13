<#
.SYNOPSIS
    Builds the GoPresenter MSI + bootstrapper bundle for the version in WpfApp1.csproj.

.DESCRIPTION
    Version comes from <Version> in WpfApp1\WpfApp1.csproj and is passed to WiX as
    InstallerVersion, so the MSI, the bundle and the app binaries always agree.

    Release folder contract: <ReleaseRoot>\<version> receives exactly two files -
    GoPresenterSetup.msi and GoPresenterInstaller.exe. Use -IncludePortable to add a
    standalone executable. An existing release folder is never overwritten; bump the
    version instead.

    Safety:
      * validates the version is 3-part numeric and inside MSI field limits
      * excludes embedded remote database credentials and runs release checks
      * clears the version staging folder and bin\<Configuration> before building,
        so a failed build cannot leave a previous installer to be picked up
      * checks the exit code of every dotnet / signtool invocation
      * optional Authenticode signing of the app exe, MSI and bundle

.PARAMETER Configuration
    Build configuration. Defaults to Release.

.PARAMETER ReleaseRoot
    Root for versioned installer output. Defaults to H:\Apps\GoPresenter.

.PARAMETER AllowMissingRemoteDb
    Deprecated compatibility switch. Releases never embed RemoteDb.txt.

.PARAMETER SkipChecks
    Skip tests only when the same source has already passed Test-Release.ps1.

.PARAMETER FrameworkDependent
    Publish against the machine-installed .NET 10 Desktop Runtime instead of bundling it.
    Smaller installer (~78 MB vs ~110 MB), but every recipient PC then needs the runtime
    installed and the bundle cannot reliably detect it. Use only for internal builds.

.PARAMETER IncludePortable
    Also add a self-contained, single-file executable to the release folder. This is
    disabled by default so the folder remains easy to zip and share. The executable is
    accompanied by its Assets folder, which must stay beside it.

.PARAMETER CertificatePath
    Path to a .pfx used for code signing.

.PARAMETER CertificateThumbprint
    Thumbprint of a certificate in the current user's store. Alternative to -CertificatePath.

.PARAMETER CertificatePassword
    Password for -CertificatePath. Prefer the GOPRESENTER_SIGN_PASSWORD environment
    variable, which keeps the password out of your shell history.

.PARAMETER TimestampUrl
    RFC 3161 timestamp server. Defaults to DigiCert.

.EXAMPLE
    .\GoPresenterSetup\Build-Release.ps1

.EXAMPLE
    .\GoPresenterSetup\Build-Release.ps1 -WhatIf

.EXAMPLE
    $env:GOPRESENTER_SIGN_PASSWORD = '...'
    .\GoPresenterSetup\Build-Release.ps1 -CertificatePath C:\certs\gopresenter.pfx
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$ReleaseRoot = 'H:\Apps\GoPresenter',

    [switch]$AllowMissingRemoteDb,

    [switch]$SkipChecks,

    [switch]$FrameworkDependent,

    [switch]$IncludePortable,

    [string]$CertificatePath,

    [string]$CertificateThumbprint,

    [string]$CertificatePassword,

    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'

function Write-Step {
    param([string]$Message)
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Write-Ok {
    param([string]$Message)
    Write-Host "    $Message" -ForegroundColor Green
}

function Write-Warn {
    param([string]$Message)
    Write-Host "    WARNING: $Message" -ForegroundColor Yellow
}

function Invoke-Native {
    param(
        [string]$Label,
        [string]$Exe,
        [string[]]$Arguments
    )

    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Label failed with exit code $LASTEXITCODE."
    }
}

function Find-SignTool {
    $command = Get-Command 'signtool.exe' -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }

    $roots = @()
    if (${env:ProgramFiles(x86)}) { $roots += (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin') }
    if ($env:ProgramFiles)        { $roots += (Join-Path $env:ProgramFiles 'Windows Kits\10\bin') }

    $found = @()
    foreach ($root in $roots) {
        if (-not (Test-Path -LiteralPath $root)) { continue }
        $found += @(
            Get-ChildItem -LiteralPath $root -Recurse -Filter 'signtool.exe' -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' }
        )
    }

    if ($found.Count -eq 0) { return $null }

    $newest = $found | Sort-Object {
            $match = [regex]::Match($_.FullName, '\\bin\\([0-9.]+)\\x64\\')
            if ($match.Success) { [version]$match.Groups[1].Value } else { [version]'0.0.0' }
        } -Descending | Select-Object -First 1

    return $newest.FullName
}

function Invoke-Signing {
    param(
        [string[]]$Path,
        [string]$Label
    )

    if ($null -eq $Path -or $Path.Count -eq 0) { return }

    $signArgs = @('sign', '/fd', 'SHA256', '/td', 'SHA256', '/tr', $TimestampUrl)
    if (-not [string]::IsNullOrWhiteSpace($CertificatePath)) {
        $signArgs += @('/f', $CertificatePath)
        if (-not [string]::IsNullOrWhiteSpace($signPassword)) {
            $signArgs += @('/p', $signPassword)
        }
    }
    else {
        $signArgs += @('/sha1', $CertificateThumbprint)
    }
    $signArgs += $Path

    & $script:SignTool @signArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Signing $Label failed with exit code $LASTEXITCODE."
    }
}

# ---------------------------------------------------------------------------
# Paths
# ---------------------------------------------------------------------------
$repoRoot       = Split-Path $PSScriptRoot -Parent
$appProject     = Join-Path $repoRoot 'WpfApp1\WpfApp1.csproj'
$msiProject     = Join-Path $PSScriptRoot 'GoPresenterSetup.wixproj'
$bundleProject  = Join-Path $PSScriptRoot 'GoPresenterBundle.wixproj'
$buildDir       = Join-Path $PSScriptRoot "bin\$Configuration"
$msiPath        = Join-Path $buildDir 'en-us\GoPresenterSetup.msi'
$bundlePath     = Join-Path $buildDir 'GoPresenterInstaller.exe'

if (-not (Test-Path -LiteralPath $appProject)) {
    throw "App project not found: $appProject"
}
foreach ($project in @($msiProject, $bundleProject)) {
    if (-not (Test-Path -LiteralPath $project)) {
        throw "WiX project not found: $project"
    }
}

# ---------------------------------------------------------------------------
# Version
# ---------------------------------------------------------------------------
Write-Step 'Reading version from WpfApp1.csproj'

$rawProject = Get-Content -LiteralPath $appProject -Raw
$versionMatch = [regex]::Match($rawProject, '<Version>\s*([^<]+?)\s*</Version>')
if (-not $versionMatch.Success) {
    throw 'WpfApp1.csproj does not define a release <Version>.'
}

$version = $versionMatch.Groups[1].Value
if ($version -notmatch '^(\d+)\.(\d+)\.(\d+)$') {
    throw "Version '$version' is not a three-part numeric version (major.minor.build). WiX rejects prerelease suffixes such as '-beta'."
}

$major  = [int]$Matches[1]
$minor  = [int]$Matches[2]
$build  = [int]$Matches[3]

if ($major -gt 255 -or $minor -gt 255) {
    throw "Version '$version' exceeds MSI limits: major and minor must be 0-255."
}
if ($build -gt 65535) {
    throw "Version '$version' exceeds MSI limits: build must be 0-65535."
}

$stagingRoot = Join-Path $repoRoot "artifacts\installer\$version"
$appPublishDir = Join-Path $stagingRoot 'app'
$msiIntermediate = Join-Path $stagingRoot ('msi-obj-' + [Guid]::NewGuid().ToString('N') + '\')
$bundleIntermediate = Join-Path $stagingRoot ('bundle-obj-' + [Guid]::NewGuid().ToString('N') + '\')
$releaseDir  = Join-Path $ReleaseRoot $version

Write-Ok "Version $version"

# ---------------------------------------------------------------------------
# Gate: RemoteDb.txt
# ---------------------------------------------------------------------------
Write-Step 'Remote database credentials will not be embedded in this release'

# ---------------------------------------------------------------------------
# Gate: never overwrite a release folder
# ---------------------------------------------------------------------------
Write-Step "Checking release folder $releaseDir"

if (Test-Path -LiteralPath $releaseDir) {
    throw "Release folder already exists: $releaseDir`nBump <Version> in WpfApp1.csproj; a released version is never rebuilt in place."
}
Write-Ok 'Free'
if (-not $SkipChecks -and $PSCmdlet.ShouldProcess($appProject, 'Run release tests and dependency audit')) {
    & (Join-Path $PSScriptRoot 'Test-Release.ps1') -Configuration $Configuration
}

# ---------------------------------------------------------------------------
# Optional signing prerequisites
# ---------------------------------------------------------------------------
$signPassword = $CertificatePassword
if ([string]::IsNullOrWhiteSpace($signPassword)) {
    $signPassword = $env:GOPRESENTER_SIGN_PASSWORD
}

$wantSigning = (-not [string]::IsNullOrWhiteSpace($CertificatePath)) -or
               (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint))

$script:SignTool = $null
if ($wantSigning) {
    Write-Step 'Preparing code signing'

    if ((-not [string]::IsNullOrWhiteSpace($CertificatePath)) -and
        (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint))) {
        throw 'Pass either -CertificatePath or -CertificateThumbprint, not both.'
    }
    if ((-not [string]::IsNullOrWhiteSpace($CertificatePath)) -and
        (-not (Test-Path -LiteralPath $CertificatePath))) {
        throw "Certificate file not found: $CertificatePath"
    }

    $script:SignTool = Find-SignTool
    if (-not $script:SignTool) {
        throw 'signtool.exe was not found. Install the Windows SDK signing tools, or drop the signing parameters.'
    }
    Write-Ok "signtool: $script:SignTool"
    Write-Ok "Timestamp: $TimestampUrl"
}
else {
    Write-Step 'Code signing skipped (no certificate supplied)'
    Write-Warn 'Not signing: SmartScreen will warn users until the bundle is signed.'
}

# ---------------------------------------------------------------------------
# Clean
# ---------------------------------------------------------------------------
Write-Step 'Cleaning previous outputs'

if (Test-Path -LiteralPath $stagingRoot) {
    if (-not [IO.Path]::GetFullPath($stagingRoot).StartsWith([IO.Path]::GetFullPath($repoRoot).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Staging cleanup must remain inside the repository.'
    }
    if ($PSCmdlet.ShouldProcess($stagingRoot, 'Remove stale staging folder')) {
        try {
            Remove-Item -LiteralPath $stagingRoot -Recurse -Force
            Write-Ok "Removed $stagingRoot"
        }
        catch {
            throw "Could not clear staging folder $stagingRoot. Close anything using it, then retry.`n$($_.Exception.Message)"
        }
    }
}

if (Test-Path -LiteralPath $buildDir) {
    if (-not [IO.Path]::GetFullPath($buildDir).StartsWith([IO.Path]::GetFullPath($repoRoot).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Build cleanup must remain inside the repository.'
    }
    if ($PSCmdlet.ShouldProcess($buildDir, 'Remove previous installer outputs')) {
        try {
            Remove-Item -LiteralPath $buildDir -Recurse -Force
            Write-Ok "Removed $buildDir"
        }
        catch {
            throw "Could not clear $buildDir.`n$($_.Exception.Message)"
        }
    }
}

# ---------------------------------------------------------------------------
# Publish the app
# ---------------------------------------------------------------------------
Write-Step "Publishing app ($Configuration)"

$publishArgs = @(
    'publish', $appProject,
    '--configuration', $Configuration,
    '--output', $appPublishDir,
    '-p:EmbedLegacyRemoteDb=false',
    "-p:NuGetLockFilePath=$(Join-Path $stagingRoot 'packages.installer.lock.json')",
    '--nologo'
)

if ($FrameworkDependent) {
    Write-Ok 'Mode: framework-dependent - recipients need the .NET 10 Desktop Runtime'
}
else {
    $publishArgs += @('--runtime', 'win-x64', '--self-contained', 'true')
    Write-Ok 'Mode: self-contained win-x64 - no runtime prerequisite on the target machine'
}

if ($PSCmdlet.ShouldProcess($appPublishDir, 'dotnet publish')) {
    Invoke-Native -Label 'dotnet publish' -Exe 'dotnet' -Arguments $publishArgs

    $publishedExe = Join-Path $appPublishDir 'GoPresenter.exe'
    if (-not (Test-Path -LiteralPath $publishedExe)) {
        throw "dotnet publish reported success but $publishedExe is missing."
    }

    if ($FrameworkDependent) {
        Write-Warn 'This build will not start on a PC without the .NET 10 Desktop Runtime.'
    }
    else {
        foreach ($required in @('coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll')) {
            if (-not (Test-Path -LiteralPath (Join-Path $appPublishDir $required))) {
                throw "Self-contained publish is missing $required; the app would still need an installed runtime."
            }
        }
        Write-Ok 'Bundled runtime present (coreclr, hostfxr, hostpolicy)'
    }

    $publishedCount = @(Get-ChildItem -LiteralPath $appPublishDir -Recurse -File).Count
    if ($publishedCount -eq 0) {
        throw "dotnet publish produced no files in $appPublishDir."
    }
    Write-Ok "$publishedCount files"

    # Symbols stay out of the shipped installer. WiX 5's Files element has no Exclude
    # attribute, so the files have to go before packaging.
    $symbolFiles = @(Get-ChildItem -LiteralPath $appPublishDir -Recurse -File -Filter '*.pdb')
    if ($symbolFiles.Count -gt 0) {
        foreach ($symbolFile in $symbolFiles) {
            Remove-Item -LiteralPath $symbolFile.FullName -Force
        }
        Write-Ok "Stripped $($symbolFiles.Count) symbol file(s)"
    }
}

# ---------------------------------------------------------------------------
# Sign the app payload before it is packed into the MSI
# ---------------------------------------------------------------------------
if ($wantSigning) {
    Write-Step 'Signing app executable'

    $appExe = Join-Path $appPublishDir 'GoPresenter.exe'
    if ($PSCmdlet.ShouldProcess($appExe, 'signtool sign')) {
        Invoke-Signing -Path @($appExe) -Label 'GoPresenter.exe'
        Write-Ok 'GoPresenter.exe signed'
    }
}

# ---------------------------------------------------------------------------
# MSI
# ---------------------------------------------------------------------------
Write-Step 'Building MSI'

if ($PSCmdlet.ShouldProcess($msiPath, 'dotnet build GoPresenterSetup.wixproj')) {
    Invoke-Native -Label 'dotnet build (MSI)' -Exe 'dotnet' -Arguments @(
        'build', $msiProject,
        '--configuration', $Configuration,
        "--property:InstallerVersion=$version",
        "--property:AppPublishDir=$appPublishDir",
        "--property:BaseIntermediateOutputPath=$msiIntermediate",
        "--property:MSBuildProjectExtensionsPath=$msiIntermediate",
        '--nologo'
    )

    if (-not (Test-Path -LiteralPath $msiPath)) {
        throw "MSI build reported success but $msiPath does not exist."
    }
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $installer.OpenDatabase($msiPath, 0)
    $view = $database.OpenView("SELECT Property, Value FROM Property WHERE Property = 'ProductVersion'")
    $view.Execute()
    $record = $view.Fetch()
    $actualVersion = if ($record) { $record.StringData(2) } else { $null }
    $view.Close()
    if ($actualVersion -ne $version) { throw "MSI version mismatch: expected $version, found $actualVersion." }
    $fileView = $database.OpenView('SELECT FileName, Version FROM File')
    $fileView.Execute()
    $packedAppVersion = $null
    $hasYouTubePlayer = $false
    while ($fileRecord = $fileView.Fetch()) {
        $fileName = $fileRecord.StringData(1)
        if ($fileName -like '*|GoPresenter.exe') { $packedAppVersion = $fileRecord.StringData(2) }
        if ($fileName -like '*|YouTubePlayer.html') { $hasYouTubePlayer = $true }
    }
    $fileView.Close()
    $publishedVersion = (Get-Item -LiteralPath $publishedExe).VersionInfo.FileVersion
    if ($packedAppVersion -ne $publishedVersion -or -not $hasYouTubePlayer) {
        throw "MSI payload mismatch: expected GoPresenter.exe $publishedVersion and YouTubePlayer.html."
    }
    Write-Ok "Built $([math]::Round((Get-Item -LiteralPath $msiPath).Length / 1MB, 1)) MB MSI"
}

if ($wantSigning) {
    Write-Step 'Signing MSI'

    if ($PSCmdlet.ShouldProcess($msiPath, 'signtool sign')) {
        Invoke-Signing -Path @($msiPath) -Label 'GoPresenterSetup.msi'
        Write-Ok 'MSI signed'
    }
}

# ---------------------------------------------------------------------------
# Bundle
# ---------------------------------------------------------------------------
Write-Step 'Building bundle'

if ($PSCmdlet.ShouldProcess($bundlePath, 'dotnet build GoPresenterBundle.wixproj')) {
    Invoke-Native -Label 'dotnet build (bundle)' -Exe 'dotnet' -Arguments @(
        'build', $bundleProject,
        '--configuration', $Configuration,
        "--property:InstallerVersion=$version",
        "--property:MsiPath=$msiPath",
        "--property:BaseIntermediateOutputPath=$bundleIntermediate",
        "--property:MSBuildProjectExtensionsPath=$bundleIntermediate",
        '--nologo'
    )

    if (-not (Test-Path -LiteralPath $bundlePath)) {
        throw "Bundle build reported success but $bundlePath does not exist."
    }
    if ((Get-Item -LiteralPath $bundlePath).VersionInfo.FileVersion -ne $version) {
        throw "Bundle version mismatch: expected $version."
    }
    Write-Ok "Built $([math]::Round((Get-Item -LiteralPath $bundlePath).Length / 1MB, 1)) MB bundle"
}

if ($wantSigning) {
    Write-Step 'Signing bundle'

    if ($PSCmdlet.ShouldProcess($bundlePath, 'signtool sign')) {
        Invoke-Signing -Path @($bundlePath) -Label 'GoPresenterInstaller.exe'
        Write-Ok 'Bundle signed'
    }
}

if ($WhatIfPreference) {
    Write-Host ''
    Write-Host 'WhatIf: nothing was built or copied; the release folder was not created.' -ForegroundColor Yellow
    return
}

# ---------------------------------------------------------------------------
# Verify
# ---------------------------------------------------------------------------
Write-Step 'Verifying installer outputs'

foreach ($file in @($msiPath, $bundlePath)) {
    if (-not (Test-Path -LiteralPath $file)) {
        throw "Expected installer output was not created: $file"
    }
}

if ($wantSigning) {
    foreach ($file in @($msiPath, $bundlePath)) {
        & $script:SignTool 'verify' '/pa' '/q' $file
        if ($LASTEXITCODE -ne 0) {
            throw "Signature verification failed for $file"
        }
    }
    Write-Ok 'Signatures verified'
}

# ---------------------------------------------------------------------------
# Build portable single-file version when explicitly requested
# ---------------------------------------------------------------------------
if ($IncludePortable) {
    Write-Step 'Building portable single-file version'

    $portableDir = Join-Path $stagingRoot 'portable'
    $portableExeOut = Join-Path $releaseDir "GoPresenter-Portable-$version.exe"

    if ($PSCmdlet.ShouldProcess($portableDir, 'dotnet publish portable single-file')) {
        New-Item -ItemType Directory -Path $portableDir -Force | Out-Null
        Invoke-Native -Label 'dotnet publish (portable single-file)' -Exe 'dotnet' -Arguments @(
            'publish', $appProject,
            '--configuration', $Configuration,
            '--runtime', 'win-x64',
            '--self-contained', 'true',
            '--output', $portableDir,
            '--no-restore',
            '-p:PublishSingleFile=true',
            '-p:EmbedLegacyRemoteDb=false',
            '-p:IncludeNativeLibrariesForSelfExtract=true',
            '-p:EnableCompressionInSingleFile=false',
            '-p:DebugType=None',
            '-p:DebugSymbols=false',
            '--nologo'
        )

        $builtPortableExe = Join-Path $portableDir 'GoPresenter.exe'
        if (-not (Test-Path -LiteralPath $builtPortableExe)) {
            throw "Portable single-file build reported success but $builtPortableExe does not exist."
        }

        $portableAssetsSource = Join-Path $appPublishDir 'Assets'
        $portableAssetsDirectory = Join-Path $portableDir 'Assets'
        if (-not (Test-Path -LiteralPath (Join-Path $portableAssetsSource 'YouTubePlayer.html'))) {
            throw "Portable build is missing the YouTube player page from $portableAssetsSource."
        }
        Copy-Item -LiteralPath $portableAssetsSource -Destination $portableAssetsDirectory -Recurse -Force

        if ($wantSigning -and $script:SignTool) {
            Invoke-Signing -Path @($builtPortableExe) -Label 'GoPresenter.exe (portable)'
        }
    }
}

# ---------------------------------------------------------------------------
# Publish to the release folder
# ---------------------------------------------------------------------------
Write-Step "Creating $releaseDir"

if ($PSCmdlet.ShouldProcess($releaseDir, 'Create release folder and copy installers')) {
    New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
    Copy-Item -LiteralPath $msiPath -Destination $releaseDir
    Copy-Item -LiteralPath $bundlePath -Destination $releaseDir
    if ($IncludePortable) {
        $builtPortableExe = Join-Path $portableDir 'GoPresenter.exe'
        Copy-Item -LiteralPath $builtPortableExe -Destination $portableExeOut
        Copy-Item -LiteralPath (Join-Path $portableDir 'Assets') -Destination (Join-Path $releaseDir 'Assets') -Recurse -Force
        Write-Ok "Created portable exe ($([math]::Round((Get-Item -LiteralPath $portableExeOut).Length / 1MB, 1)) MB)"
    }
}

$released = @(Get-ChildItem -LiteralPath $releaseDir -File)
$expectedReleaseFileCount = if ($IncludePortable) { 3 } else { 2 }
if ($released.Count -ne $expectedReleaseFileCount) {
    throw "Release folder contract violated: expected $expectedReleaseFileCount files in $releaseDir, found $($released.Count)."
}

Write-Host ''
Write-Host "GoPresenter $version ready" -ForegroundColor Green
foreach ($item in $released | Sort-Object Name) {
    Write-Host ("  {0,-32} {1,8:N1} MB  {2}" -f $item.Name, ($item.Length / 1MB), $item.LastWriteTime)
}
Write-Host "  Folder: $releaseDir"
Write-Host "  Signed: $(if ($wantSigning) { 'yes' } else { 'no' })"
Write-Host ''
