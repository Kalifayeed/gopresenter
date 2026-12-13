# GoPresenter 1.0.76

Multiview now runs in a separate, lightweight preview process. All visible videos retain independent playback, while preview layout, decoding callbacks, and browser events no longer share the operator window's WPF dispatcher and render process. Commands and state responses pass through an ordered, current-user-only local pipe. The helper does not open the library, initialize cloud accounts, or claim the main application's single-instance lock. It closes when Multiview or its parent closes.

Standby output players retain paused local decoders instead of synchronously closing them at every handoff. Cached local sources resume at the requested position without reopening. This removes the multi-second decoder teardown stall observed in stress testing. Scrubbing is enabled for actual video after opening without breaking audio-only playback.

The projection remains at the connected display's native physical pixel dimensions. Crossfades now check both compositor source sizes against the destination pixel size; a mismatch uses a direct ready-video handoff instead of enlarging or stretching a lower-resolution compositor surface. YouTube embeds are explicitly sized to their viewport at startup and on resize.

Service Health reports the projection surface, decoded local source resolution, YouTube's reported stream quality and physical browser viewport, plus display resolution, refresh rate, and connection type. These distinguish application scaling from source quality and wireless compression. YouTube selects available stream quality; GoPresenter does not use the unsupported quality-forcing API. A 1080p file may still contain soft focus or compression already in the source, which projection settings cannot recover.

Validation includes independent six-video playback, five handoffs between different local sources, local decoder reuse, source-resolution checks, message serialization, browser sizing, and command regression tests. Performance measurements are diagnostic runs, not guaranteed latency for every device or stream.

Portable packaging remains GoPresenter.exe plus the complete Assets folder. Both the main window and preview helper run from that same executable. Close the older version before starting this release.
