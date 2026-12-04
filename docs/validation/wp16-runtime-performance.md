# WP16 runtime performance engineering · 4 December 2026

**Acceptance: BLOCKED. #214 recommendation: NO-GO.** This work reduces bounded CPU work and adds opt-in diagnostic attribution. It does not qualify WP16, change defaults, or implement GPU Scene, compute culling, GPU-driven instancing or ExecuteIndirect. The original [prop report](wp16-prop-performance.md) and WYU's `static-glb-wp16-results.md` / `static-glb-prop-performance` remain authoritative for their original sources and failed gates.

## Integration and source identities

Groundwork PR283 was rechecked with clean required CI and no unresolved threads, then merged as `de3bbf147c941171a0359a0744d65f506b9dc472`. WYU PR137 was similarly merged as `bf5cc3c5b77c36925b11e0fa912060fb016596be`. Both repositories have remote/default/target `master`. Subsequent Groundwork master `7e4362b01a36346b56ceed8447abe00d154417e1` (PR284) was integrated unchanged in `8340ff2`; the diff against it contains no physics implementation changes. Current WYU master checked: `6064e839b3ff8a9b09c3074f8e5905d6df7d573f` (the separate retention/R09 path). This work does not edit that implementation.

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

The fallback diagnostic adds bounded D3D12 pipeline statistics around existing opaque/transparent prop edges. It reuses the eight timestamp slots and their completed draw-fence checks, resolves only initialized queries and records pass presence. Sixteen queries, 1,408 logical extra readback bytes and 4,096 preallocated samples are accounted; physical committed bytes are distinct. There is no new wait, visibility readback or submission path. Query lifetime/source review passed; **hardware execution is BLOCKED** by the exclusive R09 campaign. Counter-enabled timings will remain instrumented diagnostics.

## Gates and next action

| Requirement | Current disposition |
| --- | --- |
| CPU p99 <=0.50 ms | **BLOCKED** for the final native source; previous qualification failed. |
| Prop GPU p95/p99 <=2/3 ms | Prior source passes within its scope; final source **BLOCKED**. |
| Relative GPU p95/p99 <=+15/+20% | Previous qualification **CHANGES REQUIRED**; no new passed evidence. |
| Zero warm allocation | One source634 profiled LOD run **PASSED**; historical deltas unresolved, full requirement **BLOCKED**. |
| Zero native warnings, pixels, holds, residency/upload/lifetime | Earlier scoped evidence retained; final native regression **BLOCKED**. Source/contracts and targeted tests do not replace it. |

After explicit host release: run the bounded paired CPU probe, final native prop/rebase/budget/abort tests, one pipeline-counter capture, and equivalent props-on before/after comparisons. Implement a GPU change only if these measurements support it. Repeat the full installed campaign only after the blockers and exact package/reference prerequisites are resolved. WYU #67 material/Construction close-view and owner acceptance remain open. **#214 stays NO-GO; no default activation.**
