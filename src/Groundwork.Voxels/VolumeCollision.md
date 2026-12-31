# WP11-C02 volumetric collision and player publication

C02 (#84) queries the exact immutable B01 mesh retained by a C01 publication.
Positions, velocities and body dimensions are planet-centered double metres.
The narrow phase uses bounded plan-local doubles, including transition triangles;
render floats and cube charts never select a separate collision surface.

## Queries and admission

`VolumeStreamingLease.Raycast(start, end, hits)` returns all distinct ordered
surface intersections (including floor and ceiling), outward geometric normals
and material IDs. The caller owns the hit buffer (at most 256 entries). `IsTransition` identifies actual transition-cell contact geometry (including a tie at shared edges). An
insufficient buffer or work ceiling returns `BudgetExceeded` with Count 0;
never consume a partial buffer as a complete query. A coplanar ray has no
isolated crossing and returns no contact. Use a finite shape sweep for movement.

Rays skip whole triangle ranges of the retained collision hierarchy when the
segment misses their bounds, expanded by 1/64 cell. Skipped triangles keep
their charge, so hits, their order, `TriangleTests` and budget results match an
intersection of every triangle. A ray that runs within a triangle's plane is
the exception: a full scan could report a rounding artifact far from the ray,
and the bounds exclude it. Meshes without valid collision metadata or with
bounds outside the plan-local domain are scanned completely.

`Sweep(VolumeCapsule, displacement)` includes the entire capsule axis, not just
its endpoints. Segment/triangle distances and conservative advancement prevent
tunnelling through committed walls, overhangs and LOD transitions. The surface
skin is 0.0001 lattice cells, covering B01's 1/65536-cell quantization. Results
may stop early by that tolerance. An initially embedded capsule is rejected;
there is no unchecked depenetration. Density sign is used only for initial
solid containment, with trilinear samples from the same retained plan. Where cell
densities are very uneven, the trilinear solid can bulge past the mesh. A point it
rejects is accepted when a straight segment to an open corner of its mesh cell
crosses no triangle. Coarse bricks use the corners of their coarse cells. Every
range bound and triangle this proof looks at counts against the query budget;
ranges it skips do not. Without the proof, or with too little budget, the capsule
stays rejected.

The entire finite query envelope must lie inside the published window. Unknown
coverage, invalid/non-finite input, exhausted iterations or triangle-test budget
are explicit failures. No synchronous IO, unbounded search, cache or allocation
occurs in a warmed query. Defaults are 2,000,000 triangle tests and 64 advancement
iterations; maxima are 16,000,000 and 256. Capsule radius is at most 32 cells and
axis length at most 64 cells. Counts include scanned triangles, even those
rejected by a separating plane. Quotas are hard work limits, **not** timing claims.

For a coincident-endpoint translating sweep, an eligible triangle may be
excluded only for certified nonzero motion and a shared
outward-rounded interval proof of separation from every triangle vertex over the
complete remaining segment. For distances above `radius+skin`, proof eligibility
requires a finite conservative advance within the remaining path, independent of
the unchanged `AdvanceTolerance` cutoff. This changes only when the complete proof
may be attempted; the ordinary advance arithmetic and contact cutoff are unchanged. The lower skin boundary is `radius-skin`,
including interpolation uncertainty. All six endpoint/vertex lower bounds must
pass strictly; a directional dot product alone neither authorizes nor refuses
this complete geometric proof. This agrees with the existing face-plane rule:
a short approach that remains above the lower skin boundary is not a crossing.
Zero movement retains its resting contact. Motion that crosses the boundary,
invalid or degenerate geometry, and uncertain complete separation retain the
existing path. Every inspected triangle stays charged and other triangles remain
eligible, so this is not permission to move unchecked past another obstacle.
The original-input motion norm, affine endpoint intervals and interpolation-adjusted
inner threshold are immutable query-local values, rebuilt for every advancement
fraction and every terminal candidate scan. Only these invariants are reused across
triangles; each inspected triangle retains its own finite, nondegeneracy, separation
norm and six support checks. No value crosses a query or generation boundary, and
the stronger terminal physical-prefix proof remains independent and mandatory.
The ordinary and terminal predicates and exhaustive reference share this rule.
It corrects false zero-time contacts that discarded nonzero remaining sphere
motion while velocity accumulated. Historical invalid trajectory hashes remain
historical; this is not a relabeling of their timing evidence.

Coincident-endpoint translating sweeps that would otherwise exhaust at least the
64 default advancement iterations may attempt a bounded terminal certificate.
Face and separating-support proofs use outward-rounded interval arithmetic.
A final fixed set of face/edge/vertex proposals may also resolve a prior failure
with the original ordered floating-point contact predicate and a separately
certified nonpenetrating prefix. Such a contact is within the existing query's
skin semantics; it is not a claim of earliest skin-entry time or an interval
upper bound for the real-valued contact distance. The terminal fallback itself
does not replace a successful ordinary-sweep return. Every additional triangle check is charged to the same hard
triangle ceiling; there are no additional advancement iterations. Ambiguity,
nonfinite geometry, unavailable proof or work exhaustion still fails closed.
These paths use stack/value scratch and do not create a second collision surface,
solver, streaming request or publication authority.

The separately specified [horizontal walking policy H1](../../docs/architecture/horizontal-walking-policy.md)
is proposed and not active. It defines DEFAULT-only whole-motion scheduling for
an internal horizontal walker query; it does not change ordinary Sweep, its
exhaustive oracle or the point-terminal rules above. Activation requires its
explicit reference, resource and movement-regression gates.

A retained lease may query an older revision for diagnostics. That does not
admit player movement. Disposal prevents subsequent queries, and a query holds
the lease lock throughout its read so plan data cannot be released mid-query.

## Fixed-step host sequence

1. Complete the C01 mask, commit, matching frame acknowledgement and later
   BeginTick handshake. Diagnostic mesh readiness alone cannot release motion.
2. At the finalized BeginTick, call `TryPlanMovement` with the committed player
   pose and this tick's forward/right input. The first accepted call can establish
   a non-penetrating spawn. The returned draft is an unforgeable proposal; no
   authoritative root has changed yet. Paused/faulted/stopped worlds reject it.
3. Reserve bounded semantic evidence when preparing movement. A permit-backed
   MovementCommit/MovementRejected record retains the originating BeginTick stamp, input, prior pose, result,
   complete terrain/view identity and finalized outcome/stamp. A pending outcome
   cannot be handed off. The attempt stamp is preserved separately from the nullable committed outcome stamp, including rejection. A full journal stops this epoch before any pose swap;
   the separate terminal cell remains available. Revocation before a swap and
   Stop after a swap cannot erase or mislabel the eventual record.
4. Seal the same tick's CommitResults and call `TryPrepareMovement`, supplying
   the ordinary gameplay root and batch dispositions if applicable. Core
   finalization atomically publishes `VolumeWorldRoot.Player` with that state and
   the same terrain. `WithState` preserves the player. Observe the committed
   barrier before advancing the next tick, as for any Core publication.
5. A view/rebase, root/generation change, wrong tick, stale supplied pose or Stop
   rejects/revokes the proposal. Failed queries preserve the last pose and discard
   only this tick's movement. They never queue movement for later replay.

The walker uses the existing 60 Hz, 4 m/s, 0.25 m-radius, 1.7 m-height and radial
9.81 m/s² defaults. It checks initial clearance, current support, the full lateral
sweep, destination support and gravity/ceiling contact under one shared work
budget. Walkable contact is within 45 degrees of radial up. Steeper contacts and walls stop the lateral component conservatively while known-covered gravity still integrates. Body endpoints change continuously with
radial orientation; support-plane transport is included in that finite sweep.
A movement through the planet center is rejected rather than flipping the body. The final reconstructed capsule is revalidated after a partial contact.
`TryPlanMovementInWater` replaces gravity with a radial speed that the host sets for the step, up to 60 m/s. Everything
else is the exact walking step: collision, budget, static obstacles and publication. The record keeps the speed in
`VerticalSpeed`. A rising body follows walls and overhangs, and a horizontal slide along a steep wall keeps its depth. The host decides where water is, and works out buoyancy, drag and swimming speed.
The API does not implement rigid bodies, step climbing, wall sliding or jumping.

A terrain replacement carries the committed player and must pass initial capsule
clearance before Core publication. A replacement that embeds the player fails
without replacing the old root. D01 owns edit transaction policy and D02 owns the
checkpoint encoding; C03 owns actual GPU frame evidence. The old radial walker
remains for WP08/09 consumers until their WP11 migration, but C02 does not use its
single-height surface interface.

## Verification

Run `dotnet test tests/Groundwork.Voxels.Tests/Groundwork.Voxels.Tests.csproj -c Release`
or `./scripts/Verify-Bootstrap.ps1` for the complete shipping graph and CI filters.
`VolumeCollisionTests` covers multi-hit cavity rays, finite high-speed sweeps,
wall/roof contact, a solid between capsule endpoints, tangency, budgets, unknown
coverage, all twelve canonical chart edges/eight corners with mixed-LOD plans,
retained queries across rebase, Core-only pose mutation, stale drafts, view/stop
revocation, gentle/steep slopes, airborne wall gravity, final off-axis landing
clearance, journal saturation, outcome handoff ordering, invalid-preparation retry,
sub-ULP boundary radii and edit replacement veto. The seam tests position a real
2:1 boundary at each canonical edge/corner and assert transition ray/sphere hits,
both ray directions, finite capsule contact, an immutable changed field revision,
movement hold and re-admission. They do not implement D01 edit transactions.

The warmed-query smoke records environment, 64 samples, p50/p95/p99 and managed
allocation bytes in its TRX output. This is a portable correctness/overhead probe;
Q01/Q02 still own production capacity, larger terrain routes and cross-module
edited/save/renderer qualification. C02 introduces no native rendering changes.

Local baseline (2026-11-11, Release, SDK 10.0.403/runtime 10.0.14): Windows
10.0.26300, Intel Core Ultra 9 285HX, 24 logical processors, 68,137,205,760 bytes
physical RAM. On the 14,720-triangle planar fixture, 16 warmups + 64 finite sphere
queries measured p50 2.7589 ms, p95 2.8327 ms, p99/max 2.8590 ms and 0 managed
allocation bytes for the warmed measured loop. This establishes the first C02
local comparison baseline; the former radial query is not a volumetric solver
and is not a valid like-for-like baseline. These figures do not qualify 60 Hz
production capacity or the absent 8-core/32-GiB reference machine. TRX stdout
from `QuerySmokeReportsLatencyAndManagedAllocations` contains each rerun's values.

## Bounded sphere contact-response proposals

The existing loose-sphere kernel may request eight caller-stack contact proposals
from its first ordinary query. They contain original normalized feature normals
and ordinal identities from that query's already charged triangle inspections;
there is no second scan, extra query or averaged normal. Each advancement resets
the proposals. An ordinary ContactDistance/AdvanceTolerance return marks them
available at that exact fraction. SkinContactCertificate may also collect them
in its existing final candidate scan, after the unchanged prefix proof and charged
candidate distance inspection. Each candidate resets the sidecar, and only the
unchanged successful return confirms the actual returned fraction; no old
iteration proposals, new scan, query or TOI are used. Face/Separated certificates
and failed scans provide no usable sidecar. Collision nonce, complete terrain/view identity, exact
capsule/radius/displacement bits, limits and fraction bind consumer use to the
actual query. Public nearest normal, transition tie order and logical test charges
are unchanged. Existing pruning may omit features: this is not a completeness
certificate. Approximate duplicate suppression keeps an original normal and is
solely proposal selection; dropped/capped proposals are visible in diagnostics.

The same impulse/friction equations process the public primary normal first,
then distinct original proposals in deterministic inspection order, rechecking
inward velocity after each impulse. Support selection and ground resistance,
restitution, spin and sleep integration remain in the one existing kernel. No
proposal grants movement. Its second ordinary sweep must authorize any remaining
nonzero displacement. A Clear result consumes all remaining time; an exactly
zero rounded displacement can finish stationary time without another query or an
epsilon allowance. Two contacts leaving nonzero unverified residual motion now
return BudgetExceeded and the entire original state instead of committing
gravity/velocity/orientation while silently dropping time. The two-query cap,
query budgets, geometry, skin and Core/Fleet publication authority remain unchanged.
This bug correction changes subsequent physical trajectories; historical reports
and snapshot hashes remain at their original source identities and are not rewritten.
