# E1 scalable GPU experiment proposal

**Owner approved isolated implementation on 15 December 2026.**
Refs [#226](https://github.com/DaveBeusing/Groundwork/issues/226),
[#210](https://github.com/DaveBeusing/Groundwork/issues/210) and
[WYU #121](https://github.com/DaveBeusing/wyu/issues/121).
Prepared against Groundwork `5bf6d0795bbfc5663992118036b1995e9ed1c6da`
and WYU `df73fdca00d403178ee90dd609c31884f7ccd5b3` (both default/target `master`).

## Recorded admission decision

The Owner explicitly approved extending only the isolated Tier E admission in
[ADR-0012](../adr/ADR-0012-gpu-driven-planetary-terrain.md) from E0's 96 slots
to the following bounded E1 profile. Approval permits test-only implementation;
execution additionally requires reviewed exact source, required CI, recorded
device/driver and a coordinated exclusive hardware window. Publishing this
proposal does not approve it. E0 remains unchanged and usable.

The hypothesis is that persistent grouped scene metadata and multi-group stable
compaction can amortize dispatch/submission costs at larger matched workloads.
E0 found no total GPU crossover through 96 slots; another small-fixture campaign
is not justified. The execution checkpoint below applies only to its frozen synthetic strata; no shipping capacity or activation follows.

Proposed implementation ownership is limited to
`tests/Groundwork.Rendering.D3D12.Tests/NativeSceneE1Tests.cs` (including embedded
shaders), the existing E0 shared test-host partials only where necessary for
bounded custody reuse, and explicit E1 test selection in `windows-ci.yml`.
Before implementation, identify any shared-host edits in the exact reviewed diff.
No shipping source, normal-frame hook, consumer pin, new project, allocator,
resource owner, queue, fence authority or installer is admitted. Stop for another
scope decision if isolation cannot be maintained within those files.

## Matched workload matrix

Terrain candidates are 96 (transition control), 1,536 and 24,576 leaf groups.
Use the same immutable geometry, transforms, materials, revision and camera in
every arm of a stratum. Declare geometry complexity before measurement: one
low-geometry control and one nondegenerate shared-patch workload, with exact
vertex/index counts and hashes. Repeating E0 triangles alone cannot establish
planetary scalability. Keep the image target fixed at 256 x 256 for this isolated
experiment; no installed 1080p or physical-display claim follows.

Use 1, 16 and 64 compatibility batches as separate strata where the slot count
permits; keys fix PSO, material bindings, topology and vertex/index views. Shared
geometry stays shared, never expand one buffer per instance. Declare all-visible,
approximately half-visible and strongly rejected camera states before the run.
CPU and GPU use identical conservative frustum/horizon inputs; hierarchy parents
may reject only when every covered leaf is conservatively rejected. Uncertain,
nonfinite or stale revision/opacity proofs fail open. No occlusion-query/Hi-Z,
adaptive geometry, meshlet or mesh-shader scope is implied.

An optional prop-shaped stratum uses at most 24,576 placements in the same 64
model/material/LOD compatibility batches, sharing immutable geometry. It tests
shared primitives only and does not implement WP16/#214 runtime. Larger 100k/1M
vegetation workloads are deferred and need another approved capacity profile.
Workloads that exceed any reservation are rejected before allocation/dispatch.

| Arm | Work performed in the measured interval |
| --- | --- |
| A | Optimized CPU hierarchy/leaf visibility, stable batch compaction and instanced direct draws; reuse existing selected group counts. |
| B | GPU hierarchy/leaf visibility and compaction plus the same CPU preparation/direct draws as A; diagnostic compute overhead control. No synchronous readback to drive drawing. |
| C | GPU visibility, multi-group compaction, separate argument selection and bounded ExecuteIndirect per compatibility batch. |
| D | Same GPU visibility/compaction, fusing final reference scatter and current argument selection; same ExecuteIndirect coverage as C. |

B intentionally retains CPU visibility and is not evidence that GPU culling
replaces CPU preparation. Compare A/C/D end-to-end only with identical ordinary
visible outputs, batch order, geometry, material and quality. Include an optional
CPU-generated-indirect control within the same schedule budget when needed to
attribute indirect overhead. Do not compare unlike geometry or sum quantiles.

C/D maintain an initialized complete *unculled* GPU fallback, rebuilt only for
accepted scene changes; they need not repeat CPU visibility each frame. Freeze
and validate the CPU oracle outside their timing window; report that validation
cost separately. Any required per-frame fallback preparation remains inside the
measured endpoint. On overflow/saturation select complete current fallback and
matching counts on the GPU in the same submission. Fault/fallback samples are
separate correctness strata; their extra draw work cannot support a speedup.

## Finite admission and custody

These are approved experimental ceilings, not shipping budgets. Admission uses
checked arithmetic and actual D3D12 allocation information, including alignment,
all current/old/retiring allocations and descriptor heaps; logical payload sizes
alone never admit a workload. Retain the existing two-generation limit, deny a
third until retirement, and retain all children on unknown execution/failed signal.

| Item | Approved E1 ceiling (E0 baseline where changed) |
| --- | --- |
| Live slots / geometry references / transforms | 24,576 each (96); one world/epoch/publication at a time |
| Coarse hierarchy | 96 nodes, each covering up to 256 contiguous leaves; fixed conservative hierarchy, no adaptive selection |
| Compatibility batches / candidate commands | 64 / 24,576; complete bounded fallback reserved for all candidates |
| Changed ranges | 256 coalesced ranges/publication; reject optional delta or perform precharged full resync on incompatible acknowledged base |
| Metadata per generation | 8 MiB (2 MiB), including explicit serialized transforms, geometry/material tables and hierarchy |
| Total native allocations | 64 MiB (8 MiB), including metadata, geometry, upload/staging, outputs, readbacks, attachments, queries, heaps and retiring overlap |
| Geometry backing | At most 16 MiB across current/retiring geometry inside the 64 MiB total; no relaxation of the existing two-slot/64 MiB product backing contract |
| CPU staging/scratch | 32 MiB (8 MiB), including oracle, both generations, image comparison, fixed sample rows and buffered evidence |
| Descriptors | 64 total, unchanged; no per-slot descriptors |
| Compute work | At most 256 threads/group, 192 groups/dispatch, five dispatches/submission and 960 dispatched groups/submission; validate actual per-stage dimensions |
| Submission work | At most 64 direct draw calls or 64 ExecuteIndirect calls; at most 24,576 executed indexed commands and 24,576 drawn instances in an ordinary submission; reject geometry exceeding 8,388,608 submitted triangles including fallback |
| Native submissions | 512 per admitted run, including primes, replacements, edge controls, faults and warmups; no hidden retry budget |
| Time | 9-minute work admission cutoff, 10-minute host including bounded cleanup; one exclusive window at most 20 minutes, unchanged |
| Evidence | 1 MiB buffered within CPU quota; 16 MiB raw local output, unchanged; stop before exceeding either |

For 24,576 slots, design-revision-1 payloads are: scene 1,572,864 B,
bounds 786,432 B, geometry table 1,572,864 B, and proposed explicit 3x4 float
transforms 1,179,648 B. Add header 32 B, 96 hierarchy records (6,144 B) and
64 material records reserved at 256 B (16,384 B): **5,134,368 B/generation**.
The transform/material reservation is an E1 test layout requiring review, not a
new installed ABI. Two generations consume 10,268,736 B logical metadata;
upload mirrors, current and retiring output/fallback streams, canaries and
alignment are additional charges. An 8-byte visible reference stream costs
196,608 B, a full 20-byte command stream 491,520 B, and 64 status records 1,024 B.
Count both fallback and compact/final storage separately. Prefix scratch and
hierarchy flags must fit a reserved 256 KiB; material/PSO setup and unknown
driver-private memory are separately disclosed. These calculations are a
feasibility bound; actual allocation totals must pass before construction.

Retain persistent scene IDs/generations and acknowledged revision-driven changed
ranges. Camera-only motion uploads no persistent scene bytes. Stale publication,
generation and proof tests use existing epoch/fence/recovery rules. Readback is
post-retirement validation only. Quarantine is not cleared by host timeout.

## Scalable implementation hypothesis

Use existing graphics-queue custody and cs_5_1-compatible group primitives.
First cull coarse nodes; then process up to 192 leaf groups of 128 lanes with
uniform barriers and zero inactive contributions. Scan bounded group totals
with a 256-lane stage, respecting contiguous batch boundaries, then scatter
stable references with batch-local ranks. C builds/selects arguments separately;
D fuses that work with final scatter, avoiding cross-group dependencies within
a dispatch. Separate stages have explicit UAV ordering and state transitions.
All argument/count resources become INDIRECT_ARGUMENT before consumption.
No single-group scan may pretend to process the entire 24,576-leaf scene.

## Small decision runs and evidence

First run targeted CPU admission/scan/oracle cases, then reviewed WARP correctness
and one bounded supported-device correctness slice. Cover empty/all rejected,
capacity, capacity+1, UINT_MAX, independent batch overflow, non-power-of-two
tails, group/batch boundaries, stale revisions, changed-range acknowledgement,
replacement, failed signal and existing confirmed-removal/fresh-epoch recovery.
Reuse unchanged E0 lifetime evidence only for unchanged guarantees; the larger
allocations and cross-group synchronization require their own relevant checks.

Each exploratory physical run admits exactly one count/batch/geometry/visibility
stratum, balanced A/B/C/D order: 4 warmups per arm, 8 blocks of 8 samples/arm
(256 measured), 8 A drift brackets, up to 32 correctness/fault submissions and
at most 16 primes/replacements: at most **328 submissions**. Optional CPU-indirect
control adds 4 warmups +64 measured =68, at most **396**, still below 512.
Do not silently expand this to the Cartesian matrix. Start with 96 and 24,576
matched strata; use 1,536 or a batch/geometry stratum only to distinguish a
concrete remaining hypothesis. A further run needs its own coordinated window.

Record exact source/binary/device/driver/settings, workload/quality hashes,
schedule, failed attempts, changed/uploaded bytes, actual allocation inventory,
fallback reasons and owned-process cleanup. Separate CPU validation/setup,
preparation, recording/Close, submit/signal, retirement and diagnostic readback.
GPU timestamps delimit hierarchy, local scan, group-prefix, scatter/arguments,
ordering/transitions, draw work and enclosing workload; separately disclose
timestamp/instrumentation cost. Never subtract a guessed barrier duration.

Report paired block differences and uncertainty for the directly measured CPU
preparation-to-submit and enclosing GPU endpoints independently. A credible
scoped crossover requires the same arm beating A at matched geometry/quality
without losing coverage, and a neighboring count/control to bound the transition;
otherwise report no demonstrated crossover. Sixty-four samples/arm do not
qualify p99. Any claimed runtime winner subsequently needs the unchanged
ADR-0011/0012 installed five-pair 2,000-frame protocol and all existing gates.

## Delivery and remaining milestones

The Owner approved this exact bounded profile after its independent contract/code
and security reviews and required CI on proposal snapshot 96b79db. V2 isolated
implementation is admitted; native execution still needs reviewed implementation,
successful required CI and a coordinated window. Live-path admission and numerical
product limits remain unchanged. E1 result disposition may be GO, NO-GO or inconclusive; default
selection always retains the fastest qualified predecessor.

M01 still needs causal R09 recovery/full-phase timing and the existing physical
display, equal-quality/PBR, destruction, forced-rebase, residency/lifetime and
protected-work gates. Reuse WYU #158/#160 exact installed evidence and #173
bounded timing receipts. M02/WP16 keeps CPU p99 <=0.50 ms, GPU p95/p99 <=2/3 ms,
all existing memory/upload/draw/lifetime limits, and independent #214 admission.
M03 #227/#218 remains conditional on its qualified fixed reference, predecessor
decisions and measured need. A future documented meshlet NO-GO does not block
adaptive work when the other prerequisites pass. This isolated E1 proposal does
not start meshoptimizer, mesh-shader or adaptive runtime implementation.


## First execution checkpoint — 15 December 2026

**PASSED, isolated experimental scope.** Runtime/test snapshot
`819ddc007f60c4324ad77bf9e75edfdb2738ee67`, tree
`c3551c649d77b8c0ea722511bdeacaa69572ea29`, includes target master `36aea305`.
E1 source SHA256 `74A909F0B4969D7F6A06D93687CB9C24BF1E04FE686F16147FF55B912823D6EF`;
test DLL `6BB4CECE42AA5C89CB70E3B335B96E72CD919041420A92234F07CB164F5C0452`.
The immutable local handoff binds three sources and four original/retained DLLs:
SHA256 `59B165802F85815223A592795F63DD660283E43581FAE6CAA95AE81761DAD5D7`.
Raw receipts remain private in `artifacts/instanced-e1-native-819ddc0` in the
workspace; hashes identify retained evidence, not publicly downloadable assets.

Separate independent code and security/custody reviews passed the implementation
and its reconciled target. Release build passed with zero warnings/errors; the
CPU contract, including all embedded shader compilations, passed 1/1 without
skips. The earlier build's one MSTest assertion-analyzer failure is retained;
the corrected assertion keeps its original monotonicity check. Required
[CI 49423339372](https://github.com/DaveBeusing/Groundwork/actions/runs/49423339372)
passed actual merge `ecb4977ea5e03313d2d3acac913132a114cb6a75`, whose tree equals
the measured head. No E1 native dispatch ran inside that first CI.

Both peer workstreams confirmed the exclusive 23:55–00:05 UTC window spanning
14/15 December (00:55–01:05 Berlin on 15 December). Actual owned receipts:
WARP 23:58:26–23:58:38 UTC, physical 96 23:59:52–00:00:07, physical 24,576
00:00:34–00:00:48. All three completed with exit zero, one exact passed method,
no skips, verified owned-Job cleanup and empty accounting. WARP has 32 rows/37
submissions; each physical run has 304 rows/309 submissions, including all
warmups, drift brackets, adverse/empty/replacement controls and five publication/
proof submissions. The window was released early at 00:01 UTC. Individual native
testhost PID attribution remains unobserved by the outer receipt; Job settlement
covers descendants without asserting that missing attribution.

Hardware was NVIDIA RTX PRO 5000 Blackwell Generation Laptop GPU, driver
`32.0.15.9653`; WARP `10.0.26100.9711`. Host reports .NET 10.0.15, Windows
`10.0.26300`, 24 logical CPUs, affinity mask 16777215 and Normal priority.
The peers excluded their GPU/intensive-build work; global CPU/background load
was not established or excluded. No reference-system or causal timing claim.

Each stratum uses the same shared patch (16 vertices/54 indices), 16 material
batches, half-visible camera and 256x256 RGBA8/D32 target across A/B/C/D. Exact
reference/count, color/depth hash, visible material-interior, complete fallback,
nonfinite/stale proof, empty and revision-range controls pass. Do not pool these
results with E0's different geometry, batch count or timestamp envelope.

Measured medians in microseconds, **64 samples/arm, eight blocks of eight**:

| Slots | Arm | CPU preparation | CPU recording | CPU preparation-to-submit | GPU G0..G7 | GPU draw G6..G7 |
| ---: | :---: | ---: | ---: | ---: | ---: | ---: |
| 96 | A | 3.90 | 324.40 | 491.35 | 37.136 | 31.136 |
| 96 | B | 3.60 | 450.55 | 628.80 | 149.344 | 47.648 |
| 96 | C | 1.10 | 461.70 | 644.70 | 152.960 | 51.200 |
| 96 | D | 1.00 | 449.65 | 638.05 | 142.672 | 49.136 |
| 24,576 | A | 517.10 | 318.15 | 1,000.45 | 185.904 | 179.840 |
| 24,576 | B | 461.25 | 446.80 | 1,087.95 | 435.408 | 191.648 |
| 24,576 | C | 1.70 | 493.20 | 691.70 | 440.640 | 196.800 |
| 24,576 | D | 1.70 | 504.70 | 716.90 | 431.120 | 197.056 |

Enclosing endpoints are directly measured; **do not sum table quantiles**. C/D
retain the independent CPU oracle outside their preparation interval, and all
arms retain instrumentation/retirement/readback. These are not whole-frame or
ordinary throughput measurements. At 24,576, C/D GPU initialization medians are
155.488/155.712 us (A 0.800), including diagnostic stream initialization. C/D
hierarchy/local-scan/prefix/scatter spans are respectively
14.400/26.960/18.128/14.448 and 14.400/27.056/18.208/15.904 us, each including
ordering. C's argument dispatch plus ordering is 14.560 us; D's 2.592 us interval
contains only postfused transitions. Those last intervals are unlike work, not
an isolated kernel saving or separately measured barrier cost.

All eight paired CPU block differences favor A at 96 and C/D at 24,576. The
first large CPU block is heavily disturbed: A drift bracket 9,931.5 us and
measured maxima A 10,341.8/B 24,818.7 us. **All samples remain included.** Paired
C/D CPU differences versus A span -8,373.95..-154.05 / -8,009.95..-249.70 us;
all enclosing-GPU block differences are slower than A. An independent raw-data
audit recomputed both enclosing endpoints and their block differences, and verified every row plus
all 297 receipt-listed files per run, with zero missing/hash-mismatched files.

**Disposition:** observed CPU endpoint direction changes between the two tested
counts; no exact crossover threshold is located. **No sampled enclosing-GPU
break-even or overall/runtime winner is demonstrated.** The 1,536 stratum,
other batch counts, all/strong views, triangle control and prop-shaped workload
were not run. No extra campaign follows without a concrete decision hypothesis.
The scalable correctness capability is retained; p99/installed qualification and live/default selection remain
**BLOCKED** by existing gates. M01, WP16/#214 and M03 admission are unchanged.

Maximum measured precharge was 23,461,888 native bytes and 21,199,136 CPU bytes
(including 5,712,096 mapped-upload bytes), below approved ceilings. This is
aligned allocation/staging accounting, not driver-private physical residency.
Each run retained 99 warnings: seven id1328 (buffer initial state ignored) and
92 id1418 (zero-instance draws in adverse controls). The bounded pre-settle
reader enumerated 99/99 with no truncation/read failure/queue change; final
detail storage has 64 entries and 35 explicitly omitted, with matching totals.
Errors, corruption, discarded native messages and live children were zero.
No warning suppression, counter subtraction or qualification waiver was used.

Physical TRX SHA256: 96
`91872156473DA14435AEB84F6C1EE2D60EC8017D883A7F3258BE98EB7D4C55B8`;
24,576 `E5B39D063C36DB931F5F6F8ABE4F18051B50A178F20937AAC0D62B02989CBE89`.
Native evidence remains bound to 819ddc0, not a newer package/binary. Subsequent
documentation/target reconciliations require relevant applicability/CI checks,
not an automatic replay of unchanged experimental guarantees.


## Output resource reuse hypothesis — 15 December 2026

The first 24,576-slot run measured 155.488/155.712 us of C/D GPU initialization,
including full diagnostic poisoning copies on every sample. The next bounded
E1 hypothesis reuses those same output allocations: poison once during the
existing initial publication and independently before each GPU warmup, adverse,
empty and replacement control. Measured/drift rows perform only the existing
required state transitions. Guards remain initialized and are read back on every
GPU row; all consumed references, arguments, counts and scratch are still written
by the unchanged shaders. Missing initialization rejects reuse. This removes no
oracle, image/material proof, overflow control, fence or debug assertion. All
inter-dispatch UAV ordering and transitions required by actual uses remain; only
transitions associated with omitted diagnostic copies are eliminated.

No additional resource, descriptor, submission or thread budget is admitted.
The original schedule, workload candidates, same-frame fallback and sole owner
remain. Raw rows record actual initialized output bytes; measured rows require
zero and all independent GPU controls require positive poisoning bytes. The
dataset is explicitly `output-reuse-v2`, not pooled with the original fixture.
Actual measured results are pending reviewed exact source, required CI and a new
coordinated window. The existing E1 profile is the admission boundary; no live
renderer, WP16/#214 or production/default permission follows.

### Output-reuse-v2 bounded result

**PASSED** for isolated correctness. **NO-GO** for an enclosing-GPU winner or production selection. The unchanged native profile admitted exactly one WARP and one hardware24,576-slot/16-batch/patch/all invocation on reviewed source `e163b1dc8ee547686c62806f65121c09b3bb2683`, base `47f5a668df8dc03775bc1b71fdbbd36144f87780`. Required CI [49511522296](https://github.com/DaveBeusing/Groundwork/actions/runs/49511522296) passed tested merge `c0d58320790a5b82f1afb0f2a0f7c28296a39462`. Code/security source reviews and an independent raw-evidence audit passed. Both peer teams confirmed10:10–10:20UTC on15December; both jobs settled by10:12:04, exit0, no timeout, cleanup and empty job verified. No further GPU runs followed.

WARP retained32rows/37submissions; hardware304rows/309submissions,64 measured rows per arm and eight per paired block. Every measured GPU row initialized zero output bytes; all independent GPU controls retained297,664-byte poison copies. This removes57,151,488 bytes of measured diagnostic copies across192GPU rows. All reference/argument/count/guard/image/material, fault, empty and replacement controls passed. Native/CPU precharge remained23,461,888/21,199,136 bytes. Each log retained99warnings (1328×7,1418×92), fully enumerated with zero errors, corruption, discards or live children.

| Direct instrumented median, µs | A CPU/indexed | C persistent | D fused |
|---|---:|---:|---:|
|CPU preparation→submission|765.10|437.55|460.70|
|GPU enclosing G0→G7|334.160|443.424|433.472|
|GPU initialization G0→G1|2.880|4.768|4.768|

All eight paired C/D CPU block differences favor those arms, while every enclosing-GPU block remains slower than A. Disturbed first-block CPU samples are included: measured maxima A13,945.3/B14,213.9/C1,016.9/D1,119.1µs. Historical C/D initialization155.488/155.712µs is descriptive only: draw intervals and other endpoints changed between runs, so no total GPU improvement is attributed across datasets. No p99, display, installed or runtime/default qualification follows. Global background activity was not excluded; peers avoided intensive builds/benchmarks, with unchanged observed Balanced power scheme.

[Summary](../validation/e1-output-reuse-20261215.json) and [complete raw receipts/TRX/runner/handoff archive](../validation/e1-output-reuse-20261215.zip) retain the separate `output-reuse-v2` dataset. Hardware TRX SHA256 `F8A0DACF977AB535903CB47DB26FA9C01CE57674701E730CC07C2567E4A096F4`; handoff `59305FA492F39D8F4D5FCDEB2F1206BAE3B887D430922FE9EA687DDC9C23BEFA`; runner `F014A31310D66FBBCB08994395E1DFD5EB3C249D10667963C9B67CC4E7DC1696`. Native evidence remains bound to e163b1d and its original binaries. Subsequent cloud-master reconciliation is a source/CI integration check, not a relabelling or replay of that native evidence. Live activation and #214/#226 qualification remain unchanged.