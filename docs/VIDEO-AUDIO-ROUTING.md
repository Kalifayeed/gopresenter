# Video audio routing

UI: Main toolbar > Video audio, or Multiview > Video audio. The latter sends an IPC request to the main application so its saved settings/database remain owned by the main process.

NAudio enumerates active Windows render endpoints and their DirectSound endpoint GUIDs. Named local playback uses VLC with that explicit GUID. Browser policy is applied only to existing audio sessions whose process IDs belong to the configured WebView environment. Early browser/GPU/renderer processes without audio sessions are deliberately excluded. The Windows audio service rejects setting preferences for processes before an audio session exists; this was verified in isolated probes.

For a new named browser route, the controlled WebView is prepared before navigating to real video: a Web Audio signal with gain 1e-8 registers the utility audio process, Windows routing is applied and read back, and the context is closed. Video output remains guarded until confirmation. This uses no microphone or capture permission. A one-second device check pauses/mutes on named-output loss and never automatically resumes on reconnect.

The private Windows AudioPolicyConfig ABI identifiers and method layout were checked against EarTrumpet's published interface declarations (technical API definitions; no application implementation copied):

- https://github.com/File-New-Project/EarTrumpet/blob/master/EarTrumpet/Interop/MMDeviceAPI/IAudioPolicyConfigFactoryVariantFor21H2.cs
- https://github.com/File-New-Project/EarTrumpet/blob/master/EarTrumpet/Interop/MMDeviceAPI/IAudioPolicyConfigFactoryVariantForDownlevel.cs
- https://github.com/File-New-Project/EarTrumpet/blob/master/EarTrumpet/DataModel/WindowsAudio/Internal/AudioPolicyConfigService.cs

This ABI is undocumented by Windows and can change. Both known interface identifiers are attempted; errors fail visibly and browser audio stays guarded. No global default is changed, no ClearAll operation is used, and prior per-process roles are restored at shutdown. Session readiness does not prove acoustic delivery to an absent TV or Bluetooth speaker.

Verification includes an isolated process preference set/read-back/restore, an isolated WebView utility audio-process route with its own temporary browser profile, a generated blue/silent MP4 for named local device/seek/pause/resume/default-switch checks, and signal-bearing WAV files with known silent edges for analysis and overlap checks. No user recordings or live settings are modified by these probes.
