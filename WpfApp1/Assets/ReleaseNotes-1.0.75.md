# GoPresenter 1.0.75

The audience handoff now uses a short live crossfade rendered by Windows Desktop Window Manager. It no longer changes and repaints the entire output window region on every animation frame, and its animation loop runs independently of the operator UI dispatcher. The current video continues while the next source prepares. Switching waits for playback readiness, including when returning to a cached YouTube player.

Two output windows are reused across handoffs. The spare player pauses and hides between switches instead of destroying and rebuilding its browser each time. Local output does not initialize a browser, and an unused confidence screen no longer decodes another copy of the video. Reconnecting the confidence screen resumes local video at the audience position.

Multiview keeps independent playback. Routine preview position updates run once per second at background priority and are coalesced when the controls are busy. Play, Pause, and Seek commands remain immediate. Loading local previews is staggered to reduce startup bursts. Buffering and delayed progress notifications no longer trigger spurious seek commands that cause more buffering.

Validation includes playback continuity, output reuse, seek-versus-delay regression tests, web-player command tests, and an isolated moving-video stress probe with six 720p previews and five handoffs. That probe does not reproduce wireless TV transport latency or every network stream. Rehearse with the actual audience display before live use.

Portable: GoPresenter.exe plus the complete Assets folder. Installer: GoPresenterInstaller.exe plus GoPresenterSetup.msi.
