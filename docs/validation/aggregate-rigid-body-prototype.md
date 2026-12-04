# Aggregate rigid-body prototype evidence

Local prototype verification recorded on 4 December 2026. Source commit `549463e67c7c720f3ad5114708a0412eadc8727b` on `master` base `67ffad914df7b203bf3c5d5e9f98d81d96a9a949`. The earlier measurement executable was built from the same implementation before commit/rebase: its informational version names the old base `b6f8f9e`, not the implementation. The rebase only incorporates unrelated PR #279 Rendering changes; EOF whitespace cleanup has no executable effect. Source/test/fixture code was not changed after measurement.

Canonical source snapshot SHA-256: `62e31b95a182808303b9cf233f42b367063f6940e5d434021ece9eadf558d56e`. Reproduce by sorting repository paths for the four `src/Groundwork.Voxels/Aggregate*.cs` files, two `tests/Groundwork.Voxels.Tests/Aggregate*.cs` files and benchmark `Program.cs`; append UTF-8 path, NUL, UTF-8 source with trailing whitespace stripped, and LF for each file.

[Machine-readable measurement](aggregate-rigid-body-measurement.json), canonical UTF-8/LF SHA-256 `6a16ddceacaaf08d321734d26855860ed123f72b1ccf5d3f519c4b4a4b83c539`. This preserves the measured values; the original local output SHA-256 was `548ad00a698fc207d64169bf17d821e7e2c2c34a6042ab193eda3dcb52522581`.

## Scope and environment

Intel Core Ultra 9 285HX, 24 logical processors; Windows 10.0.26300, x64, SDK 10.0.403, .NET 10.0.14, Release. Measurements are local diagnostic observations, with normal scheduler/JIT/GC effects and no isolated reference-machine or installed-game qualification claim. No new performance or gameplay budget is approved by these results. The [contract](../architecture/aggregate-rigid-body-prototype.md) declares the collision-free domain, finite safety limits and proposed numerical regression targets.

## Analytic and replay verification

**PASSED:** 14 targeted tests: analytic 1/2/64-element references, full rotated tensor/parallel axes/inversion, symmetric and off-centre forces, world angular-velocity recovery, total P/H conservation, closed edits, input ownership, invalid/singular/over-capacity rejection, stale revisions, pause/resume and fixed-step replays. Test tolerances are declared prototype engineering targets, including the issue's proposed relative 1e-6 and unit-specific floors; they are not owner-approved production limits.

**PASSED:** seven scenarios × two 10,000-tick replays with equivalent reversed construction input and presentation-rebase controls. All paired hashes match. The edit/pause fixture has 100 paused calls, 9,900 accepted steps and presentation rebases. Hashes cover every authoritative state, not just endpoints.

| Scenario | Bodies × elements | SHA-256 |
| --- | --- | --- |
| isotropic | 1 × 1 | `F3A858424E1F1B4D690212577DBC655E97B4744A06AD90F34945D9C86E81A892` |
| anisotropic | 1 × 1 | `E6D51266AA2F4E51D25CF5D307A5026CDE392D3707C5C41AB30E3C2D4B992FF6` |
| gravity | 1 × 2 | `0DFA0706E073AA391292B0FB2D9F4DED15F7A54BD10451CFAC69559ABB4B502E` |
| wrench | 1 × 64 | `1DF83AB4B55DC73E1D76D6A343A74C17B374B44E0C7B50BC8C24329231685E73` |
| edit-pause-rebase | 1 × 2 | `6F3FF975AF1AD8C361F9C2C03B86E5D21839EF6A7918E5A9982F611655BD887C` |
| fleet | 64 × 1 | `2952E29D817E757ECD9BC7A601036656ECA8D44EFAA8543A7DD105B471305FC4` |
| fleet-max | 64 × 64 | `ECF4A2CCB35E36217D62A293C62C1A0211C1B30E6AD51C0DC83170F2CA3A1DB9` |

Maximum quaternion norm error: 6.66e-16. Relative rotational-energy change in force/torque-free fixtures: anisotropic 3.52e-9; maximum fleet 9.30e-8. These are drift observations, not exact energy conservation. Constant-wrench, gravity and edit energy changes are intentional and are not compared to a torque-free energy gate. No resource accounting is implemented; coasting has zero supplied propulsion wrench, and gravity is tested separately.

## Step cost and allocations

Five repetitions × 10,000 measured fleet steps per scenario after 256 warm-up steps each; nearest-rank percentiles. Times include fixture status/normalization checks and the applicable edit/rebase, excluding replay hashing.

| Scenario | p50 µs | p95 µs | p99 µs | Max µs | Thread allocations per 10,000 steps |
| --- | ---: | ---: | ---: | ---: | --- |
| isotropic | 1.4 | 2.6 | 2.7 | 151.1 | 128, 0, 0, 0, 0 B |
| anisotropic | 2 | 4 | 4.2 | 259.8 | 0, 0, 0, 0, 0 B |
| gravity | 2.3 | 3.3 | 4.3 | 257.3 | 0, 0, 0, 0, 0 B |
| wrench | 2.3 | 2.8 | 3.8 | 251 | 0, 0, 0, 0, 0 B |
| edit-pause-rebase | 2.3 | 3.5 | 4.2 | 390.2 | 2128, 2128, 2128, 2128, 2128 B |
| fleet | 75.2 | 135.4 | 163.2 | 1275.1 | 0, 0, 0, 0, 0 B |
| fleet-max | 136.5 | 240.8 | 312.5 | 1211.5 | 0, 0, 0, 0, 0 B |

The first isotropic repetition observed 128 B despite warm-up; its cause was not attributed, and zero allocations for every measured run are not claimed. Subsequent isotropic repetitions and all ordinary coast/gravity/wrench fleet measurements recorded zero. The edit scenario allocates 2,128 B per repetition for its one immutable rebuild. No production timing threshold is inferred.

## Rebuild and memory

Rebuild includes input validation, topology discovery, full mass properties and owned snapshot publication; 256 warm-ups, 5,000 measured builds per size.

| Elements | p95 µs | p99 µs | Allocated bytes/build |
| --- | ---: | ---: | ---: |
| 1 | 3.6 | 5 | 1448 |
| 2 | 1.8 | 3.6 | 1784 |
| 64 | 38.5 | 101.8 | 31456 |

The maximum 64 × 64 fixture owns an estimated 472,064 B of scalar element/link/mass/state payload. Object and array headers, references and shared infrastructure are excluded. Its construction plus 256-step prefix allocated 3,376,936 B cumulatively on the calling thread, a conservative upper bound for incremental managed allocation during that prefix including temporary topology scratch. It is not a measured live-memory peak of a full replay.

The OS-observed **whole-process peak working set was 65,609,728 B** and peak paged memory was 42,242,048 B up to report construction. This includes runtime, JIT, measurement arrays and all fixtures. It does not isolate incremental physics memory. Sampled `GC.GetTotalMemory` values are retained in the JSON and are not mislabeled as peaks. No sphere-specific 8 MiB gate or unapproved aggregate memory threshold is applied.

## Integration and review

Current default and PR target are both `master`. PR #279 advanced it from `b6f8f9e` to `67ffad9` during implementation and was integrated without conflicts; its Rendering retention changes do not touch aggregate code. Open PR #201 is unrelated native measurement work. Newly opened PR #281 changes density comparison/streaming in Voxels; its description, source diff, branches, clean merge state, empty review threads and passing required CI were checked. It shares the module but no changed files or aggregate dependencies; there is no duplicate implementation or file conflict. Requested issues Groundwork #116/#187/#216 and WYU #71/#76/#112 were inspected; #116 sphere qualification and downstream solver/flight-assistance work retain independent acceptance.

Independent code and security source reviews found no blocking defects. The suggested full-tensor round-trip coverage and definition payload accounting corrections were incorporated; final-head confirmation is retained with the PR. UI/UX rendering and interaction checks are **NOT APPLICABLE** to this headless physics kernel; API errors and CLI usage are source-reviewed. No Rendering, Asset Cooker or R09 lifecycle implementation is modified. Required CI is `Build, package and integrity checks`; actual final-head CI is retained on the PR and is not inferred from local results.

## Relevant regression results

**PASSED** on source commit `549463e67c7c720f3ad5114708a0412eadc8727b`, integrated with `master` at `67ffad914df7b203bf3c5d5e9f98d81d96a9a949`:

- Complete `Groundwork.Voxels.Tests`: 312 passed, zero failed/skipped (includes the 14 new aggregate tests).
- Complete `Groundwork.Core.Tests`: 40 passed, zero failed/skipped.
- Complete `Groundwork.Simulation.Tests`: 21 passed, zero failed/skipped.
- Locked Release restore/build for affected projects and the standalone benchmark: zero warnings/errors.
- Self-review and whitespace check: no unintended implementation changes outside the declared physics domain. Rendering/GPU, Cooker and R09 suites were not rerun locally because their implementations are unaffected; configured PR CI retains its own existing cooker checks.

Local TRX reports are retained under `artifacts/aggregate-prototype/tests/`; these local results do not replace the required GitHub check. The committed measurement JSON and replay hashes are the portable evidence for this prototype. Collision coverage, gameplay interaction and installed WYU qualification are outside the chosen domain, not claimed as passed.

### Final current-master integration

PR #281 merged while this PR was being opened, advancing `master` to `0f08229fdf706b3b18efb411d7b873b68b2e11a1`. It was merged without conflicts into integration commit `9f6f92599bdcb3bf562dab216747425452bf107b`. **PASSED:** the complete combined Voxels suite now has 320/320 passing tests, zero failed/skipped. Core/Simulation code and their applicable earlier results are unchanged. Independent code/security reviewers inspected the seven upstream density/streaming files and found no aggregate interaction; the aggregate code/test/fixture/CI snapshot and source digest are unchanged. Rendering, Cooker and R09 implementation changes do not appear in this PR's diff against the updated target. Final PR CI covers the delivered head separately.
