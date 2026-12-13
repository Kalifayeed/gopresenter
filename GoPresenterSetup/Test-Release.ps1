[CmdletBinding()]
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$testProject = Join-Path $repoRoot 'GoPresenter.Tests\GoPresenter.Tests.csproj'
$appProject = Join-Path $repoRoot 'WpfApp1\WpfApp1.csproj'
$resultsDirectory = Join-Path $repoRoot 'artifacts\test-results'
$scratchDirectory = Join-Path $repoRoot 'artifacts\temp'
New-Item -ItemType Directory -Path $scratchDirectory -Force | Out-Null
# Native SQLite and WPF media need ordinary filesystem paths (not virtualized temp URIs).
$env:TEMP = $scratchDirectory
$env:TMP = $scratchDirectory
dotnet test $testProject --configuration $Configuration --nologo --logger trx --results-directory $resultsDirectory
if ($LASTEXITCODE -ne 0) { throw 'Automated release tests failed.' }
node --test (Join-Path $repoRoot 'GoPresenter.Tests\youtube-player.test.cjs')
if ($LASTEXITCODE -ne 0) { throw 'Web-player regression tests failed.' }
$probeProject = Join-Path $repoRoot 'GoPresenter.StartupProbe\GoPresenter.StartupProbe.csproj'
dotnet build $probeProject --configuration $Configuration --nologo
if ($LASTEXITCODE -ne 0) { throw 'WPF startup probe could not build.' }
$probeExe = Join-Path $repoRoot "GoPresenter.StartupProbe\bin\$Configuration\net10.0-windows\GoPresenter.StartupProbe.exe"
$probe = Start-Process -FilePath $probeExe -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $resultsDirectory 'startup-probe.stdout.log') `
    -RedirectStandardError (Join-Path $resultsDirectory 'startup-probe.stderr.log')
if (-not $probe.WaitForExit(60000)) {
    Stop-Process -Id $probe.Id -Force -ErrorAction SilentlyContinue
    throw 'WPF startup probe timed out.'
}
$probe.WaitForExit()
Get-Content -LiteralPath (Join-Path $resultsDirectory 'startup-probe.stdout.log')
if ($probe.ExitCode -ne 0) {
    Get-Content -LiteralPath (Join-Path $resultsDirectory 'startup-probe.stderr.log')
    throw "WPF startup probe failed with exit code $($probe.ExitCode)."
}
$deckCheck = Start-Process -FilePath $probeExe -ArgumentList '--music-deck-close-check' -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $resultsDirectory 'music-deck-close.stdout.log') `
    -RedirectStandardError (Join-Path $resultsDirectory 'music-deck-close.stderr.log')
if (-not $deckCheck.WaitForExit(30000)) {
    Stop-Process -Id $deckCheck.Id -Force -ErrorAction SilentlyContinue
    throw 'Music deck close check timed out.'
}
$deckCheck.WaitForExit()
if ($deckCheck.ExitCode -ne 0) { throw 'Music deck left a hidden window open or disposed its shared session.' }
Get-Content -LiteralPath (Join-Path $resultsDirectory 'music-deck-close.stdout.log')
$designDirectory = Join-Path $repoRoot 'artifacts\design'
$layoutCheck = Start-Process -FilePath $probeExe -ArgumentList "--console-layout-check `"$designDirectory`"" -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $resultsDirectory 'console-layout.stdout.log') `
    -RedirectStandardError (Join-Path $resultsDirectory 'console-layout.stderr.log')
if (-not $layoutCheck.WaitForExit(60000)) {
    Stop-Process -Id $layoutCheck.Id -Force -ErrorAction SilentlyContinue
    throw 'Operator console layout check timed out.'
}
$layoutCheck.WaitForExit()
if ($layoutCheck.ExitCode -ne 0) { throw 'Operator console layout check failed; see the console-layout logs.' }
Get-Content -LiteralPath (Join-Path $resultsDirectory 'console-layout.stdout.log')
foreach ($option in @('video-policy-check','video-web-route-check')) {
    $check = Start-Process -FilePath $probeExe -ArgumentList "--$option" -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput (Join-Path $resultsDirectory "$option.stdout.log") `
        -RedirectStandardError (Join-Path $resultsDirectory "$option.stderr.log")
    if (-not $check.WaitForExit(45000)) { Stop-Process -Id $check.Id -Force -ErrorAction SilentlyContinue; throw "$option timed out." }
    $check.WaitForExit()
    Get-Content -LiteralPath (Join-Path $resultsDirectory "$option.stdout.log")
    if ($check.ExitCode -ne 0) {
        Get-Content -LiteralPath (Join-Path $resultsDirectory "$option.stderr.log")
        throw "$option failed."
    }
}
$spotifyProfile = Join-Path $scratchDirectory ('spotify-lyrics-' + [Guid]::NewGuid().ToString('N'))
$spotifyCheck = Start-Process -FilePath $probeExe -ArgumentList "--spotify-lyrics-check `"$spotifyProfile`"" -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $resultsDirectory 'spotify-lyrics.stdout.log') `
    -RedirectStandardError (Join-Path $resultsDirectory 'spotify-lyrics.stderr.log')
if (-not $spotifyCheck.WaitForExit(45000)) {
    Stop-Process -Id $spotifyCheck.Id -Force -ErrorAction SilentlyContinue
    throw 'Spotify lyrics projection test timed out.'
}
$spotifyCheck.WaitForExit()
if ($spotifyCheck.ExitCode -ne 0) { throw 'Spotify lyrics projection test failed. See the isolated Spotify test logs.' }
Get-Content -LiteralPath (Join-Path $resultsDirectory 'spotify-lyrics.stdout.log')
$auditText = dotnet list $appProject package --vulnerable --include-transitive --format json
if ($LASTEXITCODE -ne 0) { throw 'Dependency audit could not complete.' }
$audit = ($auditText -join "`n") | ConvertFrom-Json
function Get-OptionalProperty($Value, [string]$Name) {
    if ($null -ne $Value -and $null -ne $Value.PSObject.Properties[$Name]) { $Value.$Name }
}
if (@(Get-OptionalProperty $audit 'logs' | Where-Object { $_.level -eq 'error' }).Count -gt 0) { throw 'Dependency audit reported an error.' }
if ($null -eq $audit.PSObject.Properties['projects']) { throw 'Dependency audit returned no project results.' }
$vulnerable = @(
    foreach ($project in $audit.projects) {
        foreach ($framework in @(Get-OptionalProperty $project 'frameworks')) {
            $packages = @(Get-OptionalProperty $framework 'topLevelPackages') + @(Get-OptionalProperty $framework 'transitivePackages')
            foreach ($package in $packages) {
                if (@(Get-OptionalProperty $package 'vulnerabilities').Count -gt 0) { $package }
            }
        }
    }
)
if ($vulnerable.Count -gt 0) { throw 'Release blocked: vulnerable dependencies require review.' }
Write-Host 'Release tests and dependency audit passed.'
