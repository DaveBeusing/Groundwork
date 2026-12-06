# R09 release-to-ready investigation

Status, 5 December 2026: **CHANGES REQUIRED**. The preserved two numeric violations are real. Existing observations do not identify their individual native-preparation, scheduling or observation components. No runtime performance correction is justified by these data alone; no resource or latency limit is relaxed.

## Frozen evidence and current integration

The completed installed comparison uses Groundwork `0f08229fdf706b3b18efb411d7b873b68b2e11a1`, package `0.1.0-dev.47304555720.1`, and WYU client `6064e839b3ff8a9b09c3074f8e5905d6df7d573f`. The accepted replacement reference is the Ultra9 285HX / RTX PRO 5000 Blackwell Laptop workstation. Both arms use identical installed bytes and common retention behavior; only immutable density classification mode differs. WYU evidence PR138 was merged at `a7211839cb333517ba9fdd31aa25713d66f19162`. Initial investigation bases were that WYU master and Groundwork master `dabddbbe35cb520e17c6e99902ad2dabd5c99331`; they do not retroactively change the measured executable.

The [complete installed report and four archives](https://github.com/DaveBeusing/wyu/blob/a7211839cb333517ba9fdd31aa25713d66f19162/docs/qualification/r09-full-reference-2026-12-04.md) retain 18 cells, 180 main and ten replacement batches, 2,256 complete physical flights plus one failed uncredited parser warmup, and 1,800 selected measurements plus 360 warmups. Excluded originals remain present. Archive manifest SHA-256 is `4E124385CE124B13BB29456219B716B3ABB60209130B55A39ADE79DDEA7287A6`. Historical PR132/133 remain frozen and unmerged. Installer lifecycle PR135 remains separately PASSED and is not routinely repeated.

On5December2026 the manifest and all four archive hashes/sizes were independently rechecked against both C: originals and Git d96aff3/a721183: unchanged. The earlier full11,744-entry verification therefore remains applicable; it was not redundantly rerun.

## Timeline: original index12, candidate Retry4

Stock/Natural/AtHandoff/pair1/candidate/Retry4 uses QPC frequency10,000,000Hz. Exact UTC cannot be recovered for these individual events; batch metadata UTC is not a QPC calibration. The batch ran between11:42:26.2235056Z and11:44:03.2902682Z on4December2026.

| Path | Release request QPC | Observed ready QPC | Elapsed ms | Publishing worker ended before release |
| --- | ---: | ---: | ---: | ---: |
| Movement | 3547676984357 | 3547678330534 | **134.6177** | 71.3582ms |
| FirstEdit | 3547682054331 | 3547682779040 | **72.4709** | 21.0092ms |

Both exceed the unchanged50ms limit. Publishing queue waits are9.8270ms and0.0792ms; worker durations140.1504ms and109.0841ms. They precede the measured upload interval. Private workers also ended earlier. No recorded worker from any path overlaps either failed interval. FirstEdit release occurs372.3797ms after Movement observed-ready; the windows are sequential. Later Core publication, terrain presentation and movement admission are outside both intervals.

Adjacent candidate Retry3/5 Movement observations are7.3413/8.1625ms; FirstEdit8.1018/8.0060ms. Control Retry4 is7.4308/7.5331ms. These are sequential comparisons, not simultaneous counterfactuals. A longer candidate Retry3 worker/mesh can coexist with an ordinary upload observation, so proportional generation cost does not explain the failures.

Movement publishing reused64 bricks and generated none; FirstEdit reused63 and generated one. Candidate publishing interval-proof counts are zero for both paths. Density proof work is earlier and cannot directly consume this upload window. This does not exclude secondary effects such as earlier allocation pressure; the logs lack that causal evidence.

## What is and is not measured

The existing R09 gate holds the **host render thread before native mesh preparation**. It is not a GPU fence. The release timestamp precedes `TaskCompletionSource.TrySetResult`; the dedicated render owner synchronously waits on that task. It then allocates/maps/fills the native upload resource, confirms the exact candidate under the existing authority locks and writes its native handle. The observer polls the existing `IsVolumeTerrainReady` predicate with `Task.Delay(8)` and timestamps its eventual return.

Consequently, release-to-observed-ready includes possible pre-signal preemption, owner wake-up, driver/native allocation/Map/CPU filling/Unmap, lock waits and observer timer/ThreadPool scheduling. Eight milliseconds is a requested polling delay, not a maximum. Subtracting8ms would not produce a valid corrected latency. There is no separate terrain copy/fence in this path, so this is not GPU execution or physical display time.

| Factor | Historical evidence |
| --- | --- |
| Brick generation, density, meshing, worker queue | Timed earlier; recorded intervals do not overlap failures. |
| Terrain publication authority | Later, with unchanged Core/provider handshake; not inside these windows. |
| Lease and resource availability | Endpoint counts fit their budgets, retained predecessor remains valid and shutdown settles to zero. No timed lock/retirement witness localizes the stalls. |
| Owner versus observer scheduling | Both contribute to the interval; separate timestamps are absent. |
| Driver allocation/Map/fill | Present in the source path, absent as distinct historical intervals. |
| GC, temporary allocations, ThreadPool contention | No correlated GC/allocation/stack trace; scheduler saturation counters are not CPU-saturation proof. |
| OS preemption or another process | Not captured by these raw observations; no retrospective attribution is justified. |

All1,440 Direct flights retained the exact allowed active roles/identities and ended with zero native children. Canonical fingerprints match. Those successes remain separate from the latency failures.

## Bounded diagnostic candidate

An optional preallocated engine probe records preparation-start, prepared, confirmation-requested, confirmation-lock-entered, native-ready-write and service-completed QPC, plus actual renderer epoch and generation. No callbacks, logging, heap allocation or locks are introduced under the owner authority lock. Reads make one bounded snapshot attempt. Absent hooks perform no diagnostic timestamp calls. Prepared/rejected/partial/foreign evidence cannot claim ready.

Native-ready-write occurs under the original lock, while service-completed is recorded after unlocking. An observer can see operational readiness between those events: a valid ready snapshot may have `Complete=false` and `Completed=0`. The trace must not wait for service completion or substitute a diagnostic timestamp for the operational predicate.

The WYU consumer binds the optional internal schema only with `WYU_R09_UPLOAD_LATENCY_TRACE=1`, records owner resumption and the return from signalling, and reads the trace **after the original observed-ready timestamp**. Reflection and serialization stay on the diagnostic host, outside authority locks. Managed GC/ThreadPool counters are process-wide cumulative checkpoint values; they are neither thread CPU time nor automatic causal attribution. The owner can resume before the releasing thread finishes signalling; the post-unlock completion can occur after observer readiness. Both races are legitimate.

The deterministic regression models native readiness at+10ms and an observer continuation at+134ms without a real timing sleep. The original observation must remain134ms and over50ms. Missing, foreign or inconsistent diagnostic evidence must fail closed. This demonstrates a measurable observation gap, not its occurrence in the historical flight.

**PASSED — targeted validation:** 17 portable engine trace cases, 72 full protocol/environment cases and 42 deterministic decoder cases. Two additional historical regressions parse the byte-exact original failed flight using the actual current summary implementation: both134.6177/72.4709ms violations and the50ms limit remain, and missing old trace evidence cannot be invented. Release builds of the initial integration sources and frozen-base diagnostic sources succeeded. No required CI result is inferred from these local checks. The optional service-completion race and full-parser trace integration defects found during independent review were corrected before successful native collection.

## Minimal native reproduction

At the exclusive host checkpoint on5December2026, twelve predeclared Stock/Natural/AtHandoff/Retry flights completed from10:50:51.3526836Z to10:52:20.694221Z: control then candidate, one warmup plus five measured flights each. The same separately built portable payload served both modes. Its engine source base is0f and client source base6064, with exactly three diagnostic source overlays each. This is **unqualified source-overlay evidence**, not the original installer or an immutable verified package. No installer lifecycle, profile registration or default activation was repeated or changed.

The first attempt exited before measurement because the new launcher omitted `wyu-volume-smoke.fixture`. Its failure and empty measurement set remain preserved. The corrected fresh attempt retains that original namespace guard and all original CLI success/landing/final native-zero/Retry-SETTLED checks, then runs the full strict parser with the trace decoder. It verifies actual NVIDIA10DE:2C38 / driver32.0.15.9653 receipts and payload/source hashes. Every child exited0 with empty stderr. No data from the failed attempt receive measurement credit.

The new portable diagnostic payload has205 files, **not the original installer's209 files**. Its bytes and three engine/three client source overlays are separately bound. The new pair has36 trace rows, including six warmup rows. All QPC decompositions conserve the original interval. Corresponding inventories match for2,304 brick and288 mesh pairs including warmups. All144 original numeric-gate checks across the twelve flights pass, including the two separate50ms endpoints. All process-wide GC-pause and collection-count checkpoint deltas are zero in these36 windows; this says nothing about the old process or unobserved between-checkpoint scheduling.

Each table cell is p50/p95/p99 in milliseconds from the five measured flights of that arm/path; p95=p99=max. No arms, paths or cohorts are pooled.

| Path | Control release-to-observed-ready | Candidate release-to-observed-ready | Control native-prepare p95 | Candidate native-prepare p95 |
| --- | ---: | ---: | ---: | ---: |
| Movement | 8.0518/8.8826/8.8826 | 8.1593/8.8084/8.8084 | 6.6964 | 1.8007 |
| FirstEdit | 8.6531/9.0795/9.0795 | 7.7774/8.5023/8.5023 | 1.7145 | 1.8776 |
| Recovery | 8.1952/9.0569/9.0569 | 8.1416/9.1829/9.1829 | 2.8285 | 2.7552 |

The largest measured native preparation is6.6964ms, owner wake-up0.0577ms, confirmation-lock wait0.0005ms, and observation lag7.7245ms. The latter establishes a normal polling/observation cost in this diagnostic pair, **not the cause of the historical134.6177/72.4709ms events**. No long episode was reproduced; GC, OS/ThreadPool preemption, driver allocation and historical lock contention remain unproven hypotheses. Reducing the polling delay or changing scheduling/GC policies is therefore not presented as a verified correction for those events.

**NO-GO — latency acceptance:** the old two failures remain. No runtime latency fix is claimed and no new full matrix is warranted yet. The instrumentation enables an appropriately scoped future capture if the failure recurs. New master packages, exact consumer pins and installed qualification follow owner-approved integration; an unmerged diagnostic overlay cannot replace the frozen installed reference. Required release/display gates remain separate.

The independently reopened diagnostic evidence archive has59 exact text/source entries,5,119,561 uncompressed bytes and736,922 ZIP bytes, SHA-256 `AA5DE6F19C80284EEE6AC94AF8443854030DBBC74080EB5A50CB98AE0E2DD91C`. Its public manifest has SHA-256 `38E99D5648A0641B262B60D56A29AB5C816AC4405D066C065A7FE5AD1D26C0C4`. It retains all successful raw/parsed flights, pair-separated CSV/JSON, the actual decoders/producer source snapshots, payload hashes and a declared path-redacted initial-failure excerpt. No slot worlds, profile backups, executables, DLLs, NuGet packages or ETL are included. Original successful and failed bytes remain intact locally. This is byte-preservation evidence, not installed or production approval.

## Density-interval recommendation

**NO-GO for declaring performance qualification.** Correct conservative classification and canonical parity have passed; a reproducible10% cold-brick improvement has not. This is separate from the upload-latency blockade and is not a proposal for a new production limit or default activation.

The candidate avoids19,200 final sign scans of135,000 newly generated bricks (14.22%). It avoids **zero canonical density or material evaluations**: the exact arrays are populated before classification. Fresh surface-free counts100,800, reused bricks172,200, fresh/reused meshes22,200/16,200 are identical in both arms. Existing mesh suppression and #202/#203 reuse cannot be credited again to the analytic proof. Cave/connected generators, unknown samplers and uncertain edited intervals retain the exact final sign scan; halo, quantization and Transvoxel inputs remain exact.

Installed metrics are QPC wall latency, not per-thread CPU execution. All pair/cohort/path/role groups stay separate; each pair has five flights, with optional-role N≤5. Nearest-rank p95=p99=max. The existing portable cold-brick pair-p95 changes are−13.82%,+2.61%,−3.65%,−4.70%,−5.97%: not a consistently reproduced10% gain. Historical pooled portable summaries are not R09 N5 evidence. Full installed publishing-worker summaries also have mixed results, and are not a cold-brick CPU-specific endpoint.

For completeness, the [historical portable report](../../benchmarks/Groundwork.DensityIntervals.Benchmarks/results/2026-12-03/Report.md) retains these original p50/p95/p99 milliseconds (100 observations per arm across five process pairs,18 independent stores per cohort). This table is copied from that separate study, not newly pooled installed data. True process CPU is available only for the whole generation/plan/mesh cohort; cold-brick-specific thread CPU was not measured.

| Historical metric | Unchanged master | Candidate |
| --- | ---: | ---: |
| Cold-brick generation elapsed wall | 594.163/779.196/847.583 | 573.304/716.596/812.351 |
| Whole-cohort process CPU | 859.375/1109.375/1187.500 | 812.500/1015.625/1203.125 |
| Mesh construction elapsed wall | 127.454/165.452/170.569 | 119.229/149.304/201.140 |
| Serial caller queue wait | 0/0/0 | 0/0/0 |

That queue result is zero by construction, not a protected scheduler result. Mesh p99 and process CPU p99 increase in the historical pooled observation; attribution to the unchanged mesh algorithm is not established. The per-pair results above and the full installed pair-separated CSVs remain authoritative for their own scopes.

ForcedEarly omits unavailable private work and forces full publishing fallback. ForcedRecovery instead rebuilds the private recovery source (64 bricks/eight meshes), which publishing may then legitimately reuse; a publishing fallback flag alone cannot validate that case. Existing exact parser/reuse checks enforce the distinction.

Portable returned triangle payload is7,663,656bytes per18-store cohort in both arms; charged bricks50,836,608 and plan metadata2,376bytes match. These sum independent stores, not simultaneous residency. Installed mesh counts/fingerprints establish equal geometry without inventing a separately measured returned-byte counter. Installed logical CPU sampled maximum is151,165,728bytes in both arms; GPU backing46,333,952 and terrain backing4,849,664bytes match. Process working-set/private checkpoints vary; none of these are continuous peaks or total driver VRAM.

Keep Groundwork #211 and WYU #42 open. The bounded reproduction has not reproduced the long episode. If it recurs, capture the new stage evidence and appropriately scoped GC/scheduling/context-switch evidence before choosing a correction. No blind scheduler, lock, GC or polling-policy change is justified by the present data. New packages, installed qualification, full release/display gates and any default activation remain separate decisions. No merges are authorized by this investigation.

## Integration checkpoint

Other work advanced the targets to Groundwork master `915cdde64c62f0c9349320851f7fece8c27ee853` and WYU master `55f7991941e621fd357674f77890246aa4f64ab2`. The unpublished diagnosis commits were rebased onto those targets without conflicts. Existing fixed-Orbit implementation and package pins are retained as master changes, not developed by this work. Both PR diffs remain limited to diagnostics, regression tests and evidence. The frozen0f/6064 native diagnostic bytes are unchanged and are not relabelled as the newer runtime. Affected build/test applicability is reassessed on the integrated heads; CI and final reviews are recorded on the PRs. No PR merge, production/default activation or new installed qualification is authorized.

Integrated validation: the17 portable engine cases passed again after rebasing onto915cdde. WYU Release build against its unchanged master pin0.1.0-dev.47511523128.1 passed with0warnings/errors after independently verifying all11packages/manifest/license/archive record from the successful master producer and restoring through a fresh, mapped cache. An initial missing-local-feed restore failure is retained; no locks or pins were weakened. Final PR CI remains separately required.

[Consumer report and exact diagnostic evidence](https://github.com/DaveBeusing/wyu/blob/9d096e65def290543506a6819651f61a85b3238b/docs/qualification/r09-latency-2026-12-05.md).


## Detailed preparation candidate · 6 December 2026

The next bounded diagnostic preserves the original v1 readiness schema and adds a separate preparation snapshot on the same optional probe. It separates layout, native allocation query, resource creation, Map, packing/attribute validation and Unmap, retaining intervening budget/accounting/dispatch gaps. The default null probe takes no diagnostic timestamps. Empty geometry explicitly records that no native allocation/mapping took place. Single-attempt snapshots retain generation/epoch identity, finite ordering, zero warmed managed allocation and the original ready-before-service-completion race.

WYU emits the additional `WYU R09 PREPARATION v2` record only with `WYU_R09_PREPARATION_TRACE=1` plus `WYU_R09_UPLOAD_LATENCY_TRACE=1`. Missing engine support rejects the detailed request; the existing package pin and v1 diagnostic path are unchanged. The separate strict decoder correlates all three paths with original identity, QPC and observed-ready evidence, conserving native-preparation and total elapsed intervals. It does not replace either 50-ms endpoint.

Source inspection finds one allocation query, resource creation, Map, packing pass and Unmap; there is no separate terrain staging-copy submission or copy-fence wait in this endpoint. Layout arithmetic repeats per mesh, while an optional single-axis attribute scan is included in packing time. No stage measurement yet attributes the historical long episodes. Pooling, suballocation, scheduling/GC policy and polling changes are not presented as fixes: they require evidence and must preserve two-buffer/64-MiB, COM-identity, Direct/Sunlit, recovery and fence-retirement contracts.

The same recovery candidate supplies a lease-bound solid-core prerequisite and an explicit smaller-radius renderer admission, documented in [fixed Orbit preview](../architecture/fixed-orbit-preview.md). Those are correctness capabilities, not R09 performance improvements or installed C acceptance. Final native observations and exact source identities are recorded below when available.


### Native diagnostic result

The accepted workstation (Ultra9 285HX / NVIDIA RTX PRO5000 Blackwell Laptop, driver32.0.15.9653) ran ten targeted WARP/NVIDIA correctness cases successfully: cavity/rebase, revision/retirement and mixed Direct/Sunlit exact-identity retention. No failed or skipped cases. The exclusive slot was12:00–12:20UTC and was released early after collection; no owned application/test process remained.

The detailed Stock/Natural/AtHandoff/Retry pair completed12:04:37.1452149–12:05:58.2656048UTC on6December2026. Runtime source is engine `c888cb524b6d5a586e6b2ae4edd5d7b78d8e243d` (base `0beac514c1705d344b9464252fe051eaba4c2a42`) and WYU `68375fe344a1b5276a7465d189f2145bac76c523`. Five engine DLLs were explicitly source-overridden in a separate payload atop accepted package47532206000.1. Every actual payload file is hashed. This is an unqualified source-overlay build, not a new immutable package, installer or installed reference. Frozen full collector SHA256 is `E54EB3E0D1DEAA276C4AE2B2B8A3328DFB2EA798C69F1325B0C6CADE332FB57E`; v1 and detailed helpers are separately bound. Compiler SDK10.0.404 differs from the earlier installed campaign; no old binary identity is reused.

Twelve credited flights (two warmups, ten measured) retain36 detailed observations,144 original numeric checks with zero violations,2,304 equal brick pairs and288 equal mesh pairs including warmups. All credited flights exit0, land, pass full strict parsing and finish with zero native children and settled Retry terrain/readers/generations. There were13 physical native flights: the initial otherwise-clean flight failed the full collector's unsupported-detail parser and remains uncredited. A second attempt failed before launch because the custom harness omitted its new switch variable. Both failures remain in the ledger and archive; the corrected run starts in a fresh directory. Full protocol regression now validates details before admitting the new record family; no raw records are filtered and default/v1-only parsing still rejects it.

Each cell below is the maximum of five measured flights, equal to nearest-rank p95/p99 in this N5 sample; component maxima are not additive. Times are elapsed milliseconds, not thread CPU or GPU execution.

| Arm/path | Original release→observed-ready | Native prepare | Resource create | Map | Pack |
| --- | ---: | ---: | ---: | ---: | ---: |
| FullSignScan Movement | 8.4452 | 1.6764 | 0.5882 | 0.7105 | 0.6169 |
| FullSignScan FirstEdit | 8.5323 | 1.3856 | 0.6305 | 0.2603 | 0.4937 |
| FullSignScan Recovery | 8.9683 | 2.1899 | 1.2378 | 0.2889 | 0.6158 |
| ConservativeProof Movement | 9.1193 | 1.3239 | 0.5674 | 0.2953 | 0.4735 |
| ConservativeProof FirstEdit | 8.8627 | 1.1259 | 0.6136 | 0.2354 | 0.3842 |
| ConservativeProof Recovery | 8.9954 | 2.2482 | 1.3327 | 0.3819 | 0.6221 |

Across all36 observations including warmups, original max9.1193ms, native-prepare max3.5921ms, resource-create max2.6699ms, allocation-query max0.0809ms, Map max0.7105ms, Pack max0.6513ms and Unmap max0.0116ms. Observation lag max7.8324ms and wake max0.0835ms. Process-wide GC-pause/collection checkpoint deltas are zero in these windows. These finite samples neither attribute nor disprove the historical stalls. No historical long episode recurred, so134.6177/72.4709ms remain unresolved and no structural allocator/scheduler/polling correction is established. R09 and installed reference remain CHANGES REQUIRED/BLOCKED; #226 runtime remains NO-GO.

[Raw evidence, failed attempts, exact payload/collector provenance and independent arithmetic inputs](https://github.com/DaveBeusing/wyu/tree/tasks/issue-42-performance-recovery/docs/qualification/r09-preparation-2026-12-06). The full earlier R09/installer/B evidence is reused unchanged.
