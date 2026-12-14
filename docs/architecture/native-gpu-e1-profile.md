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
is not justified. No E1 result, speedup or capacity admission is claimed here.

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
