# Bounded solver prototype validation

**Scope:** owner-approved ADR-0013 prototype; no production/default or installed WYU qualification. Implementation source `d8b76ff3af50355ac26637bc31950ff07ec66b18`, based on master `87ea7b9e3a1b54dce1c1254b88c3dccdb9a7823e`. Evidence recorded on 4 December 2026.

## Prerequisite and repository checks

**PASSED — #187 prototype acceptance and integration.** PR #282 head `b819d3c` passed separate code/physics/API and security reviews, 320 Voxels / 40 Core / 21 Simulation tests and [required CI](https://github.com/DaveBeusing/Groundwork/actions/runs/47305143608) at tested merge `1d208c0`. It was merged with explicit owner authorization as `87ea7b9`; the [master producer run](https://github.com/DaveBeusing/Groundwork/actions/runs/47307424084) also passed. Its temporary branch was removed. #187 remains administratively open; no missing collision-free prototype criterion was found. Sphere/runtime/production qualification is a separate scope.

Remote `origin` is `https://github.com/DaveBeusing/Groundwork.git`; remote master exists and is actual default and target. Groundwork #210/#187/#216/#116/#88 and WYU #76/#112 were inspected. #88 is closed with an accepted reference record, not an open proposal. At initial inspection, open PR #201 was unrelated native measurement work; #283 modified GPU props/Rendering and had no solver/package-file overlap. PR #282 is merged. Historical issue comments and unrelated PR details were relevance-filtered; actual required PR/branch state is refreshed at handoff.

The owner explicitly approved ADR-0013 before dependent adapter implementation: optional eleventh package, serialized 60 Hz host, 16 bodies/64 elements/4096 copied triangles/16 ball sockets, bounded queries and no R09 lifecycle change. No new binding timing budget or production activation was approved.

## Delivered domain and verification

The [contract](../architecture/bounded-solver-adapter-contract.md) specifies supported collision proxies, mass/inertia, constraints, canonical projection, complete borrowed terrain coverage, terrain revisions, safe holds and publication ownership. Sphere collision proxies retain their declared aggregate inertia. A synchronous owner publishes immutable canonical states through Core; the executable uses actual `VolumeWorldRoot.WithState` and Core permits/CommitResults. Initialization and construction edits are committed before physics reads.

**PASSED — 18 solver tests**, zero failed/skipped: analytic equal-mass normal momentum/contact response, box/compound terrain resting contact, ball socket, rotated full off-diagonal inertia with world force/torque, pause/resume, rejected-contact retry against a clean reference, committed-root holds, foreign/single-use tickets, late revision/stop checks, invalid/over-capacity inputs, shared scan-budget exhaustion/retry, pool retention fault/disposal, and four projected-geometry validity/retry cases. Includes six paired 10000-call replays.

**PASSED — full Voxels suite 324/324**, zero failed/skipped, including the four new terrain-copy cases and existing sphere/borrowed-read regressions. Complete solution structure/locked restore/Release build passed without warnings/errors on `c876030`; the later projection guard modifies only the optional solver and its tests and also builds without warnings/errors. Existing Core/Simulation tests from #187 remain applicable: their sources are unchanged. No unrelated GPU/rendering test suite was invoked locally.

**PASSED — independent reviews:** separate code/architecture/physics/API and security/dependency/packaging reviewers approved `c876030` and independently approved the bounded correction to `d8b76ff`. No unresolved P0/P1 or required P2 findings. API/CLI review used source and execution evidence; rendered UI interaction is **NOT APPLICABLE** to this headless package. Final documentation-only applicability and actual required CI are retained on the PR, not inferred from local results.

## Replays

Two identical-build/runtime/architecture 10000-attempt sequences per scenario reverse paired input order and use independent presentation-rebase controls. Hashes include status, actual Core tick, terrain revision, ordered contact records and every committed canonical body state. Engineering quantization: ties-to-even signed little-endian int64, 1e-4 m, 1e-6 orientation/normal, 1e-4 in momentum/depth units. This is a declared replay representation, not permission to omit geometry or a product accuracy approval.

| Scenario | Bodies/elements | Accepted / paused / held | Physics-origin changes | SHA-256 |
| --- | --- | --- | ---: | --- |
| contacts | 2 / 2 | 10000 / 0 / 0 | 0 | `ABB75031ADCE3574EAC534C3B70C737A339097519541AA07513EADD109628B31` |
| gravity | 1 / 1 | 10000 / 0 / 0 | 0 | `892F15D7BF07A6793069A00B4C488E16EE9EBECB0885B1B781F18625879118AD` |
| constraint | 2 / 2 | 10000 / 0 / 0 | 0 | `B7FB7BDEFAA927A67A9B9349D595478A2FC136A5259CC6093E2E9F2B4A18322C` |
| rebase-pause | 1 / 1 | 9900 / 100 / 0 | 1 | `C1A2E5B45405277DCBDC3F30AD1C1F3D2FCA74D33F5BCF5BA575FAC4F89A7AED` |
| edit-coverage | 1 / 1 | 9980 / 0 / 20 | 0 | `513B446D9E56594AA2BBA3FB6011DCB4774619F9C978A8AC53F94B13B4CE1C92` |
| fleet-max | 16 / 64 | 10000 / 0 / 0 | 0 | `D10D1F32F24BBD7A200A3D081A1CCC2668B3D829D0C3496E0617E24AE4602122` |

Every replay pair matches. The presentation-controlled traces observe 100 actual camera-origin rebases; the travel fixture also observes a deterministic physics-origin shift. The edit fixture includes a committed closed mass edit, terrain burial/restoration and revoked/restored coverage, producing 20 holds. All six valid-fixture hashes also equal the earlier pre-projection-guard candidate; this is a regression observation, not a cross-build determinism guarantee.

## Measurements and raw evidence

Machine: Intel Core Ultra 9 285HX, 24 logical processors; Windows 10.0.26300, x64, SDK 10.0.403 / .NET 10.0.14, Release. Normal workstation scheduling/GC/background effects apply. The controlled host clock makes authority inputs reproducible; Stopwatch measures actual CPU elapsed time. There is no dedicated-reference-hardware or installed-game claim.

[Final machine-readable report](bounded-solver/measurement.json), canonical UTF-8/LF SHA-256 `411f22430227b465ceff504924fde3548b090efbdaaa6859727ada9b06c26e55`. Original output SHA-256 `85f3a51f476bc724d842c8d19de94983cee7d640c8347c7b87a7e7acc9d2cc22`. The report identifies the exact d8b76ff build. Six gzip CSVs retain all 300000 chronological samples with per-file hashes; p50/p95/p99/max were independently recomputed exactly.

Each scenario has five repetitions of 10000 measured complete host steps after 256 warm-ups. Scope includes borrowed terrain copy/density queries, cold solver reset/rebuild/solve, late check, Core commit/observer and next BeginTick, plus applicable pause/edit/hold events. Initial terrain construction and trace hashing are outside timing. Last-1024-call pool samples are taken after the stopwatch endpoint and are explicit diagnostic overhead.

| Scenario | p50 µs | p95 µs | p99 µs | Max µs | Per-10000 calling-thread allocation range |
| --- | ---: | ---: | ---: | ---: | --- |
| contacts | 68 | 117 | 228.5 | 1694.5 | 34,960,256..34,960,640 B |
| gravity | 79.2 | 158.4 | 195.2 | 1757.6 | 34,320,512..34,328,072 B |
| constraint | 83.4 | 191.6 | 271.4 | 6840.4 | 35,600,256..35,602,664 B |
| rebase-pause | 46.3 | 76 | 106.8 | 1259.8 | 33,640,512..33,645,448 B |
| edit-coverage | 70.3 | 113 | 189.1 | 31523 | 102,480,392..102,485,288 B |
| fleet-max | 423.9 | 877.1 | 1277.7 | 3583.7 | 52,880,768..52,886,336 B |

Keep the 3.5837 ms maximum-fleet tail, 6.8404 ms ordinary constraint tail and 31.523 ms terrain-restoration event (repetition 1, input tick 2010). These observations are not approved acceptance thresholds; no value is discarded to improve a percentile. The restoration includes an explicit finite fixture terrain rebuild/publication and is not only BEPU solve time.

All 30 final-1024-call pool windows have equal minimum/maximum. Retained capacity is 1835008..2097152 B (1.75..2 MiB). Initial warm-up can precede first contact, so warm-to-end growth is retained and attributed only to observed phase changes, not called a leak or ignored. Full host allocations include immutable Core root/observer and transaction objects; zero heap allocation for the complete host is not claimed.

Final OS-observed whole-process peak working set is **315969536 B** and paged-memory high-water is **288645120 B**. These include all fixtures, terrain, runtime, JIT, measurement arrays and raw-output processing, not incremental physics peak. Sampled managed-process memory is not relabeled as a peak. Upstream pool capacity is not total process memory or a hard transient quota.

The [earlier c876030 series](bounded-solver/pre-projection-guard/measurement.json) and all of its raw CSVs are retained separately. It measured fleet p95/p99 653.1/903.3 µs and a 47.9118 ms terrain-restoration tail. The final series is higher in fleet percentiles; the runs are not an order-balanced causal performance comparison, so no change is attributed solely to the guard. Use the final guarded source for delivery.

## Failures and corrections retained

- [Initial development test log](solver-initial-contact-failure.log.gz): 3/8 passed, 5 failed on the moving development tree based on master87ea7b9. Four repeated-contact cases exposed pinned BEPU 2.4.0 stale pair mappings; one fixture used an invalid terrain-publication sequence. The host sequence was corrected; the [focused recovery log](solver-contact-reset-fix.log.gz) records 4/4 contact/constraint references passing after the public mapping reset.
- Other pre-acceptance fixture corrections: valid selection width, removal of an unused test-framework fixture link, actual camera rebases, and committed initialization/edit roots. Review findings corrected shared query budget and adapter-bound/single-use tickets. The final small-cell float projection counterexample led to explicit whole-proposal geometry rejection and four new regressions. No assertion, gate or approved budget was weakened.
- The pinned reset workaround is source-backed and independently reviewed; no dependency replacement, reflection or swallowed NullReferenceException was used. The projection guard uses BEPU's actual degeneracy mask and preserves winding rather than dropping unsupported triangles.

## Package/provenance checks

**PASSED — local eleven-package producer/integrity/isolated consumer** on implementation `c876030`, version `0.1.0-dev.solver-c876030.1`, build `local-solver-c876030-1`. Manifest SHA-256 `E7F6B31B79D684C31A45666CCB87F2561B9EFE4A8763E445988172EAB5B27E03`; local solver nupkg SHA-256 `FADD8C6B41CA7CB499CA120C5D92C0E65324D3583937156BFF5005222E2073ED`. This local package precedes the projection guard and is validation evidence for the unchanged packaging mechanics, not the final pilot artifact.

Eleven actual nuspecs, exact dependency pins, license/provenance and immutable coordinates passed. Eight tamper/missing/version/source/manifest negative cases passed; a fresh isolated NuGet cache restored/compiled the solver and rejected stale locks or an empty verified feed. BEPU signed archive hashes, repository signatures and expanded runtime DLL hashes were verified. SDK-generated normalized content hashes differ from raw signed archive hashes by design. Historical authenticated six-through-ten package sets retain their staging policy; unmanifested/unknown/duplicate packages are rejected.

Final required PR CI and an immutable **guarded** preview artifact are separate checks against the delivered head, with run/source/version/manifest/solver-package hashes retained in the PR. A feature-branch CI preview is not a master release or production activation. WYU #112 must consume an exact verified package and retain its separate game/resource/install acceptance.

## Protected scope and limitations

The #116 sphere runtime, stress fixtures, sweep limits, allocation and 8 MiB feature gates are unchanged; its qualification is not inferred from a smaller aggregate fixture. Existing sphere/terrain regressions passed in the full Voxels suite. No existing sphere algorithm or budget changed. #88 keeps 302593600 terrain CPU bytes, 48 MiB native/upload/retirement each, 4/4/4 work reservations, 400 lease / 6 retirement slots, 3/2/3 attempt caps and both 50 ms handoffs. The adapter requests no terrain generation or extra leases; borrowed reads use the existing charged reader. The executable's explicit terrain edits are fixture work, not adapter-issued loading.

The full installed/reference #88/#116 campaigns were **NOT RUN** for this opt-in preview. No production/default gate is claimed passed under ADR-0011. No Rendering, Direct retention, GPU prop, Asset Cooker or R09 lifecycle implementation changed. The only existing physics-read edit is its partial declaration; geometry access is additive. New APIs do not provide an unrestricted concurrent commit permit, full vehicle control or flight computer.

## Final target refresh

During PR creation, #283 merged and advanced master to `de3bbf147c941171a0359a0744d65f506b9dc472`. Integration commit `2614fccadcae8eb52d7f91cab2cd11fc6d6b57e2` incorporates its eleven Rendering/documentation/test files without conflicts. It changes no Core, Voxels, solver, benchmark or package-contract dependency. The solver workload never loads Rendering, so the d8b76ff measurement remains applicable to the unchanged physics implementation. This PR's diff against the updated target contains no Rendering implementation changes. Required PR CI and the guarded preview producer are rerun for the integrated delivered head; earlier runs are retained only with their original head, not counted as final checks.
