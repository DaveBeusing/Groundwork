# WP18 closure checkpoint � 8 December 2026

Delivery remains **BLOCKED**. This is diagnostic/correctness evidence, not complete WP18 qualification or permission to merge/preview. All original limits and #226/#214 Runtime NO-GO remain unchanged.

## Mask and harness checkpoint

Product mask `6409c7d`, test-only follow-up `2d3f281` and harness source `e2d87a6` have separate bounded evidence archived here. Actual completed TRX counters are focused93/93 and full397/397 PASSED, zero failures or skips. The earlier CA2014 source-check attempt exited1 before tests; its original attempt/stdout is retained as failed compile evidence and receives no test credit.

| Single bounded profile | Plane p95/p99 | Slope p95/p99 | Original Prepare bytes, plane/slope |
| --- | ---: | ---: | ---: |
| First mask | .4978/.7514ms | 1.4066/2.1603ms | 0/0B |
| Binary verification observer v2 | .7266/.8608ms | 1.2484/1.8184ms | **7480**/0B |

Both flights retain0 holds, minimum128 actual active state changes per tick and the same final measured JSON snapshot hashes. Slope timing remains outside the p95 limit. The7480B original Plane Prepare value remains positive and unfiltered; no cause or counter correction is asserted. The v2 harness changes only the verification-tick digest to explicit little-endian IEEE full-state encoding, avoiding a JSON buffer each verification tick; the final measured JSON hash remains unchanged. Single flights do not establish stable causal improvement or full qualification.

Four additional no-GC controls each completed1024 observations with valid control status,64B positives before/after and0 original Prepare bytes. These diagnostic controls are not normal-runtime qualification or an explanation of the positive Plane result. The current six-generation construction controls are valid with complete release and0 errors: managed bounds5345688/6189432B, fixed Fleet storage2100360B, both ManagedConstructionBoundStatus PASSED. Overall feature peak remains BLOCKED for unattributed native hashing scratch; earlier pre-mask/pre-cache memory results retain their original scope.

The local CPU trace has3240 sample events among37771 scanned/target events. The compact archived summary binds input/decoder/TraceEvent hashes and preserves loss fields explicitly: logLost0, conversionLost unavailable(null), no reported truncation; null is not zero. Observed serializer inclusive count is1130; observed Advance+Sweep stacks without a resolved constructor total723, with631 ZeroMemory leaf samples. Groups overlap and sample counts are not exact CPU time. No GC cause is proven. The full trace and method groups remain local.

PR302 head `d3238ba` had required CI48175526677 PASSED on actual merge checkout `b232` with identical head/tested-merge tree. This precedes the mask/harness candidate and does not approve it; affected final reviews and required CI must be renewed. Confirmed root/permit allocations outside Prepare still block the full heap criterion. A separately authorized Core/Voxels extension is pending; this checkpoint includes no Core implementation, approval or gate change. Full WP18, package/playable consumer and #226/#214 Runtime gates remain unchanged.

## Coherent-cache and touched-slot checkpoint

Committed coherent candidate `32993e8` retains the existing Fleet/Core authority and reuses bounded, body-/collision-generation-bound BVH leaf-reference metadata. The touched-slot follow-up is `28b4405`. Separate source code, security and architecture reviews passed the coherent candidate; separate code and security reviews passed the touched-slot change. Those source reviews do not substitute for final head/base CI or full qualification.

| Single bounded diagnostic (256 warmup +1024 measured ticks) | Plane p95/p99 | Slope p95/p99 |
| --- | ---: | ---: |
| Coherent cache on (`32993e8`) | .7124/1.1527ms | 1.0129/1.8202ms |
| Same candidate cache off | 1.1945/1.9870ms | 2.5645/4.3005ms |
| Touched-slot follow-up (`28b4405`) | .6615/.8338ms | 1.2418/1.9328ms |

Each archived report records0 held ticks, minimum128 actual active state changes per tick,0 original Prepare bytes and the same per-terrain final snapshot hashes as earlier retained diagnostics. These are single bounded observations: neither a stable causal speedup nor five-by10000 timing qualification is established. Slope p95 still exceeds1ms in both cache-on and touched-slot flights. The touched-slot result does not establish a slope improvement over the coherent flight.

Actual archived TRX counters: coherent focused91/91 and full395/395 PASSED, zero failures or skips; touched-slot focused91/91 and full395/395 PASSED, zero failures or skips. The completed touched full-suite TRX and actual attempt are archived; no396-test result is asserted. Raw attempts, reports, compressed chronological CSVs and completed TRX files are copied byte-for-byte; the validation-directory `-text` attribute preserves their line endings. The manifest hashes actual archived bytes.

Older six-generation memory controls precede the added approximately0.8MiB cache buffers and1152B touched-slot flags. Their measured totals must not be presented as coverage of these candidates. A later completed six-generation no-GC control for the touched candidate is archived separately: both terrain controls are valid, retain64B positives before/after, exercise six distinct real generations with0 errors and complete release, and report managed construction bounds5198232/6041976B with fixed Fleet storage1952904B. Both ManagedConstructionBoundStatus values are PASSED. Overall status remains BLOCKED with intentional exit2 because native hashing scratch remains unattributed; this overall gap does not invalidate either control. These are control-specific managed bounds, not complete8MiB qualification. Full incremental peak, historical allocation attribution, timed edit/wake schedules, complete deterministic sequences, integrated frame limits and playable WYU/package delivery remain open.

The current normal-GC allocation diagnostic completed10000 measured ticks per terrain: every original A5-A0 and internal-stage allocation delta was0B, with0 holds and0 memoized holds. Each terrain retains33680000B full-host allocation separately; engine Prepare0B does not imply host0B. This additional single diagnostic still does not replace five complete repetitions or explain historical residuals.

A separate verification-only postflight metadata report records128 current body/identity matches and contained queries per terrain, with no empty, stale or invalid entry. Plane leaf counts span2–7; slope has88 entries of2 leaves and30 of8. These are postflight metadata observations, not hit/attempt counts or proof that every runtime query used the cache. Benchmark source was28b4405 plus the helper now committed as `b33819b`; actual benchmark SHA256 is `EBFDA4FBABC4457EB207963A60464F2082202176F16E7E56AB26E6290CBB4CBC`, with unchanged Voxels `AF7242474643AA1D6F7E0A3F317CD005B5533AECB98904BF9CD8B796A69E2142`. Separate code/security reviews passed the helper. Reports and original attempts are archived without relabelling earlier executions.

Current coordinated integration state is Groundwork master `4580b3d` and WYU master `b334cab07c52248a6a886209c62a541cb7bfec02`; refresh exact heads and CI before delivery. This is branch context only, not a relabelling of the recorded binaries or prior CI. PR302 remains Draft/unmerged and #226/#214 Runtime NO-GO is unchanged.

## Later bounded candidates

The validated-root-domain candidate `d83b177` passed84 focused tests. Readonly hierarchy references (`5bc8d0d`) and the conservative single-axis predicate (`936fd95`) subsequently passed85 focused cases. Both independent code/math and security reviews passed their identified source hashes. The 64-range cache-capacity ablation passed86 correctness cases but established no performance benefit and was reverted; its raw attempt remains archived.

Earlier retained axis-predicate 1x1024 diagnostic: plane p95/p99=.9411/1.1613ms; slope1.6290/2.5422ms. Both terrains had0 held ticks, minimum128 actual successful active state changes per tick and0 original Prepare bytes. All five bounded optimization/ablation reports have identical per-terrain final snapshot hashes; this is final-state evidence, not a substitute for full intermediate-sequence qualification. Plane's short result does not yet qualify five repetitions; slope remains NO-GO.

A separate six-generation no-GC **construction control** is now valid: both64B positives, no collections during the post-entry construction interval, same thread, successful End, six real generations and complete release. Managed construction bounds4367640/5211384B are therefore supported for this declared control. `TryStartNoGCRegion` changed collection counters before entry; that setup lies outside every constructor counter. The first over-strict attempt is retained. The512MiB process-wide control reservation does not relax the8MiB feature-data gate.

The8MiB scope is additional bodies/index/queue/scratch data. General JIT codepages, GC-segment reservations and process-private deltas are not new acceptance gates. Concrete remaining memory work is additional native hashing scratch. An independently source-reviewed own-handle CNG diagnostic observed326 required SHA256 object-buffer bytes, reusable unchanged handles and a shared algorithm cache on the pinned runtime. This API size is not a bound on all opaque provider/allocator or call-stack memory; total feature peak is still unqualified. Runtime/CoreCLR/CNG hashes and sources are retained locally with the diagnostic.

## Actual first-pass and cold-boundary diagnostics

The rotating actual-query probe completed1024 ticks after256 warmup ticks per terrain, selecting one actual active body per tick and rotating through all128 stable active IDs eight times. Of2048 recorded queries per terrain, plane attempted the existing collector4 times and slope13 times; every attempt succeeded (1–2 and1–5 published leaves respectively). The other2044/2035 queries did not attempt it. Maximum observed iteration counts were4/64. This is sampled actual-query evidence, not an all-body universal count. It does not support a collector-fallback explanation: most sampled work completes before the query-local cache starts at iteration1. The compact archived summary binds the20MB raw local report by SHA256 and byte count.

This first-pass diagnosis motivated the bounded coherent-cache candidate recorded above. Fresh coverage validation, logical budgets, narrowphase order and adoption/cancellation rules remain authoritative. Its bounded execution observations do not constitute full qualification.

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





