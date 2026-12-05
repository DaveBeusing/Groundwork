# WP16 runtime performance engineering · 5 December 2026

**Acceptance: CHANGES REQUIRED. #214 recommendation: NO-GO.** This work reduces bounded CPU work and adds opt-in diagnostic attribution. It does not qualify WP16, change defaults, or implement GPU Scene, compute culling, GPU-driven instancing or ExecuteIndirect. The original [prop report](wp16-prop-performance.md) and WYU's `static-glb-wp16-results.md` / `static-glb-prop-performance` remain authoritative for their original sources and failed gates.

## Whole-cell output and allocation follow-up · 5 December 2026

Groundwork master `5e33e9f19b6ef69985da920093fe23ffd58941d7` (PR #288) was integrated unchanged in `1f8307e8b6c79940d64d71aa1526f60aa4681f63`; WYU master remains `55f7991941e621fd357674f77890246aa4f64ab2`. Both remote/default/target branches are `master`. The R09 diagnostic changes are disjoint from this follow-up's `PropSelectionOrder` change. PR #285 remains a draft. PR #201 remains open and does not provide this optimization. #213 is closed; #114, #210, #214 and WYU #44/#67 remain open.

### Whole-cell run expansion

`d62a423` records one negative-length marker in existing scratch only after the existing full-cell visibility, range and uniform-model/LOD proof. Group expansion writes each original instance directly to its stable destination. It skips the reserved, intentionally stale scratch tail; checked length validation bounds it by the remaining selected count and active cell length. Singleton cells remain scalar (`598ca7a`). No extra array, cache, visibility predicate, identity, quota, upload or lifetime contract is introduced.

A fresh, exclusively coordinated ABBA at `598ca7a97be8188cde0246f051ffa9b01f91bc0d` completed 8,000 native LOD-transition frames. Combined CPU quantiles use each frame's summed phases, never sums of component quantiles:

| Arm | CPU p50 / p95 / p99, µs | Warm allocation |
| --- | ---: | ---: |
| Before A1 | 876.8 / 1,845.0 / 2,107.1 | 0 |
| Candidate B2 | 378.3 / 1,163.1 / 1,824.1 | 0 |
| Candidate B3 | 389.3 / 1,208.8 / 1,782.3 | **7,856 B**, frame 1,536 / sequence 1,601 |
| Before A4 | 751.6 / 1,636.2 / 1,973.8 | 0 |

Paired CPU-p99 changes are **−13.43% / −9.70%**; the 500 µs gate still fails. First-capture BMP and pixel hashes are identical; all four arms have matching camera inputs, instance/draw workload, upload totals and peaks. Accounted CPU maximum is 6,138,324 B; native backing is 4,259,840 B. Metadata uploads total 1,721,920 B in 110 frames, payload 640,000 B in 20 frames, maximum per frame 32,000 B. Native warnings/errors/corruption/live children are zero. This supplies no new off-arm relative-GPU gate or complete-route/movement-hold evidence.

The associated mixed scalar probe revealed a real regression signal: normal rejected selection p50 increased from 137.1/133.6 to 175.0/165.8 µs; normal inside p99 from 1,080.1/997.7 to 1,334.4/1,239.3 µs. It is not dismissed because the rejected loop's source is unchanged. An isolated six-arm private experiment changed only `SelectionOrder.RecordCell` to `NoInlining`. Rejected p50 was 133.5/130.3 µs, versus before 140.3/130.7 and automatically inlined candidate 203.8/163.6 µs; outputs/counts match and all portable allocation counters are zero. Some inside/boundary tails drift materially, so those observations are not a general latency guarantee.

Two **separate instrumented** JIT dumps, excluded from timing evidence, show the cause candidate: the before Select retains a `RecordCell` call (3,431 native code bytes), while the candidate inlines it (3,626 bytes). Both dumps are Tier0-FullOpts; both retain `SortGroupsCore` calls. `190b8123e333da53b6cddd20596fe37518f06e8d` adds only the measured method boundary and an explanatory comment. No GC/tiering/PGO setting was changed in timing runs. Final native validation is recorded separately below; do not transfer the `598ca7a` timing claim to a different source.

### Allocation hypothesis: controlled rejection, not attribution

The unprofiled **7,856 B** delta recurs with zero payload and metadata uploads. It remains an unsatisfied zero-warm-allocation gate. Prior EventPipe GC proximity does not identify an object or prove a counter correction.

A private owned-child .NET 10.0.14 control used the exact matching DAC and pinned ClrMD 3.1.512801 assembly. Synchronized owner-thread counter rereads bracketed suspended DAC snapshots, with stable pre/post gaps. Idle produced delta 0; a known aligned 80 B object produced delta 80. The background case completed concurrent GC (index 0→3) and cleared allocation-context pointer/limit, with unused bytes 8,120→0, but **counter delta remained 0** and derived counter-plus-unused changed 8,200→80. Its bookkeeping classification and acceptance are **false**. Therefore clearing a context is insufficient to explain the observed positive deltas. This control does not identify the historical allocations or waive the gate.

Attempt 1 failed closed because this exact ClrMD version does not register `SOSDac` directly. The corrected observer borrows the exact provider's named `_sos` field through `IAbstractDacController`, with assembly/type/field guards and the runtime lifetime. Attempt 2 completed with parent and all three children exit 0, no timeout and zero owned processes after Job cleanup. Addresses, process/thread identities and raw trace metadata stay private. The observer never attaches to foreign processes and introduces no product dependency or runtime setting.

The .NET runtime's startup-profiler path can disable concurrent GC when a profiler requests `COR_PRF_MONITOR_GC` ([pinned runtime source](https://github.com/dotnet/runtime/blob/6aa72daa24f66c01c3d7b6a32519e9d21396deec/src/coreclr/vm/profilinghelper.cpp#L1313)). The actual VS Base mask was not established: this is a conditional source finding, not proof that the old capture disabled BGC. Its zero-allocation capture remains scoped evidence and cannot retroactively settle the unprofiled positive events.

### Exclusive host accounting

All times are 2026-12-05 UTC. The 14:50–15:00 block retained a partial ABA; no late fourth arm was appended. Its last native process ended 14:58:21; the release notification was late, after 15:00, and no overlapping workload is inferred. The fresh 15:25:30–15:35:30 block completed and automatically returned the host at 15:29:13. A 15:31:53–15:33:53 control attempt rejected insufficient remaining budget **before any build/child**. Its separately confirmed 15:34–15:36 replacement completed and returned at 15:34:10. The six CPU probes and two separate JIT captures in the confirmed 15:40–15:44 block ended and returned at 15:40:28. The final 15:46–15:50 block ended and returned at 15:46:54. No full reference campaign or default activation was performed.

### Final-source disposition and reproduction

At `190b812`, **16 targeted tests passed, zero failed/skipped**, and [required Windows CI passed](https://github.com/DaveBeusing/Groundwork/actions/runs/47537685390). The final native ABBA is **BLOCKED**: its first before arm exited 1 when the unchanged first-capture guard found the window obscured by Explorer. No complete 2,000-frame arm exists; no later arm launched and no late retry or guard bypass was performed. The final NoInlining source therefore has no native performance acceptance claim. Do not relabel the successful `598ca7a` measurements as `190b812` measurements.

Recompute CPU quantiles from the compressed rows using the unchanged nearest-rank definition; use each row's `combinedCpuUs`. Before is one explicit `e66db1a` source-file override built on the integrated master, not the old full package. All common overlay binaries match between arms; [the receipt](wp16-runtime-performance/native-whole-cell-598ca7a.json) binds their SHA-256 values, source override, frozen client, camera inputs, fixed environment, commands and first captures. [Native raw rows](wp16-runtime-performance/native-whole-cell-598ca7a.csv.gz) contain all 8,000 frames. [Fallback receipt and per-sample rows](wp16-runtime-performance/cpu-fallback-noinline-190b812.json) bind six independent processes, 500 samples per phase, processor 2 and the unchanged benchmark (`mixed`, grouping `none`); the only private source override adds the retained NoInlining attribute. JIT outputs are separate, instrumented evidence. The [sanitized allocation control](wp16-runtime-performance/allocation-context-control-190b812.json) preserves both failed classification and containment results. [Final blocked attempt](wp16-runtime-performance/native-final-190b812-blocked.json) records the failed guard and tested source.

Independent source/code and security reviews passed the run decoder and final attribute-only fix. Independent data review recomputed the native log hashes/CPU quantiles and framewise workload/upload equality and identified the fallback regression before correction. It confirmed the private NoInlining override matches production apart from the comment; the timing drift and missing final native run remain explicit limitations. Architecture review of the preceding compact-reference/run approach remains applicable: this follow-up adds no resource, native interface or ownership change. UI/UX interaction review is **NOT APPLICABLE** to this private selection-method change; scoped visual evidence is capture equality, not a full gameplay review.

**CHANGES REQUIRED / #214 NO-GO.** Remaining work: unobstructed, newly coordinated final-source native comparison; exact attribution of positive 7,856 B scopes with GC-policy-neutral evidence; residual visibility/draw-recording CPU work; equivalent-workload relative-GPU qualification; existing WYU #67 close-view and installed-reference prerequisites. The current failed control narrows the allocation hypothesis and does not settle it. No full campaign is justified while these blockers remain.

## Earlier follow-up · 5 December 2026

At measurement/implementation start, Groundwork master was `dabddbbe35cb520e17c6e99902ad2dabd5c99331` and WYU master was `a7211839cb333517ba9fdd31aa25713d66f19162`. Final recheck found Groundwork master `915cdde64c62f0c9349320851f7fece8c27ee853` (PR #287) and WYU master `55f7991941e621fd357674f77890246aa4f64ab2` (PR #141). Groundwork master was integrated unchanged in `8a8c828b345072407c9dd4260c95937925694e01`; the workflow auto-merge preserves both Orbit and WP16 checks. The new Orbit reference policy does not alter static prop mesh packing or the WP16 source files. No hardware timing or installed qualification is claimed for this reconciled head. Both repositories still use remote/default/target `master`. The diagnostic client remains frozen at `77e0962bad77a5ce3d6991373d78a4a44a399e9b`; source overlays are not relabeled as a current installed package. No package pin or activation changes.

### CPU attribution and bounded candidates

The existing native `5857edf` LOD data separates the following observations. Quantiles of individual components must not be added to construct a combined percentile.

| Component | p50 / p95 / p99, µs | Share of summed component time |
| --- | ---: | ---: |
| Visibility, instance predicates and stable output emission | 705.5 / 1,655.1 / 2,013.7 | 58.73% |
| LOD selection | 3.2 / 9.0 / 12.2 | 0.29% |
| Draw preparation and recording | 556.4 / 832.1 / 1,099.6 | 40.98% |

Visibility dominates 19 of the 20 worst combined frames. The 1,870 frames without uploads still have combined p99 2,897.1 µs; upload work does not explain the dominant tail. Cell tests, record generation, material selection, locks, descriptor/native calls and bindings are not each independently timed by these counters. Normal selection is fused; diagnostic selection separately times LOD and visibility. There is no contention or binding bottleneck claim.

`79402716ca33620f47c86905ecd2d840dedfe4d1` consumes the existing stable group counts instead of rescanning all selected 72-byte public records per opaque/transparent pass. No array, draw, binding or resource lifetime is added. A pinned-processor-2 diagnostic ABBA probe observed inside group-scan p99 77.9/78.1 µs versus counts 0.2/0.3 µs; boundary 20.3/21.8 versus 0.2/0.2 µs. Counts, checksums and visible hashes match; warm counters are zero. Total probe timing drift prevents an overall latency claim. This probe includes no D3D12 calls. Its precommit prototype binaries and raw CSVs are retained separately; the committed benchmark reproduces the same scan/count blocks, with an additional optional emission block.

Repeating only public output emission in the immutable fixture costs 357.5 µs p99 in the normal phase and 605.1 µs in the separately measured phase. These diagnostic observations motivated `0511861dbc5af9d974abc3140a67b20de91d99f4`: emit internal 20-byte `PropFrameReference` values directly from the same ordered scratch. Native recording needs model/material/LOD and cell/index, not the public seed/recipe/cell/ordinal identity in every record. Public `VisibleProp`, public identity validation and visibility/LOD predicates remain unchanged. The immutable cell key for required-draw validation is read under the same stream gate; frame revision and submission checks remain unchanged. At 52,001 slots this removes **2,704,052 array-payload bytes**. Actual accounting uses the new size; admission reservations remain conservative. The public benchmark does not exercise compact emission, so its original intervals cannot establish this candidate's latency benefit.

Independent-owner tests cover mixed groups, sparse ordinals, rejected/boundary cuts, hysteresis, staged replacement, abort/retry, dirty-slot reuse, capacity rejection and warm allocation in measured and unmeasured compact selection. [Required CI for `0511861`](https://github.com/DaveBeusing/Groundwork/actions/runs/47509669217) passed 163 portable Rendering and 17 targeted prop/diagnostic tests, zero skipped, plus the cleanup regression. Independent code, architecture and security source reviews passed. The bounded native comparison is recorded below. Source review and CI do not establish feature performance acceptance.

### Native comparisons and disposition

Three bounded blocks use identical frozen client/assets, camera inputs, seed, resolution and render profile. All five module hashes and per-component sources are bound in each receipt, with identical common modules in both arms. Counts and byte-identical enabled first captures, uploads and all CPU/GPU CSV rows were independently checked against raw logs. This is **26,000 unprofiled measured frames in one LOD phase**, not a repeat of the original 180,000-frame reference campaign. Diagnostic CPU probes and 4,000 later profiled frames have separate denominators.

| Diagnostic ABBA block | Before CPU p99, µs | Candidate CPU p99, µs | Paired changes | Disposition |
| --- | ---: | ---: | ---: | --- |
| [Group ranges `7940271` versus `5857edf`](wp16-runtime-performance/native-groups-7940271.json) | 2,731.4 / 2,593.7 | 2,582.4 / 2,534.0 | −5.46% / −2.30% | Retain with isolated scan/count evidence. |
| [Combined retained path `0511861` versus `5857edf`](wp16-runtime-performance/native-compact-0511861.json) | 2,719.9 / 2,836.1 | **2,502.0 / 2,305.8** | **−8.01% / −18.70%** | Retain; still fails 500 µs. |
| [Rank-map experiment `1b54b4a` versus `0511861`](wp16-runtime-performance/native-rank-1b54b4a.json) | 2,285.9 / 2,285.0 | 2,263.3 / 2,176.3 | −0.99% / −4.76% | **Rejected; implementation restored to `0511861`.** |

Do not sum these improvements or attribute the combined-path delta to compact emission alone. For the rejected experiment, first-pair combined p95 worsens 1,910.5→1,983.8 µs (+3.8%). Independent performance review considers the small and variable improvements insufficiently attributable under the requirement to retain proven benefits. The maximum-48-model/96-group parity test is retained as coverage for compact output. After rollback, all `src` matched `0511861`; subsequent master reconciliation adds only the separately owned Orbit changes. WP16 source files still match `0511861` exactly. Final required CI and renewed integration review are bound to the delivered head in the PR.

The retained path has accounted CPU maximum **6,138,324 B versus 8,842,376 B**, exactly 2,704,052 B less. Native backing stays **4,259,840 B**, metadata/payload totals **1,721,920/640,000 B**, maximum upload **32,000 B** and maximum draws **4**. Both retained-candidate runs in that block have zero warm counter deltas. However, the same retained Rendering path records 7,856 B in both later unprofiled before arms of the rank experiment, and the profiled retained candidate reproduces it again. Zero-allocation acceptance remains CHANGES REQUIRED.

The fresh single matching off arm has GPU frame p95/p99 467.904/545.888 µs. Retained candidates have relative p95/p99 **+75.51/+71.52%** and **+114.87/+91.38%**, still above +15/+20%. Their absolute prop p95/p99 are 412.992/433.536 and 527.200/535.488 µs. GPU drift is visible across arms; no GPU improvement is attributed to CPU-only changes. Full five-pair/per-phase acceptance remains open.

All unprofiled process-final native reports record zero warnings/errors/corruption/discarded details/live children. The retained runtime passed 17 targeted native test executions, zero skipped: WARP/hardware pixels and rebase, transparent deferral/real Present, abort/cancellation, replacement/upload pressure and allocation failure. Native case sources are unchanged from the retained test driver (SHA256 `E600730DFE80D23EE77B26CFDC2569C9026514D7F0724D8A13670640E73766B9`); its exact five runtime DLLs are separately preserved for each source and match the variant receipts. No new full-route movement-hold or complete peak-residency proof is inferred.

**Coordination deviation:** the last block was granted by the peer from 11:10:28 UTC for five minutes. I anchored its start at first local work (11:12:17) and learned the peer's explicit timestamp later. Native execution ended 11:16:11 UTC, **43 seconds after the peer deadline**; host release was sent 11:16:50, **82 seconds late**. The recorder's original local deadline is preserved but is not the agreed deadline. The peer reported waiting throughout; no overlap is known, without claiming forensic host-wide proof. The error was disclosed and future coordination uses absolute UTC deadlines. These observations remain unqualified diagnostics; no deadline or formal qualification pass is claimed. No further local measurements are planned in this workpackage iteration.
### Recovered allocation capture

The [new recovery receipt](wp16-runtime-performance/allocation-recovery-5857.json) supersedes only the callback-correlation blocker of the earlier `5857edf` capture. All three original ETL chunks were merged offline with `xperf -merge ... -mergeonly`, preserving their hashes. Independent source-chunk/merged verification preserves all **184,601 allocation tuples**, including duplicates and per-thread QPC/size identity, matching origin/clock headers, EOF and zero reported loss. The strict analyzer then preserves merged-raw/converted tuples across 394,693 events, with **zero missing or truncated stacks**, all 6,193 scopes within coverage, no overlap/drop/pending, and an intact v2 completion receipt. Warm sequences 66–2065 contain 4,000 measured scopes with zero counters and callbacks. The original export failure and the first verification-report serialization failure remain recorded; no live collector was retried.

This capture does not contain the historical 7,856-byte events and cannot supply their stacks. A concrete bookkeeping hypothesis follows from the pinned [.NET 10.0.14 counter implementation](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/comutilnative.cpp#L857) and [background GC allocation-context retirement](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L7448): the counter subtracts unused context space, while one retirement path clears the context pointers without the ordinary unused-space adjustment. This is an inference from runtime source, not attribution of an observed event. Coincident GC/QPC evidence is now available below; an unused-context witness and exact object-allocation attribution remain missing. No GC policy, counter definition, threshold or gate was changed or waived.

### Bounded CPU/GC EventPipe attribution

The [curated EventPipe receipt](wp16-runtime-performance/eventpipe-0511861.json) records two process-scoped diagnostic captures, each 2,000 frames. CLR GC/loader/JIT keywords `0x19`, private GC `0x1`, a 16 MiB buffer and the optional sample profiler were used through Diagnostics.NETCore.Client 0.2.661903; TraceEvent 4.0.0 converted with local symbols only and a 500,000-event cap. Raw traces and full exports remain private. Capture/analyzer source hashes and component hashes are retained. The [host inventory](wp16-runtime-performance/host-2026-12-05.json) records CPU, GPUs, driver, OS, SDK and runtime, without machine identifiers.

The `0511861` CPU lane has 142,645 thread-stack samples: 137,090 external and 5,555 managed. Only **671 managed samples** fall inside measured warm render scopes; all 671 have stacks. Leaf counts include sorted output emission 246, DrawPropsCore 203, PollGCWorker 109 and byte comparison 62. These are sample counts, not on-core cycles or component timing percentages. Sampling introduces suspension/polling work; the PollGC population must not be presented as normal runtime cost. It identifies output emission and reference/draw preparation for investigation, without isolating locks or individual bindings.

Rundown was requested after frame 1,950. **84 of 4,000 warm scopes lie outside this trace**; zero event loss does not remove that coverage gap. The valid v2 completion receipt still covers the full scope log. A 7,856-byte delta at sequence 1,577 lies inside trace coverage, in a 1,190.7 µs scope. On a separate GC thread, BGC1stConStop, BGC2ndNonConStart and BGC2ndNonConStop occur +7.7/+27.1/+111.1 µs after scope start. BGC2ndConStop occurs +1,527.7 µs, **337 µs after scope end**. This confirms temporal overlap with background marking; it does not identify an allocated object or prove context retirement caused the delta. Exact all-object callbacks/context state remain missing, so no bookkeeping waiver is made.

The GC-only control uses Rendering/backend `5857edf`, common modules `0511861`, different providers and no sample profiler/rundown. It covers all 4,000 warm scopes with zero deltas. Source/provider differences confound any claim that the sampler caused the positive event. Both owned targets and helpers exited zero; offline processing completed and no global collector was created.
### GPU attribution limits

The dense pipeline fixture submits 100,000 grass triangles, 2,496,000 near-Boulder triangles, 496,000 far-Boulder triangles and 12 Construction triangles, exactly matching 3,092,012 pipeline primitives. Boulders therefore account for **96.77% of submitted prop triangles**. This prioritizes their geometry workload; it does not attribute GPU time to a stage or model. About 4.95 million VS invocations and 356 thousand PS invocations do not measure vertex-cache misses, physical bandwidth, unique pixels or overdraw ratios. Existing depth tests/writes do not expose their rejection cost separately. This flat prop path has no prop shadows or PBR texture shading. Four draws and existing resource bindings/barriers remain; their GPU cost is not independently timed.

No GPU optimization is claimed or implemented in this follow-up. Existing 16-bit indices and capability-selected GPU-upload buffers were not reimplemented. The previously rejected identity-quaternion shader branch was not repeated. Relative GPU limits remain +15/+20%; #214 remains NO-GO.
## Historical targeted native follow-up · 4 December 2026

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

**Historical outcome at the end of 4 December: CPU, relative GPU and unprofiled warm allocation remained CHANGES REQUIRED.** Targeted native warnings, first-capture parity, resource correctness, upload and accounted-memory checks pass within the scope above. There is no new full-route movement-hold evidence and no default activation. The 5 December follow-up above supersedes that pending reconstruction status.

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
| CPU p99 <=0.50 ms | **CHANGES REQUIRED:** whole-cell source `598ca7a` p99 = 1.8241/1.7823 ms; final `190b812` native comparison blocked by the first-capture guard. No gate pass. |
| Prop GPU p95/p99 <=2/3 ms | **PASSED** in the targeted LOD comparison; full protocol remains open. |
| Relative GPU p95/p99 <=+15/+20% | **CHANGES REQUIRED:** fresh retained-path +75.51/+71.52% and +114.87/+91.38%, using one matching off control. Full protocol remains open. |
| Zero warm allocation | **CHANGES REQUIRED:** 7,856 B recurs at `598ca7a` frame 1,536. The independent DAC control does not reproduce a positive bookkeeping delta; exact object/context attribution remains open. |
| Native warnings, first captures, resource/upload/accounted-memory regressions | **PASSED** within the retained `0511861` runs and 17 targeted native test executions; scope limits above apply. |
| Full route/close-view, movement holds, installed package/reference acceptance | **BLOCKED**; no new full qualification claim. |

The preserved ETL reconstruction is complete. Remaining work is exact adjudication of positive counter windows, additional measured CPU output/reference-preparation work, and GPU stage/model attribution on equivalent workloads. The rejected rank map is not retained. No further local measurements are planned in this iteration; do not blindly repeat completed blocks. Implement a GPU change only if measurements support it. Repeat the full installed campaign only after the blockers and exact package/reference prerequisites are resolved. WYU #67 material/Construction close-view and owner acceptance remain open. **#214 stays NO-GO; no default activation.**
