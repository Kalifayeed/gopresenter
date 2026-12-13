# Production readiness and delivery status

## Scope of 1.0.70

The user selected local reliability first, with secure cloud hosting and individual accounts staged. This release is an internal portable candidate. It is not a complete enterprise rewrite or a claim of production certification.

| Area | Delivered foundation | Remaining production work |
| --- | --- | --- |
| Data protection | Versioned transactional SQLite baseline migration; automatic startup and manual snapshots; online SQLite backup; logical LiteDB copy; checksums; verified restore request; rollback journal and safety copies | Retention policy, encrypted/off-site backups, cross-database transaction coordination, disk-full/power-loss drills on real storage, documented RPO/RTO targets |
| Playback | Active-source transport coordinator, invalid/stale command rejection, atomic web seek/state command, delayed-command regression protection | Full shared playback state machine, cancellation across all engines, output-device routing, reconnect behavior certification, drift measurements and soak tests |
| Efficiency | On-demand economy multiview previews, bounded requested preview count, background/cancellable music folder enumeration, reused browser-data location | Thumbnail cache budgets, large-library paging/search profiling, CPU/GPU/RAM instrumentation including subprocesses, measured performance budgets |
| Audio | Saved Flat/Speech/Warm tone presets, existing boost preserved, visible playback failure reporting | Loudness analysis, compressor/limiter, ducking, crossfade, explicit device selection and measured output levels |
| Diagnostics | Health window, media preflight, sync status, rolling redacted logs, opt-in diagnostic export | Full recovery-state UI, correlation across playback engines, event retention/privacy review, audited failure classification and safe shutdown cancellation |
| Delivery | xUnit and web-player regression suites, locked NuGet dependencies, dependency audit gate, Windows CI definition, candidate manifests, optional Authenticode signing | CI execution after push, reviewed clean source revision, signing certificate, signed updates and rollback policy, clean-PC installer verification, SBOM/license and native-library vulnerability review |
| Service workflow | Existing schedules/autosave retained; readiness report added | Schedule undo/history, service timers, rehearsal mode, cue annotations, operator shortcuts and accessibility review |
| Security/cloud | No embedded remote database secret in release builds; old credential-bearing desktop test routines removed; local-first startup without cloud configuration | Authenticated API, individual accounts, MFA, server-enforced organization/role isolation, short-lived tokens, credential rotation, security review and audit records |

NuGet auditing only reports vulnerabilities known to its configured advisory source. A clean result is not proof that every native/browser/media component is vulnerability-free.

## Cloud migration staged, not deployed

The desktop still contains its existing PostgreSQL sync implementation for explicitly configured installations. Do not ship shared database credentials as a substitute for an authenticated API. Hosting selection, account model and data-migration approval are required before deploying a replacement service.

Planned boundary: the desktop holds only per-user/session credentials and talks to an HTTPS API; the API authenticates every request and enforces organization, branch and role access server-side. The database is accessible to the service, not public desktop clients. A migration must preserve pending offline changes and reconcile revisions, followed by revocation/rotation of credentials used by old clients. These are design requirements, not implemented functionality in this release.

## Reproducible validation

From the repository root on Windows, with .NET 10 SDK and Node.js installed:

```powershell
dotnet restore GoPresenter.slnx --locked-mode
.\GoPresenterSetup\Test-Release.ps1
.\GoPresenterSetup\Build-Portable.ps1
```

The final command runs the checks again by default. `-SkipChecks` is for an already-tested identical source snapshot, not a production bypass. Test results are retained in `artifacts/test-results`. Portable staging and PDB symbols are retained in `artifacts/portable`. The release folder contains only the executable and Assets. `Assets/Release.json` records hashes, Git base commit, dirty-working-tree status and signature status; a dirty commit identifier alone does not reproduce the uncommitted source.

Development restore uses `packages.lock.json`; single-file publishing uses the separate, enforced `WpfApp1/packages.portable.lock.json`. Publishing must not rewrite the development lock. SDK/dependency upgrades require deliberately regenerating and reviewing both lock sets before the release gates can pass.

For a signed candidate, provision an appropriate signing certificate and Windows SDK SignTool, then run:

```powershell
.\GoPresenterSetup\Build-Portable.ps1 -RequireSigned -CertificateThumbprint '<certificate thumbprint>' -SignToolPath '<full path to signtool.exe>'
```

Use a new version for every published build. The script refuses to overwrite a version folder. Signing validates publisher identity and file integrity; it does not certify application correctness or guarantee SmartScreen reputation. Do not disable OS protections to distribute an unsigned candidate.

The MSI/bundle script also excludes embedded database credentials and runs the check gate. The 1.0.70 delivery is the portable build; the installer is not rebuilt or validated as part of this delivery.

The `.github/workflows/desktop-quality.yml` workflow performs Windows restore/tests/audit and publishes a portable CI artifact. Dependabot configuration is included. Both remain local changes until reviewed and pushed; no remote workflow success is claimed.

## Verification recorded for this candidate

### Startup repair 1.0.70.1

The original package failed before showing the main window on the target PC. Windows Application Error events identify `libmmdevice_plugin.dll` 3.0.21 and access violation `0xc0000005`, offset `0x4427`. An isolated probe that creates a WPF window on an STA thread reproduced the same module/offset failure without opening the user's library. The previous native-player unit test ran in the test runner's thread environment and did not exercise this path.

The shared VLC instance factory now selects DirectSound for both music and audience output, avoiding the failing MMDevice initialization path. The alternative backend is provided by VLC itself ([VideoLAN source](https://github.com/videolan/vlc/blob/3.0.x/modules/audio_output/directsound.c)). The revised isolated WPF probe passes initialization, equalizer setup, silent WAV playback, seek, pause/resume, volume changes and disposal. `Test-Release.ps1` runs that probe in a separate process with a 60-second timeout in addition to the 19 .NET and two JavaScript tests. A native crash or hang fails the gate. Audio playback verification requires a working Windows audio device; a headless CI runner without one may fail this hardware-dependent probe and must not be reported as a verified audio pass.

The original failed internal candidate is retained separately when applying this repair to the user's requested `Portable/1.0.70` path. The corrected binary's file/assembly version is 1.0.70.1 and its informational version is 1.0.70-hotfix.1. General release immutability remains the policy; this exception repairs the unshipped, unsigned local candidate at the user's requested location.

Target-PC verification on 2026-10-28: the repaired executable at `H:\Apps\GoPresenter\Portable\1.0.70\GoPresenter.exe` opened the visible `GoPresenter v1.0.70.1` main window and loaded the existing song library. The process remained responsive with no new application crash event during verification. Package hashes were checked after replacement. The original package was copied and verified at `H:\Apps\GoPresenter\Recovery\1.0.70-before-startup-repair-20261028-190450`. Startup created its normal version-change library backup; no manual library restore or cloud migration was performed. Only one display was connected, so this does not establish two-monitor playback correctness.

- 19 isolated .NET regression tests passed, including backup/restore integrity, interrupted restore, migration rollback/future-version rejection, invalid schedules, fresh-backup fallback, stale playback commands, log redaction, folder discovery and multiview unload/requeue/delete.
- Two Node.js web-player tests passed for queued seek/pause state and delayed resume ordering.
- Native LibVLC creation and all tone presets were exercised without playing audio. Volume-range tests check the configured values, not acoustic gain.
- Dependency audit reported no known vulnerable packages after the SQLite native update.
- Tests use temporary test libraries. No user library restore, remote database migration, real song download or live two-monitor test was performed.

## Manual release acceptance

Record hardware, Windows version, display scaling, output/audio devices, media sample types, measurements and pass/fail results. Before general distribution require:

1. Clean Windows x64 run, WebView2 present/absent behavior, no-admin standard-user permissions, read-only application folder, path with spaces and ZIP extraction.
2. Local MP4 and permitted YouTube playback: preview only, Go Live, paused seek, playing seek, rapid repeated seeks, source replacement, ending, failures, clear, unload, requeue and deletion.
3. Output reconnect, primary-monitor changes, mixed DPI, blackout/emergency overlays and confidence-screen behavior.
4. Audio listening test with down/up/mute, tone presets, boost clipping checks, track transitions, missing files, FLAC/MP3/MP4, large folder import and device changes.
5. Recovery on a disposable copy of a realistic library: full backup, checksum failure, scheduled restore, interrupted restore and compatible-version rollback. Preserve a separate known-good backup before touching a real library.
6. A representative full service and extended soak, including network loss, unavailable video, sleep/resume and repeated preview creation/disposal. Set and measure performance/reliability targets before claiming readiness.
7. Human source/security review; committed/tagged source with explicit authorization; signed artifacts; inventory of bundled licenses and dependencies; approved release notes and support/rollback instructions.

No automatic update service or production cloud resource is created by this work. Source changes are not committed or pushed without the user's authorization.
