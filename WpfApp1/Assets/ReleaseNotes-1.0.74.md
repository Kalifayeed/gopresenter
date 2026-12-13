# GoPresenter 1.0.74

Multiview previews now load independently. Pressing Play no longer rebuilds the whole page or evicts earlier previews after two videos. All six visible previews load by default; the optional Load previews on demand setting starts each preview when requested without unloading other active players. Queue additions and deletions preserve unchanged visible players.

Multiview output changes prepare a separate muted player behind the current audience output. The outgoing video keeps moving and sounding during preparation. Once the incoming player is ready and aligned with its preview, sound switches to the incoming video and a 400 ms eased wipe reveals it. Four directions are shuffled through a complete cycle. No frozen screenshot is used. If preparation fails, the previous output continues.

Clear, Blackout, a new output request, monitor removal, and shutdown cancel pending handoffs. Closed output players release their native and browser resources. Playback still depends on the media source, available network bandwidth, and the computer's ability to decode multiple streams. Test the connected audience screen before live use.

Portable distribution remains GoPresenter.exe and the complete Assets folder. Installer distribution contains GoPresenterInstaller.exe and GoPresenterSetup.msi.
