# GoPresenter 1.0.73

Startup now shows a small loading window while the library's recovery and backup checks run on a background thread. Database opening still waits for those checks to complete safely.

The audience output no longer initializes the native capture engine at startup. It is loaded when a capture feed is first played. Cloud song synchronization starts after the main window renders.

The 64-bit portable release keeps its video engine in Assets instead of embedding and extracting it at launch, omits the unused 32-bit engine, and disables executable compression to avoid startup decompression. Keep the entire Assets folder beside GoPresenter.exe when moving or sharing the app.

Startup timing milestones are recorded in Service Health diagnostics. First launch on a new computer can still take longer while Windows checks the files and the bundled .NET runtime extracts its own native components.
