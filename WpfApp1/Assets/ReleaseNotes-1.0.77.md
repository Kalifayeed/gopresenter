# GoPresenter 1.0.77

Multiview now switches directly between native audience output surfaces after the incoming video is ready and aligned. The 300 ms compositor-thumbnail crossfade and its temporary overlay window have been removed for both local files and YouTube. This avoids the additional full-screen blend implicated in reported pixelation during wireless extended-display transitions.

The outgoing video continues during preparation. Independent muted previews, synchronization, standby reuse, cancellation, and failure recovery are retained. Direct switching applies to every connector type because a wireless receiver may report HDMI.

This is a transition-regression workaround, not a guarantee of wireless transport quality. Validate the candidate on the actual casting receiver before live use.

Portable packaging: GoPresenter.exe plus the complete Assets folder. Close the previous version before launching this release. Version 1.0.76 is preserved for comparison.
