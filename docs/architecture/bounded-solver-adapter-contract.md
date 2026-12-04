# Bounded local rigid-body solver adapter

Prototype for [Groundwork #216](https://github.com/DaveBeusing/Groundwork/issues/216), following the owner-approved [ADR-0013](../adr/ADR-0013-bounded-local-physics-solver.md). The prerequisite [#187](https://github.com/DaveBeusing/Groundwork/issues/187) is integrated through PR #282 at master87ea7b9. This is an opt-in headless prototype under ADR-0011, not production/default activation.

## Authority and ownership

`Groundwork.Physics.Bepu` is an optional eleventh package. It depends on Core/Voxels and exact BepuPhysics/BepuUtilities 2.4.0; no existing module acquires a solver dependency. BEPU handles, shapes, callbacks, buffers and pools remain internal. The [packaged provenance](../../src/Groundwork.Physics.Bepu/licenses/Bepu.PROVENANCE.txt) separates signed archive hashes, normalized NuGet lock hashes and upstream tag identity. A nuspec without a source commit is not cryptographic proof of a package-to-tag mapping.

Groundwork owns aggregate definitions, mass/COM/full inertia, canonical double state, ticks, terrain publication and revisions. The adapter does not replace the scheduler, terrain generator or persistence codec. The caller retains authoritative states and publishes accepted copies through Core; serialized gameplay state can use `VolumeWorldRoot.WithState` to retain its terrain attachment. Persist those canonical definitions/states and constraint descriptors, never solver caches or handles.

The prototype has one owner thread. The host serializes every terrain/view/edit/stop and Core-publication operation from admitted BeginTick read through CommitResults and state adoption. `IsCurrentPhysicsTerrain` is a late point check, not a revocable concurrent permit. The adapter enforces its own owner thread; the host must also honor the wider serialization rule. Arbitrary concurrent production integration requires a separately approved coordinator-owned physics commit hook. No existing R09 lifecycle/admission/retirement logic is changed here.

## Proposal sequence

1. At a finalized 60 Hz base step, call `ReadPhysicsTick` with the current BeginTick stamp. Within that borrowed read, call `SolverAdapter.Propose` with paired body/state/wrench spans and optional ball-socket descriptors. Inputs are sorted by stable body/constraint IDs; duplicate IDs, differing body ticks, stale definitions or malformed data reject the whole proposal.
2. The adapter projects into a deterministic physics origin: the first canonical COM snapped to 8 m with ties-to-even. It verifies the whole island's conservative swept AABB has fine authoritative coverage, then copies exact intersecting terrain triangles, including Transvoxel transitions. Full triangles are retained; clipping/truncation is never completeness. Projection must preserve finite, correctly wound, BEPU-admissible nondegenerate triangles; a collapsed, reversed or solver-degenerate face rejects the entire proposal instead of disappearing from collision. Canonical subtraction occurs in double before conversion to bounded local floats. Render origins are not inputs.
3. A bounded initial sphere query at each COM rejects centres already inside solid terrain. Triangle copying and these queries share one total 131072-triangle ceiling. Coverage, malformed geometry or budget failure returns a noncopyable result. No terrain generation requests or extra leases are acquired.
4. BEPU reconstructs its working scene in stable order from the supplied canonical snapshot. World forces/gravity and torques update momentum for this 1/60 s proposal; the solver uses eight velocity iterations and one substep, single-threaded deterministic mode with no dispatcher. Every proposal clears contacts, warm-start history and sleeper state. Mesh/compound backing buffers are explicitly returned after registrations are cleared; a plain `Shapes.Clear` would not dispose them.
5. Require the outer terrain read to complete. `TryCopyProposal` rechecks the exact terrain/tick immediately before copying into host-owned scratch. Tickets are adapter-bound and single-use; any copy attempt or subsequent proposal invalidates them. A failed copy changes neither destination. Keep the serialized ownership interval through Core publication. If Core rejects publication, discard the scratch; reconstruct the next proposal from the unchanged committed root. There is no missed-time debt.

A pause returns `Paused` without advancing the body tick or invoking the solver. Missing coverage, stale terrain, invalid inputs, capacity faults or numerical failures publish no partial body, contact, revision or constraint state. All bodies in an island hold together. Calls with a disposed/faulted context return `Disposed`; disposal is idempotent on its owner thread. Wrong-thread calls throw rather than race pooled state.

## Bodies, contacts and constraints

Supported dynamic collision proxies are spheres and compounds of solid cuboids (a single cuboid is the one-child case). All use the supplied #187 aggregate mass/COM/full tensor. A sphere is explicitly a collision proxy; its radius does not replace the aggregate inertia with a solid-sphere formula. A solid-sphere reference must supply the corresponding inertial model. Static collision is limited to the admitted authoritative terrain mesh. Kinematic bodies, arbitrary dynamic triangle meshes, detachment, articulation systems and moving terrain are excluded.

Compound element centres and ball-socket anchors are converted from construction axes to COM-local axes. Constraints have stable nonzero IDs and two different admitted bodies. The reference joint has 30 Hz spring frequency and damping ratio 1. Surface friction is fixed at 0.5, maximum recovery velocity 2 m/s, spring frequency 30 Hz and damping 1. These are frozen prototype fixture parameters. No restitution/material tuning or game vehicle behavior is exposed.

Contacts report canonical world position, signed depth and a unit normal from BodyB towards BodyA; terrain ID is zero. IDs and contact records are sorted deterministically. Negative depth may describe speculative contact. Points are detection-phase solver observations, not a persistent gameplay contact manifold. At most 256 manifolds / 1024 exported points are admitted; overflow rejects the whole proposal. Narrow-phase candidate callbacks are separately bounded. BEPU's one-sided mesh winding is converted from Groundwork's outward cross(B-A,C-A) convention.

## Finite safety domain

| Quantity | Supported bound |
| --- | --- |
| Island | 16 bodies, 64 source elements total, 16 ball sockets |
| Terrain | 4096 copied triangles; 131072 shared triangle tests/proposal; at most 16 initial COM sweeps |
| Body | conservative collision radius at most 8 m; cuboid dimensions at least 0.1 m; sphere radius 0.05..8 m |
| Mass/conditioning | body mass 0.1..10000 kg; maximum island mass ratio 1000; float inverse-tensor normalized Cholesky pivots above 1e-5 |
| Local domain | COM within 16 m of deterministic origin; local COM offset at most 8 m; copied vertices within ±128 m/component |
| Motion | v at most 10 m/s; omega at most 10 rad/s; input, predicted and candidate angular surface displacement at most 0.025 m/tick |
| Wrench/gravity | existing aggregate finite force/torque caps; gravity at most 100 m/s²; predicted speeds must remain in the supported domain |
| Constraint anchors | finite construction-local offsets of magnitude at most 8 m |
| Candidate | original identity/revision, accepted tick +1, valid normalized orientation, bounded speeds, angular surface displacement and COM displacement |

These are approved prototype safety/admission choices, not new production latency or memory acceptance budgets. A stricter unsupported configuration holds instead of attempting an unstable solve. Source spans cannot force input-sized allocations beyond the fixed caps. Working arrays and pooled geometry are bounded by admitted topology/work; immutable host root publication may allocate and is measured separately.

BEPU preallocation is a minimum, not a byte quota. `PoolCapacityBytes` and `PoolHighWaterBytes` expose measured retained capacity. An optional caller-provided `maximumRetainedPoolBytes` rejects a ceiling below initial capacity and faults/disposes the working context after a solve exceeds it. This check occurs **after allocation**; it cannot prevent a transient allocation or guarantee survival of an OS out-of-memory condition. Default admission uses finite topology rather than an invented global byte budget. Repeated fixed warmed fixtures must plateau; unexplained continuing growth is a defect. Dispose releases the simulation and pool. After a capacity fault, use a new context and the last committed canonical snapshot.

## Terrain changes and future WYU pilot

Each proposal reads the current admitted revision and reconstructs its static collision mesh. Terrain edits never reuse an old mesh or warm-start cache. New solid terrain at a body centre holds the island; there is no unchecked depenetration. Loss of fine coverage or a stopped/stale read also holds. Rebase affects only double-to-local projection; a presentation rebase never reindexes terrain or changes canonical physics state.

WYU #112 supplies actuator-limited wrenches and game-specific component/resource rules. The host must publish movement and propulsion debit atomically in its Core transaction; coasting supplies zero propulsion wrench, while gravity remains independent. This package provides generic body, wrench, contact, constraint and proposal contracts. It contains no flight computer, fuel/electricity accounting or vehicle controls.

## Verification scope

The executable fixture and unit tests cover analytic contacts/collisions, inertia/COM projection, ball-socket error, terrain revision/coverage, invalid/capped inputs, hold/resume, pool fault/disposal, pause and observed physics/presentation rebases. Two 10000-tick replays compare quantized state traces on the same build/runtime/architecture. The engineering quantization is 1e-4 m, 1e-6 quaternion components and 1e-4 in momentum units; this is not cross-platform bit identity or an approved gameplay accuracy limit.

Measurements include the complete serialized host read/copy/reset/solve/recheck/Core-publication path, with five warmed repetitions and p50/p95/p99, allocations, pool plateau/high-water and OS process peaks clearly scoped. Existing #116 sphere limits and #88 protected quotas remain unchanged; their reference qualification is not claimed for this adapter. See the [validation record](../validation/bounded-solver-adapter.md) and [fixture commands](../../benchmarks/Groundwork.SolverPrototype/README.md).

## Pinned BEPU reset correction

Repeated-contact tests exposed a BEPU 2.4.0 reset defect: [PairCache.Clear](https://github.com/bepu/bepuphysics2/blob/9beac0122935a1d292dc0b5f81f58f59c4e36ffe/BepuPhysics/CollisionDetection/PairCache.cs#L294) disposes worker caches without clearing its public Mapping. A repeated pair can then follow stale constraint-cache pointers in [UpdateConstraint](https://github.com/bepu/bepuphysics2/blob/9beac0122935a1d292dc0b5f81f58f59c4e36ffe/BepuPhysics/CollisionDetection/NarrowPhaseConstraintUpdate.cs#L169). After Simulation.Clear, the adapter explicitly invokes `simulation.NarrowPhase.PairCache.Mapping.Clear()` before disposing owned geometry. This uses the pinned public API, not reflection, dependency replacement or exception suppression. Repeated-contact and rejected-contact/retry fixtures guard this transaction boundary. Any dependency upgrade must reassess this sequence.
