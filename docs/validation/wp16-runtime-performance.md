# WP16 runtime performance engineering · 4 December 2026

**Acceptance: CHANGES REQUIRED. #214 recommendation: NO-GO.** This work reduces bounded CPU work and adds opt-in diagnostic attribution. It does not qualify WP16, change defaults, or implement GPU Scene, compute culling, GPU-driven instancing or ExecuteIndirect. The original [prop report](wp16-prop-performance.md) and WYU's `static-glb-wp16-results.md` / `static-glb-prop-performance` remain authoritative for their original sources and failed gates.

## Targeted native follow-up after slot release

The P2 decoder cleanup was corrected in `716e205`, integrated with master `dabddbbe35cb520e17c6e99902ad2dabd5c99331` at **`5857edfb3d7ff24cb75ee010715d2826ffffbb72`**. Both tuple tables now drain on parse/cap/finalization failure, including when trace disposal throws. Independent code/security follow-up passed. [CI 47331206482](https://github.com/DaveBeusing/Groundwork/actions/runs/47331206482) passed the actual-helper cleanup regression, 163 portable Rendering tests and 15 targeted prop/diagnostic cases, zero skipped.

After explicit host release, **21 native correctness/resource cases passed, zero skipped**: WARP and hardware pixels/rotations/rebase, timestamp retirement, saturation/upload admission, cancellation, abort/retry, replacement failure and atomic switching. The native source remained `5857edf` throughout. The [compact native receipt](wp16-runtime-performance/native-5857.json) binds all TRXs, module hashes, logs, captures, settings and counters. Before uses Rendering/Rendering.D3D12 source `094c7c9` (tree-equivalent to integrated `de3bbf1`); both variants use identical Core/Platform.Windows/Voxels binaries from `5857edf` and the same frozen client/assets. These are explicitly unqualified component-source overlays, not a current verified package.

The bounded collection comprises one instrumented dense pipeline run, one equivalent LOD props-on before/candidate pair and one candidate props-off control: **4 × 2,000 measured frames**. The first runner stopped after the pipeline run because a run-output name collided with a prepared payload directory; only the unstarted runs continued under fresh `run-*` paths. The completed pipeline run was not repeated. A separate direct allocation profile supplied 2,000 additional profiled frames; no complete campaign was repeated.

| Targeted LOD observation | Before | Candidate |
| --- | ---: | ---: |
| Combined render CPU p50 | 5,101.0 µs | 1,260.1 µs |
| Combined render CPU p99 | 12,630.6 µs | **2,879.5 µs** |
| Prop GPU p95 / p99 | 408.192 / 657.632 µs | 408.960 / 681.888 µs |
| Accounted CPU maximum | 14,666,488 B | 8,842,376 B |
| Native prop backing | 4,259,840 B | 4,259,840 B |
| Metadata / payload uploads | 1,721,920 / 640,000 B | 1,721,920 / 640,000 B |
| Maximum upload/frame | 32,000 B | 32,000 B |

The single equivalent pair observes **77.2% lower CPU p99**, still 5.76× above 0.50 ms. This is a targeted observation, not the five-run installed qualification. Camera hashes, instance/LOD/draw workload and upload totals match; first 1920×1080 LOD BMPs are byte-identical (SHA256 `a75d036347c047b17966fbec0d594c766aff468e2b0bd69e7f3fcafa20fcd6db`). All four process-final native reports have **zero warnings/errors/corruption/discarded details/live children**. This does not replace full route/close-view or protected-movement acceptance.

Relative recorded GPU p95/p99 remains **+101.62% /+155.31%** versus the matching candidate off arm; limits stay +15/+20%. A 7,856-byte warm allocation recurred in candidate LOD frame 1536 / sequence 1601 and in instrumented dense frame 462 / sequence 527. Their provenance remains unresolved; no threshold or counter was weakened.

The pipeline-query path executed successfully for 2,000 warm samples, with 2,065 total exported samples and zero drops: **9,276,036 IA vertices, 3,092,012 IA/clipping primitives and approximately 4,948,052 VS invocations**, versus 356,149–356,759 PS invocations. There is no transparent pass, geometry/hull/domain/compute work or primitive clipping reduction in this fixture. These counts support prioritizing vertex/geometry processing and cache locality; they do not themselves establish GPU stage timings, overdraw ratios or memory-bandwidth bottlenecks. Counter-enabled timings remain diagnostic. No GPU optimization is claimed.

### Profiler completion and recovery

The final direct profile's v2 receipt is intact: 6,193 scopes, zero dropped/pending, matching completion hash and 4,000 warm measured scopes with zero counter bytes. Its packaged export timed out after 60 seconds; subsequent Stop calls returned Windows 0x80070005. **Allocation callback/stack correlation for this capture is BLOCKED**, not inferred from zero counters. Three raw ETL chunks were copied and SHA-256 verified before cleanup; reconstruction/correlation awaits an agreed analysis slot.

All native targets ended before the agreed 12:25:08 UTC deadline. Cleanup overran the host window: session 219 was paused and its exited target detached; no service, foreign process, privilege or registry setting was changed. The documented session lifetime monitor was attached to an owned short-lived helper; after its exit, status confirmed **session 219 no longer exists**. Host release was sent to the stability path at 12:38:36 UTC. The timeout/recovery is preserved in the receipt. No new measurement ran during cleanup and no profiler-free claim preceded verified session removal.

**Current outcome: CPU, relative GPU and unprofiled warm allocation remain CHANGES REQUIRED.** Targeted native warnings, first-capture parity, resource correctness, upload and accounted-memory checks pass within the scope above. There is no new full-route movement-hold evidence and no default activation. Further native/performance work and CPU-intensive ETL reconstruction wait for another coordinated slot.

## Integration and source identities

Groundwork PR #283 was rechecked with clean required CI and no unresolved threads, then merged as `de3bbf147c941171a0359a0744d65f506b9dc472`. WYU PR #137 was similarly merged as `bf5cc3c5b77c36925b11e0fa912060fb016596be`. Both repositories have remote/default/target `master`. Subsequent Groundwork master `7e4362b01a36346b56ceed8447abe00d154417e1` (PR284) was integrated unchanged in `8340ff2`; the diff against it contains no physics implementation changes. Current WYU master checked: `6064e839b3ff8a9b09c3074f8e5905d6df7d573f` (the separate retention/R09 path). This work does not edit that implementation.

Source snapshots are deliberately separate:

- `634ed55f4a4d66528891c3ebf19f9e073fe12ce5`: compact private identity/reference scratch, tight cell acceptance, reference preparation and initial allocation tracing. The successful direct allocation profile executed this source overlay with frozen WYU client `77e0962bad77a5ce3d6991373d78a4a44a399e9b` and all 209 payloads verified before launch. It is not a current immutable WYU package or installed-reference qualification.
- `1c597524d9fb46378b01be35792f7654f7e9596c`: uniform-model AABB LOD/range proof, pipeline-query diagnostics, completion receipt and diagnostic I/O cleanup correction. Twelve targeted CPU/diagnostic tests passed locally.
- `b2e07f7`, integrated in `8340ff2`: batched group counts/reference emission and cached cell reads. The later added large uniform-cell and cell-size checks require the final CI result; do not relabel the earlier twelve-test result as this head's test result.

## CPU changes and evidence limits

Private instances store a 32-byte payload, model index and ordinal (**40 bytes instead of 88**). Seed/recipe/cell identity is reconstructed exactly at the public boundary. Stable grouping stores eight-byte cell/index references instead of 72-byte public records and emits the public records once. For 52,001 instances the two array-payload reductions total **5,824,112 bytes**. Pre-admission limits remain conservative; no quota was expanded. Cell fields remain within the existing 256-byte allowance, with an explicit CLR-size regression check.

Staged and resident cells retain conservative tight bounds and outward-rounded center-position AABBs. Only proven uniform-model cells take the bulk LOD/range path: upper distance <= NearEnter proves all-near, lower distance > NearExit proves all-far. Uncertain/boundary/mixed cells keep scalar predicates. The original cell rejection, inclusive comparisons and material/identity order remain. Rejected cells still update LOD history. Frame abort does not install staged bounds or history.

Reference origin and payload-table lookup happen once per consecutive cell run under the existing stream gate. A byte-identical mapped-reference prefix skips the two scalar comparisons; differing bytes retain the original value-equality path, including signed zeros. No fence, revision, admission, upload allowance or arena lifetime changed.

The portable benchmark separates normal fused selection from diagnostic LOD/visibility selection and reference-origin reading. It excludes native draw commands, actual reference-buffer preparation and GPU work; its total is not the render-CPU gate. The WP16-shaped fixture uses the same population/positions/model thresholds but sparse ordinals and axis-aligned probe planes, not the complete installed camera route. Raw per-sample ticks are retained for the later probes; totals use per-sample sums.

**Timing observations are not acceptance evidence.** A concurrent full R09 campaign was discovered after these probes. Affected UTC intervals: 11:05:46–11:06:45 (mixed ABBA), 11:25:15–11:25:23 and 11:28:40–11:28:47 (bulk probes). The rendering stability path was notified with these exact intervals; no foreign process was stopped. All affected receipts are marked `acceptanceEligible=false` and `concurrentR09=true`. Repeat only the affected paired probe after exclusive host release. Do not claim the 0.50 ms native gate from these observations.

Exploratory mixed-fixture ABBA observed full-visibility selection p50 1.50–1.55 ms before versus about 1.00 ms at source634, and reference-origin reading 0.90–0.95 versus 0.115–0.117 ms. A later WP16-shaped bulk probe observed selection p50 0.456–0.472 ms; the boundary probe remains slower. These values have the concurrency limitation above, different source/fixture scopes and no causal or production approval. Receipts: [mixed probes](wp16-runtime-performance/cpu-exploratory.json), [initial bulk](wp16-runtime-performance/cpu-bulk-probe-01.json), [batched bulk](wp16-runtime-performance/cpu-bulk-batch-01.json).

Manual per-instance SIMD/SoA remains deferred until the residual path is measured on a quiet host. Existing span fill/comparison operations avoid additional ISA requirements. Tight cell acceptance and uniform LOD eliminate work rather than change precision. General incremental camera caching has no demonstrated value for the changing camera inputs and would need full cut/history invalidation; it was not added.

## Allocation stack attribution

The installed VS18.12 allocation Base collector was calibrated without a GPU run: **152/152 known MakeAnchor objects**, all **8,929 allocation events with stacks**, zero reported loss. The raw byte[53] object size is 77 bytes, matching the counter's aligned 80 bytes. A redirected cmd-child control captured zero allocation callbacks and was rejected; only direct managed-target launch is valid here. [Calibration receipt](wp16-runtime-performance/allocation-calibration.json).

The direct native source634 LOD profile (PID12500, owner OS TID2960) exited zero and its owned collector session stopped. Raw/converted traces contain the same **183,884 allocations**, all with stacks and exact per-thread QPC/size identity, zero loss/truncation. All **6,193 scope records** are inside trace coverage, with no overlap/drop/pending record. Warm sequences **66–2065** contain **4,000 measured scopes: counter zero and allocation callbacks zero**. One initialization scope (sequence5) matches **5,894,984 aligned bytes** to 17 callbacks. [Correlation receipt](wp16-runtime-performance/allocation-correlation.json).

**The historical 1,400/7,856-byte events did not reproduce. Their stacks and cause remain unresolved.** A successful tracked run cannot retroactively attribute them or prove the complete unprofiled zero-allocation requirement. Counter-only controls remain diagnostic, not a gate waiver; runtime/GC configuration was not changed. Profiler timings are not performance evidence.

New allocation tracing is explicit opt-in, preallocated and bounded. It records QPC, OS thread, sequence, counter delta and measured-scope presence; serialization/I/O happens only during disposal. Version2 requires a SHA-bound `.complete` receipt. An independently found P1 (disk-full flush could escape and bypass subsequent native teardown) was corrected; an injected I/O failure test passes in the twelve-test snapshot. Raw ETLs contain broader system metadata and remain private. Public receipts contain no such trace payload.

## GPU investigation and remaining work

The current flat prop path has no PBR textures, normals/UV material shading or prop shadows. It submits **3,092,012 triangles in four draws** in the fixed scene. At an observed off-arm GPU p95 of 359.488 microseconds, +15% permits only 53.923 microseconds additional work. Common legacy/cooked GPU cost and this geometry workload do not establish an indirect-submission benefit. Exact vertex/pixel/overdraw/bandwidth attribution remains open; no GPU performance correction is claimed.

Installed Nsight Graphics2026.4.1 was attempted. Attempt1 rejected Blackwell multi-pass metrics and failed connection; attempt2 with debug-layer suppression also failed; attempt3 explicitly forwarded the qualification environment and preserved the debug layer but still failed connection. These failed attempts are retained, including the differing debug-layer setting; they are not comparisons or native-warning evidence. No further equivalent retries are planned without new evidence.

The fallback diagnostic adds bounded D3D12 pipeline statistics around existing opaque/transparent prop edges. It reuses the eight timestamp slots and their completed draw-fence checks, resolves only initialized queries and records pass presence. Sixteen queries, 1,408 logical extra readback bytes and 4,096 preallocated samples are accounted; physical committed bytes are distinct. There is no new wait, visibility readback or submission path. Query lifetime/source review passed; the targeted hardware execution is recorded above. Counter-enabled timings remain instrumented diagnostics.

## Gates and next action

| Requirement | Current disposition |
| --- | --- |
| CPU p99 <=0.50 ms | **CHANGES REQUIRED:** targeted native LOD p99 = 2.8795 ms. |
| Prop GPU p95/p99 <=2/3 ms | **PASSED** in the targeted LOD comparison; full protocol remains open. |
| Relative GPU p95/p99 <=+15/+20% | **CHANGES REQUIRED:** targeted +101.62/+155.31%. |
| Zero warm allocation | **CHANGES REQUIRED:** unprofiled 7,856 B events recur; latest profiled callback correlation **BLOCKED** by export/reconstruction. |
| Native warnings, first captures, resource/upload/accounted-memory regressions | **PASSED** for the targeted `5857edf` runs and 21 native cases; scope limits above apply. |
| Full route/close-view, movement holds, installed package/reference acceptance | **BLOCKED**; no new full qualification claim. |

After another explicit host/analysis release: reconstruct the preserved ETL chunks, correlate actual callbacks with v2 scopes, then address remaining CPU and vertex/geometry work using equivalent workloads. The initial paired/native/counter block above is complete and must not be blindly repeated. Implement a GPU change only if measurements support it. Repeat the full installed campaign only after the blockers and exact package/reference prerequisites are resolved. WYU #67 material/Construction close-view and owner acceptance remain open. **#214 stays NO-GO; no default activation.**
