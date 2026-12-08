# WP18 closure checkpoint � 8 December 2026

Delivery remains **BLOCKED**. This is diagnostic/correctness evidence, not complete WP18 qualification or permission to merge/preview. All original limits and #226/#214 Runtime NO-GO remain unchanged.

## Later bounded candidates

The validated-root-domain candidate `d83b177` passed84 focused tests. Readonly hierarchy references (`5bc8d0d`) and the conservative single-axis predicate (`936fd95`) subsequently passed85 focused cases. Both independent code/math and security reviews passed their identified source hashes. The 64-range cache-capacity ablation passed86 correctness cases but established no performance benefit and was reverted; its raw attempt remains archived.

Last retained 1x1024 diagnostic: plane p95/p99=.9411/1.1613ms; slope1.6290/2.5422ms. Both terrains had0 held ticks, minimum128 actual successful active state changes per tick and0 original Prepare bytes. All five bounded optimization/ablation reports have identical per-terrain final snapshot hashes; this is final-state evidence, not a substitute for full intermediate-sequence qualification. Plane's short result does not yet qualify five repetitions; slope remains NO-GO.

A separate six-generation no-GC **construction control** is now valid: both64B positives, no collections during the post-entry construction interval, same thread, successful End, six real generations and complete release. Managed construction bounds4367640/5211384B are therefore supported for this declared control. `TryStartNoGCRegion` changed collection counters before entry; that setup lies outside every constructor counter. The first over-strict attempt is retained. The512MiB process-wide control reservation does not relax the8MiB feature-data gate.

The8MiB scope is additional bodies/index/queue/scratch data. General JIT codepages, GC-segment reservations and process-private deltas are not new acceptance gates. Concrete remaining memory work is additional native hashing scratch. An independently source-reviewed own-handle CNG diagnostic observed326 required SHA256 object-buffer bytes, reusable unchanged handles and a shared algorithm cache on the pinned runtime. This API size is not a bound on all opaque provider/allocator or call-stack memory; total feature peak is still unqualified. Runtime/CoreCLR/CNG hashes and sources are retained locally with the diagnostic.

## Actual first-pass and cold-boundary diagnostics

The rotating actual-query probe completed1024 ticks after256 warmup ticks per terrain, selecting one actual active body per tick and rotating through all128 stable active IDs eight times. Of2048 recorded queries per terrain, plane attempted the existing collector4 times and slope13 times; every attempt succeeded (1–2 and1–5 published leaves respectively). The other2044/2035 queries did not attempt it. Maximum observed iteration counts were4/64. This is sampled actual-query evidence, not an all-body universal count. It does not support a collector-fallback explanation: most sampled work completes before the query-local cache starts at iteration1. The compact archived summary binds the20MB raw local report by SHA256 and byte count.

The next bounded candidate is reuse of existing BVH leaf-reference metadata across ticks, bound to body identity and the exact collision generation. Source architecture review accepts this within the existing Fleet/Core authority, subject to unchanged fresh coverage validation, budgets, narrowphase order and adoption/cancellation rules. Implementation, equivalence, memory and performance verification remain unperformed at this checkpoint; no latency gain or qualification is claimed.

Two separate first-boundary controls exercised the first real failing query followed by its memoized repeat, and identical new-generation geometry followed by two Prepare+Cancel probes. Both report ControlValid=true and BoundaryExercised=true, retained64B positives, zero original Prepare/callback bytes in both observations, and unchanged original counters. Full-host bytes were3368/3368 for the failure control and0/0 for the region control; these are separate boundaries. No cold equality allocation was observed here, so no speculative equality change is justified. These observations do not attribute historical5800/7976B values or the separate native WP16 result.

**Scheduling violation retained:** the approved hard stop was21:35:00 UTC on8 December2026. PID46908 actually ran21:35:29.079–21:35:30.949 UTC; PID32596 ran21:35:34.463–21:35:36.707 UTC. Both started after the window. Their original reports and attempt metadata remain unchanged, with explicit slot-violation sidecars: no exclusive-window or timing-qualification credit is given. Owners were notified; later replies reported no overlapping measurement. The launcher now requires an explicit hard-stop deadline and full requested timeout reserve before starting a child.

## Identified execution state

Kernel changes are committed through `d319c4d`; initial combined diagnostic snapshot was `e1aa64c6c4ea59e863886f15c53c5389faba8f22`. The first profile used benchmark SHA256 `B1ACBD7485A00490A8B6177784E57CF1B688BFD6B108A1EB35CCC3956776449F`. Subsequent corrected memory/control/allocation runs used `BFE375E4697EA7CD82007FC7C94DC6063A9A0E7A3A9606182210BFB0D0E60114`, built from e1aa64c plus the single diagnostic barrier correction. It was built before b29cbf8's additional report-only loaded-Voxels hash. These historical executions are not relabelled as builds of b29cbf8 or a later candidate. Every execution used Voxels SHA256 `E24A49CE8CBF05CA8243B430E066F6FE98FB90EA49D4E498D3AE0EA590BFB6ED` recorded by the launcher; the normal allocation report also independently hashes the loaded Voxels assembly.

At the original execution checkpoint, target/default/master were Groundwork `c037e10cc7813e9d309573dee4fb0dea8788df93` and WYU `bc05cfd5615f2f367bd92e5a11e242bd6b41cdca`. Subsequent coordinated WYU #150/#151 integration is reported at master `b334cab07c52248a6a886209c62a541cb7bfec02`; that later branch state does not relabel these diagnostic executions and must be refreshed before consumer integration. Source reviews cover identifiable file hashes; the latest remote PR CI still covers older head2e4bc543 only until renewed.

## Functional hold correction

Recorded original failures were actual default-iteration BudgetExceeded outcomes, including the valid mixed-LOD symbolic-offset edge. The fixture, physical radius, skin, terrain authority, iteration and triangle ceilings are unchanged. Terminal point-translation certificates act only after prior iteration exhaustion and fail closed on uncertainty; they prove a safe physical prefix/clearance and retain the original contact/normal/transition predicates. A skin proximity is optional early stopping, not permission to penetrate the physical radius.

The 1x1024 focused profile has zero held body-ticks on both terrains, 131072 actual successful active state changes per terrain, minimum128 per tick, no unchanged successful states and no cached failures. The separate normal-GC allocation diagnostic completed10000 ticks per terrain with zero holds and zero cached failures; it does not collect the focused profile's per-tick state-change metric, so it is not substituted for sustained-active full qualification.

## Timing remains NO-GO

| 1024-tick diagnostic | Full step p95 | Full step p99 | Gate |
| --- | ---: | ---: | --- |
| Plane | 1.1504ms | 1.4338ms | NO-GO: p95 exceeds1ms |
| Mixed-LOD slope/wall | 2.2461ms | 3.4469ms | NO-GO: both limits exceeded |

No new five-by10000 timing campaign is credited. A separate bounded sample-only EventPipe flight is hotspot evidence, never qualifying time. After excluding observed constructor stacks, existing node-/triangle-bound predicates dominate physical Sweep leaf IL samples. The table preserves the initial e1aa64c diagnostic. The later retained axis candidate and its separate short execution evidence are recorded above; neither is full qualification.

## Allocation evidence

The normal-GC diagnostic, without EventPipe, native observer or NoGCRegion, completed10000 ticks per terrain. Original A5-A0 and each internal stage are0B throughout. This is one actual normal run per terrain, not all five required repetitions or an attribution of historical5800/7976B values.

Four additional 1024-sample controls (both terrains; warm steady and first Prepare after a completed full-GC pair) were valid NoGCRegion experiments with retained64B positive controls. Every original Prepare/callback sample was0B. They are explicitly diagnostic controls, not production settings or a replacement for normal-GC evidence.

An exact-runtime native-context control completed4096 rows, with all snapshots valid/stable, matching original A0/A5 formulas and thread identities. All1024 retained positive rows have raw64B deltas and exactly one interior raw count1/size64 event. The raw-QPC frequency matched10MHz; two unmatched suspension markers remain explicit warnings. No before-unused/after-zero context-loss row was observed. ReadProcessMemory uses ordinary GC transitions, so the observer can alter safepoint placement; it is not asserted observationally neutral. Context patterns/event absence do not establish universal zero objects. This control's report did not yet independently bind the loaded Voxels hash; the launcher hash remains separate. Later source adds that report field, without retroactive relabelling.

Raw traces and large joins remain local under `D:/ChatGPT/GroundworkEngine/artifacts/wp18-allocation-analysis`; archived control CSVs retain raw native words unchanged. Historical allocation attribution remains open.

## Real memory overlap

The corrected diagnostic uses the constructor's already-open BeginTick, the existing old/current frame registrations and four actual work handles under the original six generation credits. Both terrains had six distinct live generations, no errors and complete release to zero generations/readers/charged CPU bytes.

Original normal-GC construction/census candidates (not yet a validated upper bound in those historical reports), including fixed fleet storage, both caller snapshot buffers and declared stack allowance: plane4367640B, slope5211384B. Both are below8MiB. The later valid control above supplies the managed constructor-counter qualification. Full incremental feature-data peak remains **BLOCKED** for the concrete native hashing scratch; common runtime/JIT/GC pages are outside this data scope. The failed duplicate-BeginTick attempt is retained; its misleading Borrow-drain failure message was a diagnostic lifecycle error, not evidence that the authority gate should be bypassed.

## Verification and remaining gates

- Locked Release focused tests:81/81 PASSED, zero skips. Full Voxels suite:385/385 PASSED, zero skips. TRX files are archived.
- Separate independent code/architecture and security source reviews passed. Library/offline CLI UI/UX is NOT APPLICABLE; no playable product review is claimed.
- Later optimization/test/diagnostic revisions need their own final head/base reviews and required CI. Earlier passing remote CI is not evidence for them.
- Remaining: both timing gates, five >=10000-tick repetitions, full peak attribution, timed edit/coverage schedules, live/playback, pause/rebase, protected movement/FirstEdit and integrated CPU-frame limits, package provenance and actual playable WYU acceptance.
- Prepared WYU consumer source still creates a TaskCompletionSource and Request per PrepareAsync call. This is a confirmed consumer-side allocation, independent of historical engine counter anomalies. Reuse its one-worker/one-pending authority for correction and verify the complete request/prepare/adopt path before consumer qualification; engine Prepare0B does not cover that host.
- Existing WYU240-tick pause/coverage/recreation/rebase/repeated-publication proof is retained. The Engine's baseline1024 sleepers share one support point and128 active slots are full; a separate scheduled-wake fixture needs128 affected/896 distant validated sleepers with active capacity available. Do not simplify the baseline or treat capacity-blocked wakes as eligible.
- PR302 remains Draft/unmerged. WYU's prepared isolated consumer remains unpinned; no source overlay is delivered. No GPU runtime/default/qualification gate is changed.

[Manifest](checkpoint-manifest.json) binds the archived reports/raw CSVs/TRX files. Attempt metadata retains actual PID, UTC, timeout and binary hashes. Failed or instrumented attempts are not silently credited as qualification.
