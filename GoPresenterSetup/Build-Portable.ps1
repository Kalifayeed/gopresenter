[CmdletBinding()]
param(
    [string]$ReleaseRoot = 'H:\Apps\GoPresenter\Portable',
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$SkipChecks,
    [switch]$RequireSigned,
    [string]$CertificateThumbprint,
    [string]$SignToolPath = 'signtool.exe'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repoRoot = Split-Path -Parent $PSScriptRoot
$appProject = Join-Path $repoRoot 'WpfApp1\WpfApp1.csproj'
$portableLock = Join-Path $repoRoot 'WpfApp1\packages.portable.lock.json'
$version = ([xml](Get-Content -LiteralPath $appProject -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part release version.' }
$releaseRootFull = [IO.Path]::GetFullPath($ReleaseRoot)
$releaseDir = Join-Path $releaseRootFull $version
if (Test-Path -LiteralPath $releaseDir) { throw "Release already exists: $releaseDir. Released versions are never overwritten." }
if ($RequireSigned -and [string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
    throw 'A signing certificate is required for a production distribution.'
}
if (-not $SkipChecks) { & (Join-Path $PSScriptRoot 'Test-Release.ps1') -Configuration $Configuration }
$stagingDir = Join-Path $repoRoot ('artifacts\portable\' + $version + '-' + [Guid]::NewGuid().ToString('N'))
dotnet publish $appProject --configuration $Configuration --runtime win-x64 --self-contained true --output $stagingDir `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false `
    -p:DebugType=portable -p:DebugSymbols=true -p:EmbedLegacyRemoteDb=false `
    -p:RestoreLockedMode=true "-p:NuGetLockFilePath=$portableLock" --nologo
if ($LASTEXITCODE -ne 0) { throw 'Portable publishing failed.' }
$builtExe = Join-Path $stagingDir 'GoPresenter.exe'
$builtAssets = Join-Path $stagingDir 'Assets'
$player = Join-Path $builtAssets 'YouTubePlayer.html'
if (-not (Test-Path -LiteralPath $builtExe) -or -not (Test-Path -LiteralPath $player)) {
    throw 'Portable publishing did not produce the executable and YouTube player.'
}
$videoEngine = Join-Path $builtAssets 'libvlc\win-x64'
if (-not (Test-Path -LiteralPath (Join-Path $videoEngine 'libvlc.dll')) -or
    -not (Test-Path -LiteralPath (Join-Path $videoEngine 'plugins'))) {
    throw 'Portable publishing did not produce the external video engine in Assets.'
}
if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
    & $SignToolPath sign /sha1 $CertificateThumbprint /fd SHA256 /tr 'http://timestamp.digicert.com' /td SHA256 $builtExe
    if ($LASTEXITCODE -ne 0) { throw 'Code signing failed.' }
}
$signature = Get-AuthenticodeSignature -LiteralPath $builtExe
if ($RequireSigned -and $signature.Status -ne 'Valid') { throw 'Executable signature verification failed.' }
if (Test-Path -LiteralPath (Join-Path $repoRoot '.git')) {
    $commit = git -C $repoRoot rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Could not identify source revision.' }
    $dirty = @(git -C $repoRoot status --porcelain).Count -gt 0
} else {
    $origin = Get-Content -LiteralPath (Join-Path $repoRoot 'SOURCE-ORIGIN.json') -Raw | ConvertFrom-Json
    $commit = $origin.sourceCommit
    $dirty = $true
}
$sourceFiles = @(Get-ChildItem -LiteralPath $repoRoot -File -Recurse -Force | Where-Object {
    $_.FullName -notmatch '[\\/](bin|obj|artifacts|\.git)[\\/]'
})
$snapshot = @($sourceFiles | Sort-Object FullName | ForEach-Object {
    [ordered]@{ path = $_.FullName.Substring($repoRoot.Length + 1); sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
})
$snapshotPath = Join-Path $builtAssets 'SourceSnapshot.json'
$snapshot | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $snapshotPath -Encoding UTF8
$manifest = [ordered]@{
    version = $version
    fileVersion = (Get-Item -LiteralPath $builtExe).VersionInfo.FileVersion
    builtUtc = [DateTime]::UtcNow.ToString('o')
    sourceCommit = "$commit"
    sourceHasUncommittedChanges = $dirty
    sourceSnapshotSha256 = (Get-FileHash -LiteralPath $snapshotPath -Algorithm SHA256).Hash
    executableSha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $builtExe).Hash
    playerSha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $player).Hash
    signature = $signature.Status.ToString()
    distribution = $(if ($signature.Status -eq 'Valid' -and -not $dirty) { 'signed-candidate' } else { 'internal-candidate' })
    webView2RuntimeRequired = $true
}
$manifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $builtAssets 'Release.json') -Encoding UTF8
$candidate = Join-Path $releaseRootFull ('.candidate-' + $version + '-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $candidate -Force | Out-Null
Copy-Item -LiteralPath $builtExe -Destination $candidate
Copy-Item -LiteralPath $builtAssets -Destination $candidate -Recurse
if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($candidate)) -ne $releaseRootFull.TrimEnd('\', '/') -or
    [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($releaseDir)) -ne $releaseRootFull.TrimEnd('\', '/')) {
    throw 'Candidate and release paths must remain inside the selected release root.'
}
Move-Item -LiteralPath $candidate -Destination $releaseDir
Write-Host "Portable $version is ready: $releaseDir"
Write-Host "Signature: $($signature.Status). Symbols and build evidence retained in $stagingDir"
