# ADR-0013 — Bounded local physics solver prototype

**Status: owner-approved prototype boundary on 4 December 2026.**

The owner explicitly approved this ADR in the implementation conversation. This approves the optional module, serialized prototype and safety domain; it does not approve production activation, new timing budgets or a concurrent terrain-publication hook.

## Prerequisite

Groundwork #187 passed its declared portable, collision-free prototype acceptance. PR #282 passed independent code/physics/API and security reviews, 320 Voxels / 40 Core / 21 Simulation tests and required CI on head b819d3c, tested merge 1d208c0. It is now integrated in master87ea7b9. Proposed numerical targets and measured timings do not approve production activation. Issue #187 remains open administratively; its verified prototype evidence is not a full collision-solver or installed WYU qualification.

## Proposed decision

1. Add an optional eleventh shipping module `Groundwork.Physics.Bepu` depending on existing `Core`/`Voxels` and exactly pinned `BepuPhysics` / `BepuUtilities` 2.4.0. Existing modules do not depend on BEPU. Add its producer manifest, exact package locks and isolated-consumer verification under ADR-0006; do not modify any existing package version. BEPU types stay internal to the adapter API. Stable upstream tag v2.4.0 identifies commit 9beac0122935a1d292dc0b5f81f58f59c4e36ffe (Apache-2.0); NuGet package hashes and repository tag identity must be recorded separately because the published nuspec does not identify a source commit.
2. Implement a synchronous single-owner, headless proposal adapter at 60 Hz. Groundwork owns canonical double aggregate states, revision/tick validation and publication; BEPU receives bounded local float projections and returns provisional states/contacts only. Render origins never enter physics. Persistence stores Groundwork state, never BEPU handles or contact caches. No vehicle controls, resource debits or flight-computer logic.
3. Support dynamic spheres, cuboids and compounds of validated cuboids using #187 mass/COM/full inertia; static authoritative terrain triangles and a two-body ball-socket reference. No arbitrary user meshes, concave dynamic shapes, continuous moving terrain, mechanisms, detachment or unrestricted runtime integration. Surface friction/contact recovery and speculative/continuous margins are frozen fixture parameters, not gameplay decisions.
4. Extend only the borrowed terrain query surface with bounded full-AABB coverage and exact triangle copying, including transition triangles and publication identity. Retain the current reader slot/custody and ReadPhysicsTick checks unchanged. Never use a diagnostic lease as motion authority, never request terrain generation, never change Rendering, Direct retention, GPU props, Cooker or R09 lifecycle logic.
5. The prototype host serializes every terrain/view/edit/stop and Core-publication call from BeginTick terrain-read admission through CommitResults and state adoption. A read must complete and terrain/tick must still match immediately before adoption. Existing IsCurrentPhysicsTerrain is a point check, not an unrestricted concurrent commit permit. A future concurrent production adapter needs a separately approved coordinator-owned revocable generic physics permit; that lifecycle change is explicitly excluded here.
6. Reconstruct the working solver from the last committed Groundwork snapshot for each proposal, using retained bounded capacity. Do not retain warm-start/contact/constraint history across proposals; pose rollback alone cannot undo hidden solver state. Hold/reject leaves canonical state, accepted tick and revision unchanged; next attempt begins from the same authoritative snapshot. Clear shape registrations before disposing owned mesh/compound buffers; Simulation.Clear alone does not release those backing buffers. Shutdown disposes owned shapes, simulation and pool in order.

## Proposed safety/admission domain

These are finite implementation safety caps to approve for this prototype, not new latency or production performance acceptance gates:

- At most 16 dynamic bodies, 64 cuboid children in total, 16 ball-socket constraints and 4096 copied terrain triangles. Sphere/box dimensions at least 0.1 m; each body's conservative radius at most 8 m. Reject unsupported inputs before solver admission.
- Physics island centres within 16 m of a deterministic snapped canonical origin; copied vertex coordinates within 128 m. Rebase and conversion occur in double before casting. Render-only rebases must not affect solver ordering or state.
- Linear speed at most 10 m/s; angular speed at most 10 rad/s. Admit only complete swept envelopes with a declared margin; any conversion, coverage, revision, contact/output-cap or numerical failure holds the whole proposal.
- At most 131072 triangle tests shared across terrain copying and initial density sweeps per proposal and 4096 output triangles. Bound contact manifold admission and emitted contacts (proposed 256 manifolds / 1024 points). No truncation may be reported as complete coverage.
- One synchronous solver thread, deterministic ordered inputs, no dispatcher/background workers; fixed iteration/substep counts. Replay tolerance/quantization must be declared before tests, accounting for BEPU float local coordinates. Same build/runtime/architecture only; no cross-platform bit-identity promise.
- BEPU BufferPool preallocation sizes are minima, not hard memory quotas. Bound topology, query and contact work and measure capacity/high-water. An optional caller-declared retained-pool ceiling faults/disposes the working context after construction/solve if exceeded; a new context is required to resume. This is post-allocation detection, not a hard transient quota or a new binding performance budget. Repeated identical warmed fixtures must exhibit a pool plateau; unexplained continuing growth is a defect. Do not claim a hard preallocation quota that the upstream API cannot enforce. A strict allocator-level ceiling would require an additional verified mechanism and separate decision.

## Validation and delivery

Analytic contact/impulse/resting fixtures, sphere/box/compound, ball socket; terrain revision/edit/coverage loss, stale publication, pause/resume, rebase, invalid and over-capacity inputs; two 10000-tick replays per fixture, plus five warmed measurement repetitions. Report CPU p50/p95/p99, allocations, pool capacity, incremental memory scope and OS process high-water separately. Test rejected steps followed by resumed simulation to verify solver-cache isolation.

Retain #116 sphere-specific limits and #88 protected terrain quotas; do not repurpose those results as aggregate-solver approval. Use ADR-0011 preview policy, no production/default activation. Publish a uniquely versioned immutable verified package for the later WYU #112 pilot when integration is authorized; the standalone PR provides targeted evidence and remains separate from consumer gameplay.

## Alternatives

Putting BEPU in Voxels would make the existing terrain/aggregate package depend on a solver for every consumer. A new optional adapter module preserves existing package dependencies at the cost of explicitly extending the producer/consumer manifest graph. A concurrent runtime commit hook would provide stronger general integration, but would alter the currently excluded terrain lifecycle. It is deferred rather than simulated by a racy point check.

## Pinned BEPU reset correction

Repeated-contact tests exposed a BEPU 2.4.0 reset defect: [PairCache.Clear](https://github.com/bepu/bepuphysics2/blob/9beac0122935a1d292dc0b5f81f58f59c4e36ffe/BepuPhysics/CollisionDetection/PairCache.cs#L294) disposes worker caches without clearing its public Mapping. A repeated pair can then follow stale constraint-cache pointers in [UpdateConstraint](https://github.com/bepu/bepuphysics2/blob/9beac0122935a1d292dc0b5f81f58f59c4e36ffe/BepuPhysics/CollisionDetection/NarrowPhaseConstraintUpdate.cs#L169). After Simulation.Clear, the adapter explicitly invokes `simulation.NarrowPhase.PairCache.Mapping.Clear()` before disposing owned geometry. This uses the pinned public API, not reflection, dependency replacement or exception suppression. Repeated-contact and rejected-contact/retry fixtures guard this transaction boundary. Any dependency upgrade must reassess this sequence.
