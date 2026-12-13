# Music popup performance — 1.0.81

Measured on this PC against the preserved 1.0.80 development source. The isolated WPF harness lives in `../music-popup-benchmark`. It supplies 1,000 queue entries and a persisted library of 10,000 synthetic local paths, injects read/save delegates and does not read or modify the real library/settings. MusicSession construction precedes timing; these are popup timings, not complete application startup or audio-engine startup. Windows are rendered offscreen. Five opens per process: one first open and four repeated opens. Background applications and compositor timing can affect results.

| Metric | 1.0.80 | 1.0.81 |
|---|---:|---:|
| First open: constructor | 4,973.6 ms | 1,133.1 ms |
| First open: first rendered frame | 5,471.2 ms | 1,656.5 ms |
| Repeated opens: median constructor | 1,272.1 ms | 24.1 ms |
| Repeated opens: median first rendered frame | 1,466.3 ms | 261.1 ms |
| Repeated opens: median fully populated/dispatcher idle | 1,491.9 ms | 366.8 ms |

The repeated-open median first-frame reduction was about 82%. Full deferred restoration was also faster, rather than only moving the same delay past first paint. These measurements do not promise a fixed loading time on other machines, with network libraries, or on the first native audio initialization.

The richer chrome controls allocate more UI objects during initial construction. The optimization is primarily less blocking work, hash-based deduplication, deferred output controls and cached animation drawings, rather than a claim that total initial allocation decreased. Playback/native audio settings and the video engine were not changed.

Reproduce with the benchmark project using its default MusicSource for 1.0.81, and `-p:MusicSource=../music-1.0.80/WpfApp1/WpfApp1.csproj` for the baseline. Build into separate output directories before running each executable. Raw results are retained alongside the harness in `baseline-results.log` and `final-results.log`.
