# GoPresenter 1.0.70 — local reliability release candidate

## Startup repair: 1.0.70.1

The original build could terminate before its main window appeared on this PC. Windows recorded a native access violation in VLC's `libmmdevice_plugin.dll`. A separate WPF-thread startup probe reproduced the failure; the earlier audio tests ran on a different thread model and missed it. Both VLC players now explicitly use the bundled DirectSound audio output backend. The release checks now include an isolated WPF startup and silent-audio playback probe, with a timeout, so a native crash fails the release gate rather than escaping the regression suite. WebView2/YouTube playback is unchanged by this audio-backend repair.

The repaired executable identifies itself as **1.0.70.1**. At the user's request the repaired package replaces the failed candidate at the existing `Portable\1.0.70` location; the original candidate is retained separately for diagnosis. This is a repair of an internal candidate, not a silent replacement of a public signed release.

This is the first local-hardening stage, not a certification that the entire production roadmap is complete. Cloud hosting, individual accounts and server-side authorization remain deferred, as requested. This portable build is unsigned; rehearse before using it during a service.

## Run and share

Keep `GoPresenter.exe` and the entire `Assets` folder together. Zip these two items to share the application. Extract the ZIP before running; do not run directly inside the archive. No separate .NET installation is needed for this Windows x64 build. YouTube playback still requires the Microsoft Edge WebView2 Runtime and an internet connection. Some videos prohibit embedded playback; the application does not bypass those restrictions.

Portable refers to the application binaries, not the library: songs, settings and schedules remain in `%APPDATA%\GoPresenter` on each computer. Browser data is now in `%LOCALAPPDATA%\GoPresenter\WebView2`, rather than beside the executable. Moving between versions no longer needs a new browser profile for each release. Existing adjacent browser caches are not deleted or copied automatically.

## Service Health

Open **Health** on the main toolbar to see connected displays, output state, browser-runtime availability, network availability, cloud-sync status, application memory and media-file checks. Online links are flagged for rehearsal rather than declared playable. File checks detect missing, unreadable or empty files; they do not prove codec compatibility or audio routing.

**Back up now** creates and verifies a library snapshot. Startup also takes a snapshot before opening an existing library when a backup is due (once a day or when the application version changes). Database upgrades are transaction-based and versioned. A failed backup or migration stops startup instead of continuing without protection.

Backups include the SQLite and LiteDB databases plus the saved schedule, if present. They include local songs, scripture data, settings and media references, but **not original videos, audio files or presentation files**. Back those up separately. Backups may contain saved connection credentials and other private settings: keep them private, never include them in public diagnostic uploads, and use encrypted storage when copying them elsewhere.

**Verify backup** checks hashes and database readability. **Restore on restart** validates a selected backup and asks for confirmation, then replaces the library on the next launch. Clear the live audience output first. Restore keeps a pre-restore safety copy and an interruption-recovery journal. Restoring local files does not undo changes already synchronized to a remote server. Do not run an older release against a newer library without a compatible backup.

Backups and restore-safety copies are retained under `%APPDATA%\GoPresenter`; there is no automatic deletion policy yet. Monitor disk space. Use **Open backups** and copy verified snapshots to a separate disk periodically. For the most consistent service snapshot, finish editing and importing before backing up.

**Export diagnostics** creates a ZIP of the current report and bounded structured logs. It excludes library databases and browser profiles. Common credentials, URLs and the user-profile path are redacted; labels and some error/file details may remain. Review the ZIP before sharing it.

## Video and multiview

- Live transport commands now reject stale sources and invalid seek positions.
- YouTube seek and play/pause state are applied together. A delayed old resume can no longer overwrite a newer seek.
- **Economy previews** is on by default: unloaded tiles wait until you press Play, and at most two requested non-live previews are kept active in addition to the live source. This reduces simultaneous decoder/browser work. It is not a hard RAM limit.
- Preview a tile before choosing Go Live. Switching previews can unload another non-live preview; the audience source remains separately controlled.
- Fixed a requeue issue where adding another item to the current page could fail to refresh the visible tiles. Unload/requeue/delete behavior has an automated regression check.

## Music

- Folder discovery runs away from the interface thread and supports cancellation when another folder is chosen or the player closes. Existing playback continues while discovery runs; loading the completed playlist stops the previous track.
- Supported folder extensions include MP3, FLAC, MP4/M4A, WAV, OGG, Opus, AAC and others supported by the bundled player. Files must actually contain supported media; an extension alone is not a playback guarantee. MP4 is played as audio in the music player.
- The new **Tone** button offers Flat, Speech clarity and Warm music equalizer presets. The selection is remembered. Colored presets apply a modest preamp reduction for headroom; choose Flat for an unchanged equalizer response.
- Independent music volume retains the existing 0–200% range and saved value (125% for a fresh setting). Boost above 100% can distort a loud recording; listen on the actual output device. These presets are not automatic loudness normalization or a limiter.
- Missing or unplayable tracks now show an error instead of silently failing. Choose Next or select another file to continue.

## Security and release process

Release scripts no longer embed `RemoteDb.txt`. Existing explicitly configured connections can still work; a recipient without one runs locally. The legacy direct-database cloud architecture has not been replaced by a secure API yet. Do not distribute shared database credentials to recipients. Previously distributed credentials need rotation during the server migration; this release cannot revoke them automatically.

The obsolete desktop test switches are disabled, and the old hardcoded credential test routines were removed. The vulnerable SQLite native dependency was updated, warning suppression removed, and package locks added. Release scripts run regression checks and a dependency audit, refuse to replace an existing release, retain debugging symbols outside the shareable folder, and record executable/player hashes in `Assets\Release.json`. Signing is supported but no signing certificate was supplied for this build.

## Rehearsal still required

Before a live service, test local and online video play/pause/seek on the real audience monitor; check music volume down and up, every tone preset, mute and the actual sound device; load a representative large folder; remove and requeue media; rehearse monitor disconnection/reconnection and mixed display scaling; and run a full-length session. Automated regression tests do not replace this hardware rehearsal.

The repository's `docs/PRODUCTION-READINESS.md` records remaining production work and the release procedure. GitHub automation is prepared locally, not activated or verified remotely until the changes are reviewed and pushed.
