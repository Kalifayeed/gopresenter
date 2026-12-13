# Go Presenter Classic — Blue & Silver

## Design system

The default operator interface combines a navy chassis, recessed displays and raised silver controls. Blue identifies selected controls and primary actions. Red remains available for emergency and destructive actions. Theme content for audience slides and the music-deck skin preference are separate settings.

| Tokens | Purpose |
| --- | --- |
| `Console.Navy` #0B1631, `Console.Display` #101F42, `Console.Panel` #142849, `Console.Row` #172C50 | Chassis, recessed surfaces, panels and library rows |
| `Console.Selected` #295495, `Console.Steel` #6883A6, `Console.Edge` #626C7B | Selection, frames and outlines |
| `Console.Silver` #C4C9D1, `Console.Chrome` #E7EBF1 | Metal highlights and bevels |
| `Console.Text` #F1F6FF, `Console.Muted` #B1C6E0, `Console.Ink` #17263C | Text on dark and light surfaces |
| `Console.Focus`, `Console.Success`, `Console.Warning`, `Console.Alert` | Keyboard focus and semantic indicators |
| `Console.Font`, `Console.DigitalFont` | Segoe UI for controls and Consolas for digital readouts |
| `Console.ButtonPadding`, `Console.PanelPadding`, `Console.ControlHeight`, `Console.Radius`, `Console.Round` | Shared dimensions |
| `Console.Metal`, `Console.BlueMetal`, `Console.RedMetal`, `Console.Header`, `Console.Housing`, `Console.LCD`, `Console.Gloss`, `Console.Bevel`, `Console.Shadow` | Surface finishes, highlights and physical depth |

## Reusable controls

| Resource | Usage |
| --- | --- |
| `Console.Button` | Raised utility action with hover, pressed, selected, keyboard-focus and disabled states |
| `Console.PrimaryButton` | Blue primary action using the same geometry and feedback |
| `Console.Transport` | Circular transport button with scalable symbol and automation name |
| `Console.PanelFrame`, `Console.DisplayFrame` | Framed work areas and darker recessed readouts |
| Implicit input, tab, slider, scrollbar, progress and menu styles | WPF controls retain native input and accessibility behavior while sharing the palette |
| `LibraryResources.xaml` | Library list and tile styles, shared action buttons and the console style entry point |

For color or font changes, edit the relevant brush or font in `WpfApp1/Themes/ConsoleTokens.xaml`. Update related gradient stops when changing the finish of a surface. For new states or geometry, edit `WpfApp1/Themes/ConsoleControls.xaml` and use `ConsoleAppearance.IsActive` to indicate a persistent selection. Adjust library-specific visuals in `WpfApp1/Themes/LibraryResources.xaml`. Rebuild and run the portable gate before distributing a palette change. The native Windows caption is set separately in `WpfApp1/Helpers/AppIdentity.cs`.

Use Interface size in the main toolbar to change operator UI scale. The automatically saved value is applied to operator window content. Windows animation settings govern the deck's rotating-record effect. Named music-deck schemes remain selectable. Audience slide themes continue to use their own settings.

## Music deck

The popup has a digital position readout, now-playing and next-track panels, seek and rapid skip, play/pause, previous and next, stop and fade-stop, mute, and master volume. The queue and library use virtualized table rows. The queue supports insertion by drag and drop, row reordering, keyboard-accessible move controls, imported tracks, and named playlists. The library supports metadata sorting and filtering by artist, album and genre. Metadata is loaded in batches after the popup is shown. Windows media property support varies by file type and tag availability. Missing tags fall back to the filename for the title and blank fields for other metadata.

Playback, cue, device routing, repeat, shuffle, auto-next and crossfade use the existing music session. Mute applies to both music decks through a transition.

## Verification

Run `GoPresenterSetup/Test-Release.ps1` to build and test the source. The console probe uses a separate test database and exports `Classic-operator-console.png` and `Classic-music-deck.png` to `artifacts/design`. It opens Songs, Scripture, Announcements, Media, Presentations and Themes. It checks Blackout and both preview containers at the sixteen combinations of 1366×768, 1920×1080, 2560×1440 and 3840×2160 at 100%, 125%, 150% and 200% using simulated logical window sizes. It records the time from popup construction to the first rendered frame. Probe and test logs are in `artifacts/test-results`. The portable executable is built with `GoPresenterSetup/Build-Portable.ps1`.

The size probe covers the main shell. Actual monitor DPI changes, every modal at every scale, extended show operation and wireless display and audio endpoints require on-device validation. Some legacy semantic accents and native dialogs retain their own styling. The rotating record reflects play state. Spectrum visualization and artwork display are outside this release. Release screenshots use fixture data.

On this machine, Windows accepted explicit routing to Speaker / Headphone (Realtek) for the policy and WebView2 probes and rejected the endpoint named Digital Output. The probes log each rejected endpoint and still require a verified explicit route to pass. The video pause/resume regression test waits for asynchronous seek completion and covers resuming when a seek is settling.

## Source changes compared with portable 1.0.82

- Added `docs/CLASSIC-BLUE-SILVER.md`
- Added `GoPresenter.StartupProbe/ConsoleUiProbe.cs`
- Modified `GoPresenter.StartupProbe/Program.cs`
- Modified `GoPresenter.Tests/VideoAudioTests.cs`
- Modified `GoPresenterSetup/Test-Release.ps1`
- Modified `SOURCE-ORIGIN.json`
- Modified `WpfApp1/App.xaml`
- Modified `WpfApp1/App.xaml.cs`
- Added `WpfApp1/Assets/ReleaseNotes-1.0.83.md`
- Modified `WpfApp1/Data/DatabaseService.cs`
- Modified `WpfApp1/Helpers/AppIdentity.cs`
- Added `WpfApp1/Helpers/ConsoleAppearance.cs`
- Added `WpfApp1/Helpers/MusicMetadata.cs`
- Modified `WpfApp1/Helpers/MusicPlayer.cs`
- Modified `WpfApp1/Helpers/MusicSession.cs`
- Modified `WpfApp1/MainWindow.xaml`
- Modified `WpfApp1/MainWindow.xaml.cs`
- Modified `WpfApp1/OutputWindow.xaml.cs`
- Modified `WpfApp1/Program.cs`
- Added `WpfApp1/Themes/ConsoleControls.xaml`
- Added `WpfApp1/Themes/ConsoleTokens.xaml`
- Added `WpfApp1/Themes/LibraryResources.xaml`
- Modified `WpfApp1/Views/AnnouncementEditDialog.xaml`
- Modified `WpfApp1/Views/AnnouncementsView.xaml`
- Modified `WpfApp1/Views/MediaEditDialog.xaml`
- Modified `WpfApp1/Views/MediaView.xaml`
- Modified `WpfApp1/Views/MultiviewWindow.xaml`
- Modified `WpfApp1/Views/MusicDeckSkin.xaml`
- Modified `WpfApp1/Views/MusicDeckWindow.cs`
- Modified `WpfApp1/Views/OrganizationSetupWindow.xaml`
- Modified `WpfApp1/Views/PresentationsView.xaml`
- Modified `WpfApp1/Views/PreviewBarView.xaml`
- Modified `WpfApp1/Views/ScheduleView.xaml`
- Modified `WpfApp1/Views/ScriptureView.xaml`
- Modified `WpfApp1/Views/SectionNavBar.xaml`
- Modified `WpfApp1/Views/SectionNavBar.xaml.cs`
- Modified `WpfApp1/Views/ServiceHealthWindow.cs`
- Modified `WpfApp1/Views/SongEditDialog.xaml`
- Modified `WpfApp1/Views/SongsView.xaml`
- Modified `WpfApp1/Views/StartupWindow.cs`
- Modified `WpfApp1/Views/ThemeEditDialog.xaml`
- Modified `WpfApp1/Views/ThemePickerDialog.xaml`
- Modified `WpfApp1/Views/ThemesView.xaml`
- Modified `WpfApp1/Views/VideoAudioWindow.cs`
- Modified `WpfApp1/Views/VinylDeck.cs`
- Modified `WpfApp1/WpfApp1.csproj`
