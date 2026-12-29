# WP15 shadow-only workstation benchmark

This source benchmark measures the D3D12 shadow path for [#113](https://github.com/DaveBeusing/Groundwork/issues/113). The underlying implementation is Groundwork master `f10ab3fc51ef4a0d0796d6d3a2cf9c252dde7fb8`. The timing hooks activate only for this test and existing explicit timing fixtures.

## Reproduction

Run from a clean checkout in a Windows x64 desktop session. Use a new results directory and keep the adapter, driver and power plan fixed.

```powershell
pwsh -NoProfile -File benchmarks/Measure-Wp15Shadows.ps1 -Adapter Hardware -Pairs 5 -Frames 2000 -OutputDirectory ./artifacts/wp15-workstation
```

Each pair starts a fresh Release test host. Both variants use the same deterministic 32-step route, 32 warm-up frames per variant and phase, and 2,000 measured frames per variant and phase by default. Odd pairs run shadows off first. Even pairs run shadows on first. The runner preserves metadata, locked restore/build logs, raw per-frame JSON, and TRX results. It checks the adapter and driver, shader and scene hashes, sample count, route step alignment, diagnostic state and variant order before pooling. Use `-Adapter Warp -Pairs 1 -Frames 16` with another output directory for a short harness check.

## Scene and measured intervals

The 1920 × 1080 offscreen fixture uses four immutable packed-normal meshes with 4,612 triangles. Receiver grids sit at 24 m and 48 m with geometry that occludes light on both. Both variants retain the same geometry, tint, directional sunlight and distance fog. Exactly one input changes within a pair, the shadow-enabled flag. Midday uses a higher moving light, low sun a shallower moving light and quick turns alternate camera yaw while the light moves. Each shadow-enabled measured frame records two native cascade passes. The disabled variant records zero. Two untimed pixel probes per phase check matched depth and visible darkening.

- The direct queue GPU frame interval starts before Clear and ends before the color/depth readback transfer. The terrain interval covers GPU execution of the terrain draw after target binding. Each shadow interval includes the cascade transitions, clear and draw. The fixture uses the same GPU readback copy and waits for retirement in each variant. CPU pixel extraction occurs only at the two untimed probe points.
- CPU recording starts before shadow preparation and ends after command-list close. The resource ledger stays enabled for both routes to report native backing. The timings include this instrumentation and whole-frame recording. The shadow CPU interval covers cascade setup, caster selection and the recording of both cascades on the render thread, and the managed bytes allocated in it. The contract limits are 300 µs at p99 and zero bytes after warm-up.
- Per-pair and pooled summaries use nearest-rank p50, p95 and p99. Incremental GPU time is the sum of the two enabled cascade times and the enabled terrain time minus the disabled terrain time at the same step of the same pair. The relative GPU frame change compares the enabled and disabled percentiles of the recorded frame interval.

This comparison isolates the shadow flag in a serialized source fixture. The installed WYU Far Horizon comparison with Package B, E and fixed G state, real Present and the #88 reference hardware remains open. The former relative limits of #113 no longer apply; the relative change is reported only. The production budget, the full WP15 toggle and default activation require their own qualification.

## Workstation results

The source run used clean commit `bbc4845783d519f9b46acf8f3a09f3a336c23f9b`, Windows x64 build 26300, .NET SDK 10.0.403, the Balanced power plan and an NVIDIA RTX PRO 5000 Blackwell Laptop with driver 32.0.15.9653. The Core Ultra 9 285HX host has 24 cores and 68,137,205,760 bytes of RAM.

Five pairs passed. Each phase contains 10,000 matched frames per variant, for 60,000 measured frames in all. Every enabled frame recorded both cascade passes. Shadow backing after the measured sequence was 8 MiB live and zero retained. Geometry backing matched across variants. Two untimed pixel controls per phase and pair confirmed visible darkening and unchanged depth. Six related regressions passed in separate test hosts, including the WARP and NVIDIA Debug Layer/DRED cases for the first edited Present.

| Phase | GPU frame p95 off / on (ms) | Cascades p95 (ms) | Terrain p95 off / on (ms) | Incremental GPU p95 / p99 (ms) | Frame delta p95 / p99 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Midday | 0.224 / 2.457 | 0.168 | 0.189 / 2.245 | 2.242 / 3.834 | +996.0% / +1343.5% |
| Low sun | 0.224 / 2.187 | 0.144 | 0.189 / 1.944 | 1.936 / 2.893 | +877.1% / +999.9% |
| Quick turns | 0.218 / 2.164 | 0.163 | 0.182 / 1.884 | 1.941 / 3.408 | +890.3% / +1141.5% |

Among the measured passes, the shadow-enabled terrain pass had the highest p95 in each phase. Pooled results exceed the issue's absolute and relative targets in this fixture. Per-pair medians stayed close, while the incremental p95 in pair 2 was 0.416–0.502 ms across phases and the other pairs ranged from 2.103–2.279 ms. All pairs are included. This run identifies where the measured tail falls within the GPU command list. Attribution of the tail requires further profiling.

The raw pair files retain each frame, matching route step, GPU interval, and CPU recording and retirement observations. Pooled and per-pair data are in `summary.json`, with SHA-256 `6f389e2f0ae2b40b4c886bf0345e4e319a4e9dc5855f82d9395ded459f034d82`. Both #88 and #113 remain open for the integrated reference comparison and production acceptance.

## Repeat · 29 December 2026

Two pairs with 2,000 frames per variant and phase ran on the same laptop and driver at commit `4105926b8a80ecbed5ed6482068f42327ece22ba` with SDK 10.0.405. This is a diagnostic run, not the five-pair acceptance.

| Pair | Phase | Terrain p95 off / on (µs) | Cascades p95 (µs) | Incremental GPU p95 / p99 (µs) |
| --- | --- | ---: | ---: | ---: |
| 1 | Midday | 17.3 / 35.3 | 11.1 | 33.5 / 40.5 |
| 1 | Low sun | 13.0 / 35.1 | 9.4 | 31.9 / 36.9 |
| 1 | Quick turns | 11.5 / 27.9 | 12.8 | 29.1 / 34.0 |
| 2 | Midday | 18.1 / 39.1 | 16.7 | 39.5 / 41.2 |
| 2 | Low sun | 18.0 / 39.3 | 14.5 | 37.5 / 39.5 |
| 2 | Quick turns | 15.7 / 31.4 | 16.2 | 33.2 / 34.6 |

The tail of the November run did not recur. The shadow lookup in the terrain shader is unchanged since then. The terrain pass without shadows is also about ten times faster than recorded in November, so the difference is not specific to shadows. Its cause is unknown. The median GPU clock was about 2,600 to 2,700 MHz; the November run recorded no clock.

### Shadow CPU time

Two further pairs ran on the same laptop at commit `932ac953bbb914a159ffdec270cf655c17df498e`, again with 2,000 frames per variant and phase. The values pool both pairs.

| Phase | Shadow CPU p50 / p95 / p99 (µs) | Largest sample (µs) | Largest allocation per frame | Incremental GPU p95 / p99 (µs) |
| --- | ---: | ---: | ---: | ---: |
| Midday | 9.6 / 23.1 / 42.1 | 182.3 | 0 bytes | 38.9 / 41.2 |
| Low sun | 8.7 / 20.2 / 24.1 | 156.3 | 0 bytes | 37.1 / 39.3 |
| Quick turns | 9.6 / 21.7 / 25.6 | 186.2 | 0 bytes | 32.3 / 34.2 |

Both contract limits, 300 µs at p99 and zero bytes after warm-up, hold in this four-mesh fixture. The laptop received user input during both pairs. This diagnostic run does not replace the five-pair acceptance or the pressure cases. `summary.json` has SHA-256 `7c344b49f65d49fc7faa23c983798fdff2c452e6cc8af6b1749ce408bbc55f90`.
