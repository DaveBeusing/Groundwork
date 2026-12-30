# Bounded loose-body fleet runtime

Refs #116 and DaveBeusing/wyu#46. This implements the portable WP18 runtime on the existing `LooseSpherePhysics` kernel. It adds no concurrent publication permit or GPU runtime authority. Bodies pass through each other unless the host opts in to [contacts between bodies](#contacts-between-bodies). Production, installed and performance qualification remain subject to the existing WP18 limits.

## Publication and ownership

One serialized host owns a `LooseBodyFleet`: at most 128 active and 1,024 sleeping spheres. Stable IDs combine a fixed slot and a monotonically reserved generation. Queued membership changes are provisional until adoption. The host borrows one coherent `VolumePhysicsRead` for the whole 60 Hz tick, prepares a proposal, commits its exact metadata in an `ILooseBodyFleetWorldState` through Core, then calls `TryAdopt`. The host must discard/cancel the proposal unless ReadPhysicsTick returns Completed. The coordinator checks the actual current Core root, terrain identity, tick and safety state; this does not add a separate read-completion certificate. This check is not a concurrency permit; terrain, lifecycle and Core publication must remain serialized through adoption.

Committed and provisional state occupy separate fixed buffers. Core roots retain only proposal identity, never mutable body arrays. Consumers copy the current publication into caller-owned storage; stale publication tokens fail without a partial snapshot. Rejected, cancelled, stale or fabricated commits cannot change body poses, membership, wake debt or the scheduling cursor. A failed terrain query preserves the body's entire last valid state.

## Selective wake

Sleeping support/body footprints use canonical metre coordinates and a two-cell collision halo. A bounded interval index sorted by minimum X supplies conservative candidates for changed geometry. Generation-owned mesh metadata records exact ordered geometry fingerprints and canonical bounds. Old and new changed regions are compared once; render rebases with identical geometry do not create wakes. Missing or invalid metadata conservatively schedules all sleepers.

Wake debt is deduplicated per stable body and bound to the newest required terrain revision. Stable cyclic slot order admits at most 32 eligible rechecks per tick, with at most 128 attempts; coverage-blocked entries retain debt and advance the cursor on adoption. The 128-in-four-ticks requirement assumes available active capacity and coverage, as in the original contract. Checkpoint restoration conservatively revalidates sleeping support because a saved pose is not proof of current terrain identity.

## Ground that rises into a body

Moving the terrain window can change the level of detail under a rock and raise the ground by a
few millimeters. The rock then starts its next step inside the terrain. The step's second sweep
sets it down on the new ground from half a radius higher, as the
[contract](wp18-loose-object-physics-contract.md) allows. The step stays within two sweeps and
reports `Contact`. A buried rock, or one below a ceiling that is too low for the lift, is held as
before with `InitialOverlap`, and its failed step is remembered until the terrain changes.

## Contacts between bodies

`LooseBodyFleet.CreateWithBodyContacts()` creates a fleet whose spheres also collide with each other.
It is opt-in, serial and uses projected contact. The default fleet allocates none of its storage and
moves exactly as before. A body that meets no other one also moves exactly as in the default fleet.

**Terrain stays the authority.** Before the body loop, a bounded solver changes only the velocities of
active bodies that meet. Each body then takes its ordinary step with at most two terrain sweeps. The
solver never moves a body itself.

- **Finding pairs.** A pair counts when the straight paths of both spheres come close within the step.
  The contact normal is the one at the time of impact, so fast spheres neither pass through each other
  nor stop beside each other. When an impulse sends a body on a new path, the solver adds the pairs on
  that path and starts again, at most six times.
- **Response.** Mass grows with the cube of the radius. Impulses follow the restitution and friction
  rules of the terrain contact. A pair uses the larger restitution and the geometric mean of the
  friction. Each pass runs at most 12 iterations plus 4 that remove the speed used to separate
  overlapping bodies, so separation adds no momentum.
- **Ground reaction.** The terrain normals of the body's previous step predict how the ground carries a
  loaded body. They are not evidence of terrain. A stale normal can only weaken or strengthen a
  body contact for one step.
- **Sleep.** A body also comes to rest on other bodies when their impulses return at least half of its
  weight. A sleeping body acts as fixed. An approach above 0.35 m/s or an overlap above 2 % of the
  radii wakes it in the same step, while fewer than 128 bodies are active. A sleeper that touched a body which was
  removed or moved away is queued for the ordinary bounded recheck.
- **Limits.** At most 960 pairs per step. `DroppedBodyContacts` reports pairs above that; they can
  overlap until a later step resolves them. `BodyContactStorageBytes` is the additional fixed storage.
  A host must add it to its own 8 MiB total.

A body whose terrain step stops earlier than predicted can overlap its neighbor for a few steps. A body
that is held by failed terrain queries acts as fixed. A checkpoint does not record the choice or the
predicted ground normals. Restored sleepers are rechecked as before, and overlapping ones from a
default fleet move apart.

`--body-contacts` of the loose-body benchmark drops 128 frictionless bodies on a heap of 1,024 sleeping
ones. It reports step time, contacts, overlap and allocations, and fails when three runs differ. It is a
diagnostic. The WP18 gate has not been run with body contacts.

## Collision acceleration

Original-order triangle blocks and compact triangle bounds are owned by the terrain generation. Allocation is charged before generation work, including overlapping retained generations. Conservative distance bounds skip arithmetic while retaining logical triangle-test charges, original traversal order, transition ties, coverage checks and budget exhaustion behavior. Geometry copies may skip only prevalidated groups; distant malformed triangles still fail at the original position. Exact oriented axis-plane certificates may additionally reuse the existing four-endpoint rejection predicate for a whole contiguous range. Certificates use the same shifted vertices and normalization as the original query, require identical normals/plane coordinates throughout the range, and fall through on plan-origin mismatch. The exhaustive path remains an internal test oracle.

The query capsule AABB is computed once per advancement iteration. A valid
whole-mesh plane certificate reuses the same plane-rejection result across the
original descendant/triangle order; distance, normal, ties and logical charges
remain unchanged. The bounded terminal point-sweep certificates in
[the C02 contract](../../src/Groundwork.Voxels/VolumeCollision.md) address failed
convergence on the committed geometry, including the mesher's symbolic-offset
features. They cannot change an earlier successful return or bypass a query cap.

The ordinary sphere query with a coherent leaf set runs in its own small loop
(`VolumeCollisionCoherentSweep.cs`), because the JIT optimizes the general `SweepCore`
poorly at its size. The loop keeps the predicates, triangle order, ties, thresholds, logical
charges and terminal certificates of `SweepCore`. Traces, walking policies, capsules, refused
inputs and the exhaustive oracle still use `SweepCore`, and tests compare both bit for bit.
The leaf masks and the sweep scan test the bounds of a triangle with one vector query. A separation
proof first checks the end of its prefix with plain values, which lie inside the proof's intervals,
so it only rejects proofs that would fail anyway. Both keep results and work charges unchanged.
The three corners of a triangle then share vector lanes for the edge distances and for the proof
(`VolumeCollisionTriangleLanes.cs`). Each lane rounds exactly like the scalar code, and the proof
computes only the lower ends that decide it. Queries outside the bounded lane domain take the scalar
interval proof, which `SweepCore` always uses and which tests compare at single-rounding steps.
The second sweep of a step reuses the density probe of the first when its start is unchanged.
Failed-step memos are staged per queried slot like the collision caches.

The proposed [horizontal walking policy H1](horizontal-walking-policy.md) is not
active and is outside this fleet's sphere-query policy. It does not change the
ordinary Sweep/exhaustive contract, point-terminal rules, fleet work accounting
or publication/adoption authority.

## Projected contact, the default

`new LooseBodyFleet()` uses projected contact, and `ProjectedContact` reports the selected path. It is
serial and requires the coherent cache. `LooseBodyFleet.CreateWithOriginalContact()` selects the
original contact for comparisons. The frozen batch profile supports only that one, and its adapter
rejects a default fleet. The benchmark uses projected contact and reports `projectedContact`;
`GROUNDWORK_WP18_PROJECTED_CONTACT=0` selects the original contact there. Batch comparisons always use
the original contact in both arms.

For an ordinary point sphere sweep it changes four things:

- Projected advancement: with a valid coherent leaf set, each eligible triangle's
  separating plane through its closest point bounds the distance linearly along the
  motion. The step may advance to the smallest such bound (scaled by 1 - 1e-9) instead of
  the full-speed distance bound. A triangle already within the target sets no bound: the
  scan before reports it as a contact unless it proved that triangle harmless for the
  whole remaining motion, as for the ground below a rolling sphere.
- Tangent motion: the bound stops inside the contact skin, where a triangle that the
  sphere only slides past looks like a contact. When the sphere ends the motion no closer
  to it than its radius, the existing separated certificate is tried first; only its
  proof turns the contact into free motion.
- Stall escape: after `ProjectedStallIterations` (4) unfinished iterations the existing
  terminal face, separated and skin-contact certificates are tried once, restricted to
  the sorted coherent leaf ranges while charging every skipped triangle at the original
  rate. Failure continues the original loop under the unchanged caps.
- A second contact ends translation for the tick at the last verified pose, as the
  WP18 contract states, instead of holding the proposal. Other failures still hold.

On the WP18 reference mesh, statuses match the exhaustive sweep wherever that sweep does not
exhaust its iterations, and both stop within the contact skin
(`VolumeCollisionReferenceMeshTests`). Trajectories differ from the original contact. Limits, the two-sweep cap and
allocation rules are the same.

A checkpoint does not record the contact path, and both paths read the same data. A body that was saved
with the original contact continues with the projected one. A moving body may come to rest elsewhere. A
sleeping body is rechecked after the restoration, as with every checkpoint.

The choice rests on the WP18 frame gate in WYU with package `0.1.0-dev.51400892054.1` on the reference
machine. Sustained load, coverage loss, edit wakes and protected movement and edits passed there with
projected contact ([results](https://github.com/DaveBeusing/wyu/blob/master/docs/loose-rock-preview.md)).
Those results belong to that package. A later one needs its own applicable evidence.

## Repeated deterministic holds

A fixed value-only cache may reuse a failed sphere step only for the bit-identical actual kernel input, settings, effective query limits, stable body identity and immutable collision-generation nonce. Clear/contact results are never cached. The nonce changes for every generation, including recreated coordinators, and carries no geometry reference. Both cache arrays are counted in fixed storage. New entries remain provisional and are promoted only by the same successful Core adoption; cancelled, incomplete or rejected reads cannot populate the committed cache.

Every hit still runs inside a freshly admitted coherent terrain read and preserves the complete input state, failure reason, wake debt and logical sweep charge. `Sweeps` reports logical work; `ExecutedSweeps` and `CachedHolds` distinguish physical query calls from reused failures. Cached budget exhaustion remains failed contact evidence. Reduced cost of a repeated hold does not qualify successful active simulation or close the WP18 gates.

## Verification and qualification

Run the focused publication, wake and exact-collision tests with:

```powershell
dotnet test tests/Groundwork.Voxels.Tests -c Release -p:RestoreLockedMode=true --filter "FullyQualifiedName~LooseBody|FullyQualifiedName~VolumeCollision|FullyQualifiedName~VolumePhysics"
dotnet run --project benchmarks/Groundwork.LooseBodyPrototype -c Release -- --verify-only
```

The benchmark's correctness mode does not establish timing qualification. The full protocol preserves five repetitions of at least 10,000 ticks after warm-up, sustained active work, separate full-step/physics timing, chronological samples and explicit allocation/memory/query evidence. WP18 still requires p95 ≤1 ms, p99 ≤2 ms, at most two sweeps per active body/tick, no unaffected-sleeper queries, 128 eligible wakes in four ticks, ≤8 MiB incremental CPU memory, zero warmed physics allocations and no extra terrain requests. Live-versus-playback frame limits and protected movement/edit qualification remain separate. No portable result changes #226 or #214.

The memory peak has its own deterministic check, `--memory-overlap-no-gc-controls`. It holds the six
generations that the terrain can admit at once and adds every fleet buffer, snapshot copy and stack
allowance. On the reference map the slope with a wall needs 3,685,520 bytes. Stacked surfaces that
fill 91 % of the admitted mesh payload need 6,939,056 bytes of the 8,388,608 allowed. The sizes follow
from data layouts and triangle counts, not from the speed of the machine. A host with a larger mesh
payload than 10 MB must check its own total.

Allocation attribution is a separate instrumented diagnostic: use --allocation-diagnostic with the benchmark. It preserves the original read/prepare counter while reporting sub-stages, collection counters, thread IDs and all chronological rows. Its additional probes cannot establish timing qualification; nonzero counters are never subtracted or dismissed as runtime noise without evidence.
