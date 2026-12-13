# GoPresenter 1.0.78 — Music audio routing

Open Media > Music > Audio. Choose a Windows audio output and press Apply output. Music can use PC speakers, wired headphones, USB audio, a connected TV audio endpoint, or a paired Bluetooth output when Windows exposes it. This selection affects background music only. Projection-video audio and the Windows default output are unchanged. The selected device ID/name are remembered.

Named outputs are opened muted until VLC reports the requested DirectSound device. Connected devices are checked approximately once per second. If the named output disappears or verification fails, music is muted and paused; it is not deliberately redirected to another output. Device-loss detection is not instantaneous. Reconnection does not resume music automatically. Choose an output and press Play. Follow Windows default is an explicit opt-in to Windows routing changes.

Test selected output plays a one-second, low-level tone on the device currently selected in the dialog, without replacing the music playlist. Hardware listening is required to confirm the endpoint physically heard.

New settings start at 100% volume. Boost up to 200% is available only after enabling Allow volume boost in Audio. Existing saved levels above 100% are capped unless boost is explicitly enabled. Flat, Speech clarity and Warm music tones remain available. Boost can distort and is not a limiter.

Fade duration controls fade-in, pause and stop (0 to 5 seconds). Stop now remains immediate. Routing and ReplayGain changes briefly reopen the current track and restore its position and paused/playing state. The player stays muted while restoring its position.

Optional track ReplayGain uses existing gain and peak tags with VLC peak protection and zero fallback gain for untagged tracks. This is not an integrated-loudness scan, live normalization, a true-peak limiter, or protection against gain applied after ReplayGain.

Headphone cue uses a separate player and volume. Choose two different named outputs for music and cue, select a track in the music list and click Cue selected track. Cue never starts automatically or uses Windows default. Send cue to music stops cue and replaces the current music track from the cue position. Closing Audio stops cue/test audio but leaves music running. Independent wireless devices may have different latency; synchronized multi-output duplication is not included.

The stable DirectSound backend and 1.0.77 direct native-surface video handoff are retained. Service Health includes music routing and level settings. This candidate needs an audible rehearsal with the actual TV, headphones and Bluetooth devices, including unplug/reconnect tests, before live use.

Portable packaging remains GoPresenter.exe plus the complete Assets directory. Close the earlier version before launching this one. Version 1.0.77 is preserved.
