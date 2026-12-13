# GoPresenter 1.0.72

Multiview Go Live controls now use white text on red for videos not live and white text on green for the video confirmed on the audience screen. The colors remain readable while a preview is unloaded or a button is disabled.

When switching from Multiview, the audience display holds the previous visible frame while the next video opens. Once the new local video, web player, or capture feed reports readiness, the held frame reveals the new output with a randomly selected horizontal or vertical wipe. The live indicator changes only after the reveal. A failed or timed-out load keeps the held frame visible and reports the problem in Multiview instead of exposing a black screen.

The held frame is a still image; the previous video's motion and sound do not continue during loading. Test the transition with the actual secondary monitor and media sources before a live event. The portable package remains `GoPresenter.exe` plus `Assets`. The installer package contains `GoPresenterInstaller.exe` and `GoPresenterSetup.msi`.
