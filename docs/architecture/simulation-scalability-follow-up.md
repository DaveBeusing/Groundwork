# Simulation scalability follow-up (G07)

Read-only reconciliation at Groundwork master `5a20da3` / WYU master `a3000b0`, 6 December 2026. Refs #116, #187, #216. Keep implementation in a separate PR because runtime scheduling needs a settled terrain-publication boundary.

## Existing capability

#116's `LooseSpherePhysics` implements 60 Hz proposals, at most two sweeps, held-state preservation and sleeping bodies with zero queries. `VolumePhysicsRead` provides borrowed quota-charged terrain reads and revision/tick validation. A fixed-capacity fleet, canonical sleeper index, deduplicated wake debt and atomic fleet publication remain missing.

#187's aggregate prototype is integrated through #282 / `87ea7b9`. Reuse its mass, centre-of-mass/full inertia, momentum and declared 10,000-tick replay evidence. Collision/sleep, split/merge and production integration are outside that collision-free domain.

#216's BEPU adapter and geometry/angular corrections, including `3812cb6`, are on master under ADR-0013. It reconstructs a bounded local solver per proposal and clears contact/warm-start state on rollback. Do not cache sleepers inside it or build another solver. WYU's `CraftSolverOwner` pilot serializes one pending request and atomic body/resource adoption; this does not qualify the #116 fleet.

## Concrete separate implementation

Index sleepers by conservative canonical support/body footprints including collision halos. Query only committed changed regions, deduplicate repeated edits to newest required revision and process stable body IDs with fixed capacity. Hold coverage-blocked bodies without starving covered entries. A candidate reservation of 32 eligible rechecks per tick meets 128 in four ticks when capacity/coverage exist, subject to all current query limits.

Bind proposals to one coherent terrain generation/revision and tick; reject stale results before atomic adoption. Serialize lifecycle/edit/terrain publication through commit as currently required, or obtain a separately approved coordinator-owned revocable physics permit. `IsCurrentPhysicsTerrain` is a point check, not concurrent commit authority. Render origins never enter canonical simulation.

Broadphase indexing is measurement-dependent: `VolumeCollision` traverses triangles during sweeps; `VolumePhysicsGeometry` scans before AABB filtering. Profile mixed-LOD/edit fixtures first. A bounded revision-owned index must match exact contacts/statuses, transition-triangle tie order, coverage and budget exhaustion, including build/update and retained-generation costs.

Retain #116's 128 active/1,024 sleeping fixture, step p95 ≤1 ms / p99 ≤2 ms, ≤2 sweeps per active body/tick, zero unaffected-sleeper queries, 128 eligible wakes in four ticks, ≤8 MiB incremental CPU memory, zero warmed per-tick allocations/extra terrain requests, five ≥10,000-tick repetitions and protected terrain limits. Preserve missing-coverage hold, repeatability, rebase, pause/resume and repeated-edit tests. Aggregate/BEPU's smaller prototype evidence cannot replace these gates. Exact immutable package and installed WYU qualification remain separate.

## Portable runtime implementation

The [bounded loose-body fleet runtime](loose-body-fleet-runtime.md) implements fixed membership, canonical sleeper indexing, revision-driven wake debt and actual Core-backed atomic adoption on the existing sphere kernel. Generation-owned collision bounds retain exhaustive-query semantics and logical work limits. The accompanying benchmark separates correctness from full WP18 timing, memory, allocation and installed/playback qualification. The historical baseline above describes the reconciliation point; implementation does not close #116 or authorize #226/#214.