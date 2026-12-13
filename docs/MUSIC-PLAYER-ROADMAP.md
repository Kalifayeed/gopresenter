# Music player implementation roadmap

## Baseline and constraints

Baseline: Portable 1.0.77. Development occurs in an isolated source copy under Portable/.development/music-1.0.78. Existing source changes and release folders are preserved. The source was already uncommitted; SOURCE-ORIGIN.json records the baseline, and SourceSnapshot.json identifies the actual candidate source by file hashes. Keep the DirectSound backend because the original mmdevice backend crashed on this PC. Music routing remains separate from projection-video audio.

## Stage 1 — Music output routing (1.0.78)

1. Enumerate Windows playback endpoints through DirectSound; expose descriptive names and stable GUIDs.
2. Offer Follow Windows default and explicit device selection, refresh and low-level test tone.
3. Persist the selected device ID and name. Never select a similarly named replacement automatically.
4. Open named outputs muted; verify VLC's reported device before releasing music.
5. Poll fresh endpoint availability approximately once per second. Mute/pause on loss; require manual resume after return.
6. Report selected/current routing in the player and Service Health.

Exit gate: silent native playback verifies the reported named route; simulated disappearance pauses playback; reconnect does not auto-resume; Windows default and video paths are unchanged. Audible TV/Bluetooth/headphone testing remains hardware acceptance.

## Stage 2 — Levels, tagged normalization and fades (1.0.78)

1. Default new music settings to 100%; require explicit opt-in for the existing 100–200% boost range.
2. Preserve existing tone presets and preamp headroom. Clearly identify boost distortion risk.
3. Add configurable fade-in, pause and stop with an immediate Stop now action.
4. Offer VLC track ReplayGain and tagged peak protection, with zero fallback gain for untagged tracks.
5. Reopen playback deliberately for output/ReplayGain changes, restore position/state, and keep muted until position restoration completes.

Exit gate: level bounds, fade endpoint math, actual fade-stop cancellation, paused routing and position restoration tests. Do not describe tagged ReplayGain as a limiter or universal normalization.

## Stage 3 — Private headphone cue (1.0.78)

1. Separate playback instance, output and volume for selected-track preview.
2. Require two different explicit endpoint IDs for music and cue; disallow ambiguous default-device cueing.
3. Provide cue play/pause, stop, seek and Send cue to music from the current cue position.
4. Stop cue before music routing changes or handover. Closing the dialog stops private/test audio only.

Exit gate: route-separation policy tests, visual/accessibility review, and hardware acceptance with two physical endpoints. Cue must not restart when a disconnected device returns.

## Stage 4 — Release validation (1.0.78)

Run application and web regressions, native WPF startup/audio checks, dependency audit, dialog layout review and portable package/hash verification. Preserve 1.0.77 and produce a separate 1.0.78 candidate with source hashes and release notes. Test silently during automation; physical listening is a separate acceptance step.

## Stage 5 — Measured audio processing (future release)

1. Establish a decoded-PCM signal path and reference test fixtures before changing processing.
2. Add music-specific stereo peak meters and clipping indicators (not whole-device meters that include other apps).
3. Add an optional limiter; measure attack/release, overshoot, intersample peaks, bypass and latency.
4. Add an offline loudness scan with cached track gain/peak data and a documented loudness target. Verify untagged and mixed-format playlists.
5. Test combined EQ, normalization and volume boost; meter before and after the relevant gain stages.

Exit gate: measured signal fixtures and audible comparison. No limiter or LUFS claim without measurements. This DSP stage is not included in 1.0.78.

## Stage 6 — Simultaneous multiple outputs (future release)

1. Distinguish private cueing from sending the same music to multiple devices.
2. Measure each output's latency, clock drift and reconnect behavior.
3. Add per-output gain, delay calibration and resampling/clock correction where feasible.
4. Offer duplication only with a clear synchronization status and documented limits for Bluetooth/Miracast.

Exit gate: long-session drift and echo tests on actual mixed wireless devices. Independent players alone do not constitute synchronized output. This stage is not included in 1.0.78.
