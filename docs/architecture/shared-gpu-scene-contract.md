# Shared GPU scene, visibility and geometry contract

Design revision 1, 6 December 2026. Refs #210, #214, #226, #227, #218;
WYU #114, #121, #115. Extends the design in ADR-0008, ADR-0010 and
[ADR-0012](../adr/ADR-0012-gpu-driven-planetary-terrain.md).

## Scope and admission

This is a common target contract and executable specification, not an installed
GPU Scene, a new render owner or an activated rendering path. The approved
portable declaration/validation extension below does not admit native execution.
The offline conformance fixture beside this document validates
invariants without importing production code. It establishes no GPU correctness,
timing or installed acceptance evidence. Runtime work remains gated by #226;
prop runtime work retains #214. Meshlet construction and adaptive selection retain
#227/#218 start conditions. The approved portable scope extends declarations and
their pure validator; native owner, shader and package qualification are unchanged.

Audited remote default and target branches are master in both repositories:
Groundwork 5a20da3999bf7ca90e5122f489187f0e31f7f493;
WYU a3000b061dacfb2730f7e9f727412a923880f3e6.
PR #289 is merged at that Groundwork head. Its common-design direction is retained.
Its wording does not waive implementation gates. PR #285 owns ongoing WP16 changes
to GpuProps, PropCellAdmission and the workflow; do not duplicate them. PR #201
contains historical native markers already integrated through #208.

## Common identity and publication

Use two distinct identities. Canonical identity is a CPU-owned world/recipe and
object key: terrain uses representation + cube face + level + x/y; props and
vegetation retain their placement identity. A GPU slot is an ephemeral
(slot:uint32, generation:uint32) pair, both nonzero, scoped to a renderer epoch.
Zero is null. Generation must never wrap into a live identity: exhaust the slot
on UINT32_MAX and allocate a different reserved slot, or drain/rebuild in a new
epoch through existing recovery. No address, camera-relative coordinate, array
ordering or packed byte offset is a canonical identity.

A publication key contains world identity, renderer epoch, publication revision,
terrain/edit revision, geometry generation and material binding revision.
CPU completions must match their target key before installation and again at the
owner frame cut. A superseded result cannot become current because its bytes or
bounds happen to match. Independent material slots may compose a new immutable
binding set only under ADR-0010's target-local completion checks.

Retain one immutable CPU snapshot per admitted frame. A bounded list of changed
slot intervals is a delta from an exact acknowledged base revision, never an
instruction to scan the entire scene each frame. Sort, deduplicate and coalesce
adjacent intervals; validate first/count against capacity by subtraction before
forming an end. Charge range storage and staging before publication. A missing
base, overflow or device recovery requires a bounded full resynchronization
against reserved capacity, or retention of an authorized predecessor/CPU route.
Never silently drop changed ranges. Invalidate affected visibility/opacity/history
before edited geometry can be selected. Out-of-order completion cannot resurrect
an invalidated generation.

## Approved isolated E0 exception on 12 December 2026

The Owner adopted the [ADR-0012 isolated experimental amendment](adr-0012-isolated-experiment-amendment.md) and [E0 profile](native-gpu-e0-profile.md). E0 alone permits bounded native #226 development in the dedicated qualification target before fixed-reference qualification. This supersedes historical native BLOCKED/start wording solely for tier E. The existing permission table continues to govern shipping paths, live preview, #214, meshlets, adaptive LOD and production/default activation. Actual dispatch requires reviewed implementation, recorded device/driver and a coordinated hardware window. The proposed persistent ABI remains subject to experimental validation and does not become an installed ABI through this decision.

## Proposed GPU ABI and geometry addressing

All fields below are design revision 1, little-endian 32-bit words. GPU layout is
explicit and packed by a future serializer; managed struct layout is not an ABI.
Do not place canonical doubles, native pointers, fence values, gameplay state or
unbounded child arrays in scene records. The CPU sidecar maps stable keys to slots.

| Buffer / record | Words and stride | Meaning |
| --- | --- | --- |
| Scene header | 8 uints, 32 B | ABI version, epoch low/high, publication low/high, slot capacity, live count, reserved zero |
| Scene entry | 16 uints, 64 B | slot, generation; geometry slot/generation; material slot/generation; parent slot/generation; hierarchy slot/generation; transform index; bounds index; terrain revision low/high; flags; reserved zero |
| Bounds entry | 8 float32, 32 B | persistent conservative local-space sphere xyz/r and AABB half-extents xyz plus reserved zero; transform index resolves the canonical placement |
| Geometry entry | 16 uints, 64 B | backing slot/generation; vertex byte offset/length/stride; index byte offset/length/stride; first index; index count; signed base vertex (int32 bits); vertex count; topology; compatibility batch key; optional meshlet metadata slot/generation |
| Hierarchy entry | 16 uints, 64 B | cube face, level, x, y; parent slot/generation; four child slot/generation pairs; geometric error float32 bits; seam/coverage flags |
| Visible instance | 2 uints, 8 B | scene slot/generation; transform and geometry resolved from this frame's scene |
| Indexed arguments | 5 words, 20 B | D3D12 DrawIndexed: index count, instance count, start index, signed base vertex, start instance |
| Batch status | 4 uints, 16 B | bounded count, overflow bit, publication tag, diagnostic reason |

Hierarchy identity and geometry ranges are independent: repacking or replacing
a meshlet sidecar never renumbers terrain nodes or instances. A root parent and
absent children/meshlets use the complete null pair (0,0). Mixed zero pairs are
invalid. Non-hierarchical props use null hierarchy. Validate parent generations,
acyclic ancestry, unique four-child quadrants and depth/capacity caps on the CPU
before publication. Children need not be resident merely because their IDs exist.

Geometry is an adapter to existing GpuMeshGeometry storage, not a second store.
That implementation uses per-mesh vertex views and a whole-allocation index view:
FirstIndex = indexByteOffset / indexStride. Index stride is 2 or 4; offset and
length must align, count must fit, and the vertex/index ranges must fit their
actual allocations with checked arithmetic. FirstIndex is relative to the bound
index view; BaseVertex is signed and relative to the bound vertex view. Validate
referenced vertex indices during geometry preparation. Do not infer a global
vertex offset or merge incompatible formats/strides.

A compatibility batch fixes PSO, topology, VBV/IBV, index format, vertex layout,
root bindings and material binding policy. Initial indexed arguments change only
the five draw words. Changing vertex views requires separate compatible batches
or a separately reviewed command signature that explicitly encodes VBV changes.
A visible-list shader mapping is likewise a future explicit shader contract;
StartInstance is not permission to change current shaders silently. Bound batches
and signatures; never hide an unbounded batch explosion in a generic abstraction.

Shared material references resolve one immutable frame-latched palette and exact
descriptor generations. Geometry entries carry no texture heap ownership.
Meshlet metadata is an optional generation-aware sidecar with checked descriptor,
vertex-remap and triangle ranges, conservative per-cluster bounds, winding and
sidedness. Indexed geometry remains available for fallback. meshoptimizer version,
recipe and cap tuple form build identity; construction is deferred under #227.
Optional mesh shader capability does not alter canonical IDs or indexed storage.

## Conservative visibility and path selection

Persistent bounds remain local to revision-stable geometry. Canonical placement and a high/low or equivalent checked transform sidecar preserve precision. A future visibility dispatch derives transient camera-relative bounds from that sidecar and one frame camera/origin constant. Camera-only motion updates frame constants, never per-instance scene/bounds uploads; rebase changes frame transforms or invalidates derived caches without changing canonical identity. Budget the sidecar and any transient bounds explicitly. Overflow or unsafe conversion fails open.

The CPU oracle uses canonical doubles and checked camera-relative conversion.
Float GPU bounds must enclose the CPU geometry after conversion, including
rounding, displacement, relief and seam geometry. Invalid/nonfinite bounds,
unsafe conversion, camera cuts, rebase or stale revision fail open to visibility.
Malformed geometry is not drawn; select an authorized ready representation or
existing recovery instead of treating invalid ranges as valid fallback geometry.

Frustum rejection requires a conservative separating plane. Planet horizon
rejection additionally requires a trusted opaque-volume proof matching the
current world, terrain/edit revision, transform and material opacity policy.
The proof sidecar must carry the authoritative center and conservative inner opaque-core radius with units, transform and revision validity. This occluder radius is distinct from the outer visual/group bound; never substitute a mesh maximum radius or nominal planet radius. Nominal radius and geometric closure alone are insufficient. Destructive openings
invalidate the proof before visibility selection; uncertainty disables rejection.
Keep the existing OrbitalHorizon CPU reference. Optional Hi-Z requires conservative
depth for the matching view/revision, depth convention and bounds; stale history,
disocclusion, missing coverage or camera cuts disable rejection. No Hi-Z default.

Path selection is the intersection of supported capabilities, a qualified
hardware/workload/quality profile, measured break-even and ready bounded resources.
No profile or missing compute/UAV/indirect support selects CPU indexed.
Compare CPU visibility + direct, compute visibility + direct experimental control,
and compute visibility + indirect separately. A compute-only control may use a
delayed offline diagnostic result or deliberately retain conservative CPU coverage;
it must not add synchronous per-frame readback to a production path. Account for
extra conservative work when interpreting that control; it is not automatically
an equal-workload submission comparison. GPU timestamp attribution separates
visibility, compaction, barriers and graphics. Do not claim isolated compute
benefit from the combined indirect result.

Choose only at the existing authorized owner boundary, with compatible epoch,
view, resources and revisions; use qualified bounded dwell/hysteresis. Preserve
the fastest qualified predecessor when no-go, pressure or missing readiness
prevents a switch. Terrain and props share primitives but not thresholds or go
decisions. Do not select from instantaneous frame timing. Async compute and wave
intrinsics require separate measured benefit; graphics/direct queue is initial.

## Portable pass declarations and native hazard obligations

Portable declarations now express the approved subset below; native transitions,
execution and custody remain later gated work. Keep ADR-0008's existing ordered
validator and owner state authority. Buffer byte intervals are not
portable subresources (a buffer has one whole subresource).

| Stage | Access / required state | Initialization and dependency |
| --- | --- | --- |
| Upload scene/geometry | copy destination then shader/index/vertex read | exact matching generation; initialized bytes only; existing copy retirement rule before binding installation |
| Reset | UAV write of counts, status and argument coverage | reset every admitted batch; complete declared initialization, including slots which might be consumed |
| Visibility | scene/bounds shader read; visible-list UAV write | depends on reset/upload; producer writes remain within reserved list; explicit ordering of overlapping accesses |
| Compaction/argument build | visible-list read; count/args/status UAV write | UAV ordering after producers; bounded writes and saturating counts; final args/count fully valid |
| ExecuteIndirect | arguments/count indirect-argument read; geometry index/vertex reads | UAV ordering where required and transitions to INDIRECT_ARGUMENT before consumption; exact command signature, stride, max count and allocation ranges |
| Reuse | next reset or copy | owner tracks previous queued state; no overwrite of in-flight buffers/descriptors |

Dependencies and transitions are distinct: a graph edge alone is no native UAV
barrier, and changing a state enum alone is no proof of initialized data. A later
validator must reject undeclared overlapping UAV conflicts, partial/discarded
initialization, wrong capability/state, stale imports and over-cap dispatch.
Compute dispatch is declared explicitly with bounded group dimensions and checked
thread coverage; excess threads guard their index before any load/write.
The native adapter maps validated declarations onto existing barriers and the
trusted queue-ordered state. Aborted recording publishes nothing; possible
execution with failed signal retains quarantine.

## Overflow without readback or lost coverage

Never rely on detecting a GPU overflow on the CPU in time for the same frame.
Preflight capacity for the maximum admitted candidate set. Split into bounded
batches with complete coverage when it fits existing budgets. Count atomics must
not wrap: use bounded/saturating reservation and guard every output write.

If variable compaction can still overflow, a future implementation must reserve
a GPU-executable complete fallback for the same affected batch: initialized
unculled indexed commands, with a final GPU stage selecting either the compacted
stream or complete fallback and valid bounded counts before ExecuteIndirect.
Never execute a truncated visible stream as full coverage, and never double draw
both streams. If complete fallback capacity cannot be reserved, reject optional
GPU admission before dispatch and use the qualified CPU route. Status readback is
bounded delayed telemetry only. A stale/invalid input cannot be rescued by drawing
untrusted geometry; preserve an authorized ready predecessor or existing recovery.
Tests must cover 0, capacity, capacity+1, UINT32_MAX and independent batch overflow.

## Residency, descriptors and protected work

The existing D3D12RenderOwner, GpuRetirement and WindowsSwapChain remain the only
native submission/custody authority. Keep GpuMeshGeometry's existing two-slot and
64 MiB backing cap unless separately approved; metadata, commands, staging and
replacement overlap have explicit additional precharged budgets, never hidden
credit. Scene slots, child demand, changed ranges, batches, command/count buffers,
descriptors and telemetry all have finite caps before allocation or dispatch.
Charge old, candidate and retiring generations together.

G04 supplies bounded reservation/ready/release handoffs and actual backing-byte
accounting through existing owner custody. A ready logical reference alone is not
resident/sampleable. G05 supplies immutable material generation and exact
descriptor/heap version plus deterministic fallback. Keep those versions through
every applicable copy/draw use; do not reuse a descriptor merely because a scene
slot was removed. G06 consumes the same latched depth/view/exposure identities;
it supplies optional history invalidation, never visibility/terrain authority.
Counterpart source review against PR #290 (`9e7f49fa5a47e787688da465b7c0f6fc53d0aa28`) confirms these shared handoff requirements. Concrete native material resolution and HDR/depth/history schemas remain to be agreed before their admitted implementation.

Install at an authorized frame boundary only after required upload readiness.
Retain existing distinct copy/draw and post-Present roles, quarantine on uncertain
execution/signal failure, and confirmed-removal recovery in a fresh epoch.
Double/triple buffering is not retirement proof. No new fence, render thread,
readiness receipt, first-content release path or protected-work wait is introduced.
Optional work yields at existing arbitration points to Movement/FirstEdit/Recovery.
Use ready fallback materials and bounded nonblocking admission.

## Adaptive geometry compatibility

Canonical cube-face/level/x/y identity is independent of packed storage and origin.
Store parent/child generation references and local conservative geometric error
from the actual representation/recipe. For a perspective view the proposed error
scheduling heuristic is Epx = Eworld * viewportHeight / (2 * tan(fovY/2) * distanceToBounds);
nonfinite inputs, a camera inside the bound or near-plane intersection request
conservative refinement subject to a finite demand cap. This is a design equation,
not an approved 2 px production target or a conservative off-axis error proof. Pixel-error acceptance requires an actual projection bound over the displaced representation and its positive minimum view-space depth, including off-axis amplification; Euclidean distance alone cannot certify it. Use actual projection for orthographic views. Bounds include stitch/displacement error.

Use distinct split/merge thresholds and bounded dwell; budget traversal, requested
children and ready geometry. Publish children only when all required coverage,
matching edit revisions, material bindings and seams are ready. Keep a ready,
current parent until the complete replacement cover is usable. Enforce an
explicit neighbor-level constraint and cross-face orientation map; generate the
corresponding seam variant before admitting a level change. A missing seam or
child keeps the parent. Never leave a partial child cover with the parent removed.

Edits invalidate ancestors, affected children, neighbor seam variants, meshlet
bounds, opacity certificates and Hi-Z history before selection. An old ready
parent is not valid coverage for a newly destructive edit merely because it is
resident. Use a current authorized representation or existing neutral/recovery
policy while new coverage is prepared. CPU density, collision, saves and
deterministic generation remain authoritative and unchanged.

## Diagnostics and delivery gates

Bounded per-frame/batch diagnostics report selected path and reason, input/live/
visible counts, changed ranges/bytes, submitted draws/primitives, overflow/fallback,
stale completions, dispatch/barrier cost, resident/staging/retiring bytes and
descriptor occupancy. Preserve existing fault reporting independently of optional
telemetry and separate Present/QPC, GPU timing and physical-display endpoints.

| Work | Current permission / prerequisite |
| --- | --- |
| Joint contracts and offline executable design vectors | GO; no runtime integration |
| Portable UAV/dispatch/indirect declarations and pure validation | Owner-approved on 6 December 2026; explicit portable capability opt-in, no native execution |
| Persistent scene and native UAV/compute/indirect implementation | BLOCKED: #226 qualified fixed reference; #214 separate measured prop start |
| Meshoptimizer construction / meshlet runtime | BLOCKED: #227 predecessor decision and measured need |
| Adaptive selector / runtime | BLOCKED: #218 fixed reference, recorded #226/#227 decisions, confirmed targets and measured residual pressure |
| Optional Hi-Z / mesh shaders / async / wave paths | Separate capability, correctness and measured go/no-go |
| Production/default activation | Exact immutable installed candidate and all existing acceptance gates |

Run the offline specification checks with:
`python -B docs/architecture/tests/test_shared_gpu_contract.py`.
They are design conformance evidence only. Future production tests must exercise
actual serialization, shaders, overflow selection, live imported state, device
loss and held fences; offline vectors cannot substitute for them.

### Approved narrow portable contract amendment · 6 December 2026

The owner approved production **portable declaration and pure validation** for UAV
accesses, bounded dispatch and indirect-argument consumption before the qualified
fixed reference. This supersedes only readiness's earlier "implement only in the
later approved work" restriction for that pure portable scope.

The existing validation entry point stays legacy-only. New declarations require
an explicit portable capability opt-in; this is declaration admission, not device
capability detection, workload qualification or native execution permission.
Validate initialization, bounded dimensions/coverage, checked indirect storage,
dependencies and UAV ordering obligations using the existing ordered pass model.
A validated obligation is not a recorded native barrier.

Independent architecture/code/security review and required CI cover the exact
portable patch. Native handles, shader execution, GPU Scene, native allocation/fences,
#226/#214 native implementation, #227/#218, R09 and every installed/default
qualification gate remain unchanged. Recovery and the full reference campaign
remain with their existing lane.

### Portable API envelope

RenderPlanValidator.TryValidate retains its original legacy-only overload.
The overload taking RenderPlanCapabilities independently admits UnorderedAccess,
ComputeDispatch and IndexedIndirect declarations. Unknown capability bits fail.
These flags do not query or qualify a device. Native GpuPassPlan still calls the
legacy overload and cannot gain new declaration acceptance from this change.

RenderPassDescriptor retains its four positional fields. Optional init properties
Dispatch and IndexedIndirect carry RenderComputeDispatch and
RenderIndexedIndirectDraw. UAV inputs are reads; outputs use Load for initialized
read/modify/write or Discard plus Complete/Store for full initialization. Clear
remains attachment-only. Generic UAV writes need not claim compute dispatch;
without Dispatch there is no validated thread-coverage claim. Complete coverage
and excess-thread guards remain producer obligations, not shader proofs.

Dispatch records Groups, ThreadsPerGroup and WorkItems. Each group axis is positive
and at most 65535; local X/Y are at most 1024, local Z at most 64, and local product
at most 1024. Group counts must exactly ceil-divide WorkItems by local dimensions;
the checked total launched invocation count is at most 2^30. These are portable
declaration ceilings, not runtime workload or protected-work budgets.

Indexed indirect commands contain five 32-bit draw fields (20 bytes). Argument
offset, optional uint count offset and stride are four-byte aligned, stride is at
least 20, and MaxCommandCount is in 1..2^20. Reserve the complete
MaxCommandCount * Stride envelope, including last-command padding; count and
argument envelopes cannot overlap. Every IndirectArguments input must match the
declared argument/count identity and consume an initialized whole buffer in that
state. The validator checks generations, storage and declarations; it does not
inspect argument/count bytes, command signatures or actual geometry. The future
native owner must enforce bounded count consumption and compatible bindings.
See [ExecuteIndirect's validation contract](https://learn.microsoft.com/en-us/windows/win32/api/d3d12/nf-d3d12-id3d12graphicscommandlist-executeindirect).

ValidatedRenderPlan.UavOrderingRequirements records ordered overlapping conflicts
with at least one write and at least one access in UAV state, including UAV-read
to non-UAV-write hazards. Each pass-pair/resource appears once even when several
mip ranges overlap. Disjoint mips and read/read pairs produce no UAV obligations;
differing read states still require a declared dependency and future native state
transition. Requirements cover all conflicting declared pairs, not just adjacent
accesses, and are not a minimal native barrier schedule. The maximum obligation count is
bounded by the 512 admitted accesses: 512 * 511 / 2. Legacy validation does not
collect these obligations. They preserve resource/pass identities for the future
owner; they neither issue barriers nor replace live state/fence validation.
The existing buffer, access, import, subresource and scratch limits remain.
