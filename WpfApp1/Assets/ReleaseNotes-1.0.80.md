# GoPresenter 1.0.80 — Classic Midnight music deck

The music popup now has twin animated vinyl decks, a digital clock, a separate searchable music library and a drag-and-drop play queue. Vinyl rotation represents playback state, not measured audio levels. Animation pauses when paused and avoids drawing when hidden or minimized. Audio spectrum analysis is not included in this release.

Browse folder adds music to the library without changing playback. Drag library songs, files, folders or M3U/M3U8 playlists onto the queue; drop in the upper or lower half of a row to insert before or after it. Drag queue rows to reorder them. Double-clicking a library song appends it; double-clicking a queue entry plays it. Search filters retain the original queue positions.

Remove deletes the selected queue entry; Clear upcoming retains only the current track. The current track cannot be removed while assigned to the transport. Queue edits preserve current playback and cancel silent preparation so the correct next track can prepare again. Editing during an audible crossfade is rejected until the transition finishes. Repeat/shuffle selections remain in effect; edits start a fresh shuffle cycle/history.

Save queue stores a named playlist in application settings; saving an existing name replaces it. Append saved adds a saved playlist without replacing the current song. Delete saved removes only the saved list. Import M3U adds a saved playlist and library entries without starting playback; Export M3U writes the current queue in UTF-8. Relative local paths are accepted on import; missing and unsupported files are omitted. Library paths are remembered on closing the deck. No music files are copied or deleted.

The routing and headphone cue tab, repeat/shuffle/auto-next and 5/10/15-second crossfades are retained. This is an internal portable candidate; prior portable releases remain unchanged.
