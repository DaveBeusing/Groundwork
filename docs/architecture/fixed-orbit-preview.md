# Fixed-resolution orbital rendering preview

Refs [Groundwork #212](https://github.com/DaveBeusing/Groundwork/issues/212),
[roadmap #210](https://github.com/DaveBeusing/Groundwork/issues/210) and
[WYU #114](https://github.com/DaveBeusing/wyu/issues/114).

## Integration baseline

The preparation baseline on 5 December 2026 is Groundwork `dabddbbe35cb520e17c6e99902ad2dabd5c99331` and WYU `a7211839cb333517ba9fdd31aa25713d66f19162`.
Remote `origin/master` exists and is both the default and PR target. Its required
Windows [build/package check](https://github.com/DaveBeusing/Groundwork/actions/runs/47330351087)
passed. This freezes a source comparison, not a new qualified installed package.

- [#220](https://github.com/DaveBeusing/Groundwork/pull/220) already merged the
  96 fixed-resolution groups, separate marker and opt-in CPU horizon path.
  Later immutable bounds, radius reduction, whole-bounds rejection, shared
  visibility preparation and index binding optimizations remain in place.
- [#271](https://github.com/DaveBeusing/Groundwork/pull/271) merged as `831be72`;
  #272/#273 are also included. Keep the existing pass-plan cache and its complete
  key/live-binding validation. Their component measurements in the
  [Package G handover](../handovers/package-g-handover.md) are not additive frame gains.
- [#201](https://github.com/DaveBeusing/Groundwork/pull/201) remains a draft;
  its opt-in native Present markers already arrived through merged #208.
  Do not cherry-pick or reimplement that patch. No unresolved GitHub review
  threads were returned for #201/#220/#271 at this check.
- [WYU #117](https://github.com/DaveBeusing/wyu/pull/117) is merged. Its original
  `0.1.0-dev.46541171743.1` package and scoped evidence are historical.
  Current WYU consumes eleven modules from verified immutable master package
  `0.1.0-dev.47330351087.1`, engine source `dabddbbe`. This later pin does not
  transfer historical installed qualification to a new candidate.
- [#274](https://github.com/DaveBeusing/Groundwork/pull/274) already integrated
  the immutable geometric closure certificate; retain it rather than add another
  shell system. It deliberately does not establish current-world opacity.
- WYU [#138](https://github.com/DaveBeusing/wyu/pull/138), integrated at `a721183`,
  records the complete R09 comparison as **CHANGES REQUIRED**: 134.6177 ms and
  72.4709 ms exceed the unchanged 50 ms gate. The parallel correction owns this
  blocker; this work neither changes nor waives it.

## Geometric admission

`CreateFixedOrbital(..., enableHorizonCulling: true)` now also requires an
exact geometric closure certificate before retaining the existing shell radii.
The certificate examines only the copied immutable tile meshes at creation.
It checks strict outward radial triangle orientation and exactly two opposite
uses of every position edge. Sorting fixed-size scratch avoids unbounded hash
collision behavior. There is no tolerance welding: an uncertain seam fails open.

A closed oriented triangle cycle with positive radial orientation has positive
integer winding about the centre. The existing inner-radius bound is disjoint
from every triangle; the ball therefore remains inside the enclosing shell.
Unmatched edges, duplicate faces, nonmanifold edges, reversed or degenerate
triangles and unsafe orientation cannot certify a shell. They retain all groups
with horizon rejection disabled. The marker is excluded from certification and
remains horizon-exempt. The caller must still establish opacity and that these
are the complete drawn geometry for the current planet revision.

Scratch is bounded by the fixed 49,152 triangles: 147,456 edge records, used only
for explicit horizon admission. No per-frame sorting, new native allocation,
fence, shader, mutable revision cache or change to terrain/collision authority is
introduced. Mutable replacement still rejects fixed orbital regions. A rebuilt
or destructively edited snapshot must independently pass admission; an older
region cannot supply its certificate to it. A changed material/opacity contract
must disable the caller opt-in. Creation must remain outside protected tick work.

## Qualification and delivery boundary

Targeted portable and native results for the delivered snapshot are recorded in
its PR. These establish their tested scope only. No new frame-time, installed
display, GPU-memory or production performance result is claimed here.

Before a new preview consumer pin, require successful targeted correctness,
independent code/security review, required CI and branch reconciliation. Publish
an immutable verified master archive under ADR-0006, then pin that exact archive
and regenerate the affected WYU lockfiles. The existing default stays unchanged;
label the affected feature opt-in and unqualified under ADR-0011.

Production/default activation still needs the applicable installed equal-quality
baseline/grouped-only/grouped+horizon comparison, fixed seeds and views, raw
five paired 2,000-frame runs per applicable phase, triangle/draw counts,
CPU/GPU p95/p99, uploads, resident/retained/overlap memory, R09 protected work,
extreme relief, edits, rebase, cuts, ascent and landing. Keep native Present and
physical display endpoints separate. Preserve historical failed runs and scoped
owner exceptions; do not extend them to this candidate. Preview integration
alone does not release the #226 implementation dependency.

## Three reference paths and current preparation gaps

| Path | CPU visibility | Geometry and authority |
| --- | --- | --- |
| A | Existing two-mesh path, unchanged coarse behavior | Existing canonical fixed-resolution sampling/materials and voxel collision authority |
| B | 96 immutable groups plus separate marker; no per-group view-frustum or horizon rejection | Exactly the same indexed corners, materials and fixed quality as A |
| C | 96 groups plus marker; conservative view-frustum and, only with valid current-world proof, horizon rejection | Same geometry/quality and collision authority |

The existing `enableHorizonCulling:false` API alone is not B: it retains
per-group frustum rejection. The new explicit four-argument
`CreateFixedOrbital(..., enableHorizonCulling:false, enableFrustumCulling:false)`
prepares B while retaining the existing three-argument ABI/default. Its policy is
immutable with the geometry; recording-local visibility and pass-plan binding
caches cannot reuse a differently configured geometry. Only view-frustum
rejection is bypassed; damage/scissor clipping and shadows retain their current
contracts. Fixed-function GPU clipping is not a quality change or CPU group
visibility decision.

This addition is an unmerged source candidate. WYU's existing verified package
does not expose it. Do not label its legacy `grouped` mode as uncullable B, use a
local project reference, manufacture package coordinates, or claim a verified
new master archive before separately authorized integration and producer checks.

A geometric closure certificate proves only the immutable drawn mesh. It cannot
establish opacity of a destructively edited canonical world, tunnels, damaged
coverage or a stale terrain revision. Current WYU has no authoritative global
opaque-volume certificate producer; its actual-world horizon request must fail
open. Synthetic immutable-shell probes can test positive admission, but must not
be reported as current-world proof. Stable world, geometry generation,
terrain/edit revision, view epoch, complete bounds/coverage and material opacity
must match the admitted cut. Unknown/stale information, openings and destructive
changes invalidate admission before rejection. A generic boolean or nominal
planet radius is not such evidence.

Portable checks and a prepared route plan are **not installed acceptance**.
The baseline still needs the corrected immutable master package, matching WYU
pin/locks, an authoritative current-world proof producer for actual C, complete
phase collectors and approved R09 evidence. No complete installed campaign starts
before those prerequisites pass. CPU/GPU p95 must not regress; p99 is at most
+2% separately per phase; require >=20% fewer submitted triangles in declared
Orbit views and zero false rejection, visual regression or added normal-route
holds. Five paired 2,000-frame runs apply. Triangle reduction of 40â€“50% and 10%
Orbit GPU improvement are stretch goals only.

The old held-view sampler is bounded to 400â€“1000 frames at three views and its
Present receipt is not CPU execution, GPU timing or physical display latency.
The prepared WYU matrix must expose missing collectors/metrics as unavailable,
not synthesize zeroes or relabel those receipts. Surface, ascent, horizon, orbit,
return, landing, extreme relief, rapid turns, cuts, edits, rebases, upload pressure,
handoff and recovery need separate declared fixtures. Preserve every failed,
interrupted or excluded attempt and the existing R09/landform controls.

## Portable preparation checks

The candidate's targeted SDK 10.0.403 Release checks pass 30 cases: 12 fixed-region
admission/default/parity cases, eight actual backend policy/frustum predicate
cases without device creation, and ten horizon/radius/cone regression cases.
The affected builds report zero warnings/errors. Existing shader bytecode
validation is compilation evidence, not a native rendering or GPU result.
Local native/hardware, timing, installed A/B/C and display checks are NOT RUN
in this mission; no shared measurement window or protected runtime is used.
Required PR CI and independent code/architecture/security review remain the
integration gates, separate from the blocked installed qualification.


## Revision-bound solid-core prerequisite

The recovery candidate adds `VolumeStreamingLease.TryGetSolidCoreCertificate` for known V1/V2/V3 generators. Request it explicitly outside protected work on an already retained, committed lease. The lease stays charged throughout the bounded overlay scan; a root reference alone cannot retain the edit snapshot. The immutable certificate binds the complete descriptor and publication, including the plan's edit digest, revision, generation, view and renderer epoch. `OverlaySha256` exposes the exact density and material overlay digest. Unknown sources, uncommitted publications and nonpositive safe radii fail open. No source/overlay arrays are retained in the certificate.

The bound includes the lowest landform elevation, maximum cave depth, connected valley/cut relief, density rounding and a full interpolation-cell diagonal. Every final non-solid edit vertex reduces the bound; a central opening can make the proof unavailable. Refilling an edit is evaluated from the final immutable overlay. This proves a solid canonical core only: material opacity, drawn coverage and current-publication admission are independent obligations. A certificate for an old revision remains old even after its lease is released.

Before C admission, compare `certificate.Matches(descriptor, currentPublication)` at the actual admission cut and separately establish opaque material policy and complete drawn coverage. Pass its radius in mesh-space units to `RenderMeshRegion.CreateFixedOrbital(..., guaranteedOpaqueRadius: radius)`. That overload uses the smaller of the proven world radius and geometric inner radius; it never replaces the outer shell bound used for camera/near-plane safety. Invalid radii disable horizon rejection. Current camera cuts, rebase and near-plane checks remain recording-local.

This engine capability does not activate WYU C. The current consumer pin predates it; a verified successor package, reviewed client admission at publication boundaries, full capture adapters, accepted R09 and installed equal-quality evidence are still required. #212 and DaveBeusing/wyu#114 remain open; #226 runtime remains NO-GO.


## Per-frame proof invalidation

`RenderScene.SuppressOrbitalHorizon` only disables an immutable region's existing horizon capability. It cannot grant opacity or enable culling on an uncertified region. The recording-time visibility and damage predicates both honor it; camera/frustum, shadow, marker and resource/fence ownership remain unchanged. Changing the flag invalidates retained atlas damage reuse and forces a complete color refresh, without geometry replacement or new mesh residency.

The caller binds its exact source publication separately from the destination renderer epoch and checks that source at each submission cut. When proof becomes stale/unknown, submit the same geometry with suppression instead of restarting the renderer or holding movement. Record requested mode, static region capability and effective frame admission separately; a suppressed frame is not C evidence. Default A/B routes retain their original frame and avoid current-world proof work.

Targeted validation of this disable-only capability: seven portable recording-policy cases passed, including frame equality/cache keys and unchanged frustum decisions. Two actual WARP/NVIDIA pixel/depth readbacks passed with zero skips, proving full retained-color refresh on suppression/readmission while native mesh identity, live buffer count and charged bytes stay unchanged. These are native correctness checks, not installed C acceptance or a performance result.

## Normal-cone group rejection (#212)

`CreateFixedOrbital(..., guaranteedOpaqueRadius, enableNormalConeCulling: true)` adds an unqualified opt-in rejection of back-facing groups. At upload each group stores a cone around the winding normals of its exact translated float positions (axis: normalized sum of unit normals; half-angle: widest normal, inflated by `1e-9`). Exactly degenerate triangles are skipped; a nonfinite position or a cone of about 90° or more leaves the group without a cone. Per frame the group is rejected only if `axis·v + sin(half-angle)·|v| < −margin` for v from all eight bounds corners to the eye; that function is convex in the point, so the corners bound the whole box.

The test acts only in a frame whose horizon is admitted. That admission already proves a closed, outward, opaque shell with the eye and near plane outside it, and seen from outside such a shell every back-facing triangle lies behind a front-facing part of it. The marker never has a cone. The test runs first (cheapest), then frustum, then horizon. Native capture records it as `BackFacingRejected` with `NormalConeEnabled`; regions created without the flag behave exactly as before.

Portable evidence: a 96-tile relief cube-sphere, 200 views at 1.15–40 radii, zero false rejections against a per-triangle oracle; 6–23 % fewer submitted triangles than horizon-only (17–23 % from 1.5 radii outward). The installed 1080p A/B/A/C with CPU/GPU p95/p99 (≥ 20 % fewer triangles, ≤ +2 % p99) remains open on the Windows reference machine.
