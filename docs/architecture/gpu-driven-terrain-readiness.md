# GPU-driven terrain readiness

Refs [#210](https://github.com/DaveBeusing/Groundwork/issues/210),
[#212](https://github.com/DaveBeusing/Groundwork/issues/212),
[#226](https://github.com/DaveBeusing/Groundwork/issues/226) and
[WYU #114](https://github.com/DaveBeusing/wyu/issues/114).

## Audited baseline and integration

The source audit covers Groundwork `master`
`dabddbbe35cb520e17c6e99902ad2dabd5c99331` on 5 December 2026, paired with WYU `a7211839cb333517ba9fdd31aa25713d66f19162`.
This is a source comparison baseline, not a frozen installed candidate.
Both the actual default branch and the integration target are `master`.

- [#220](https://github.com/DaveBeusing/Groundwork/pull/220) merged as
  `b217fa5814724c3f4308d0e12dcf81d160623ae4`: the fixed 96-tile CPU/grouped/horizon
  preview already exists. Do not implement that path again.
- [WYU #117](https://github.com/DaveBeusing/wyu/pull/117) is merged; its original
  `0.1.0-dev.46541171743.1` evidence remains historical. Current WYU pins eleven
  verified modules at `0.1.0-dev.47330351087.1` from `dabddbbe`. A new source
  correction still requires authorized integration and its own immutable package.
- [#274](https://github.com/DaveBeusing/Groundwork/pull/274) added geometric
  closure proof. It does not certify canonical destructive-world opacity.
- The full R09 comparison integrated by WYU #138 remains **CHANGES REQUIRED**;
  its retained 134.6177/72.4709 ms observations exceed 50 ms. No waiver or
  correction is introduced by this preparation.
- [#271](https://github.com/DaveBeusing/Groundwork/pull/271),
  [#272](https://github.com/DaveBeusing/Groundwork/pull/272) and
  [#273](https://github.com/DaveBeusing/Groundwork/pull/273) are merged. Retain
  their pass-plan cache, mesh-bound reuse and Direct aerosol work.
- [#201](https://github.com/DaveBeusing/Groundwork/pull/201) remains a measurement
  draft; [#208](https://github.com/DaveBeusing/Groundwork/pull/208) already
  integrated its native Present markers. Do not duplicate or merge that code
  into a second implementation.

## Current capabilities and gaps

| Area | Audited implementation | Remaining #226 work |
| --- | --- | --- |
| Compute and UAV | [Sky Lookup](../../src/Groundwork.Rendering.D3D12/GpuSkyLookup.cs) and [Atlas Prefilter](../../src/Groundwork.Rendering.D3D12/GpuSkyAtlasPrefilter.cs) create compute PSOs, dispatch on the direct queue and transition UAV textures. | Terrain visibility kernels and equivalence to the conservative CPU oracle are absent. Existing sky compute is not terrain qualification. |
| Geometry | [GpuMeshGeometry](../../src/Groundwork.Rendering.D3D12/GpuMeshGeometry.cs) packs geometry, binds shared index storage and selects `FirstIndex`; CPU bounds and visibility are already available. | Persistent scene entries, stable IDs/generations, revision-driven changed ranges and GPU metadata are absent. Reuse existing storage and ownership where applicable. |
| Indirect submission | Terrain and [props](../../src/Groundwork.Rendering.D3D12/GpuProps.cs) use direct indexed draws. | No command signature, `ExecuteIndirect`, terrain argument/count buffers or overflow fallback is implemented. Coordinate shared infrastructure with #214. |
| Pass contracts | [Portable resources](../../src/Groundwork.Rendering/Passes/RenderResourceDescriptor.cs), [validator](../../src/Groundwork.Rendering/Passes/RenderPlanValidator.cs) and [native pass plan](../../src/Groundwork.Rendering.D3D12/GpuPassPlan.cs) describe current rendering. | Portable usage/state and validation do not yet express UAV writes or indirect-argument consumption. Add explicit initialization, dependency, hazard and state tests before using those resources. |
| Capability and path choice | [GpuDevice](../../src/Groundwork.Rendering.D3D12/GpuDevice.cs) and sky/texture paths query their specific features. | No qualified terrain workload profile, measured break-even threshold or terrain path-selection telemetry exists. Sky capability detection is insufficient. |
| Custody | [Owner](../../src/Groundwork.Rendering.D3D12/D3D12RenderOwner.cs), [retirement](../../src/Groundwork.Rendering.D3D12/GpuRetirement.cs) and [swap chain](../../src/Groundwork.Rendering.D3D12/WindowsSwapChain.cs) retain existing submission/Present ownership. | Extend these contracts to new buffers/signatures; do not introduce separate fence authority. |

## Evidence scope and start condition

#220 records 37.5–41.7% fewer submitted terrain triangles in three declared RTX
views. Those observations do not establish a universal reduction. Its installed
history also retains grouped-only near-landing CPU p99 **+3.584%**, and an
owner-approved one-time Horizon allowance up to **+1% p95**. The Horizon
allowance does not qualify grouped-only mode or future candidates. Preserve the
original raw results, failed attempts and scope of each acceptance in #220.

The opt-in preview integration has occurred. New preview candidates still need
targeted correctness, required CI, review, branch integration and immutable
provenance under [ADR-0006](../adr/ADR-0006-packaging-release.md) and
[ADR-0011](../adr/ADR-0011-reference-measurement-policy.md). Preserve the current
default and fail open when the shell proof, bounds, view or revision is unsafe.

**#226 runtime implementation remains blocked on a qualified fixed-resolution
reference for #212 / WYU #114.** A preview merge, this source audit, the historical
triangle results and the scoped exception do not satisfy that dependency.
Independent design/audit preparation does not activate a GPU path. Apply
[ADR-0012](../adr/ADR-0012-gpu-driven-planetary-terrain.md); no performance or
production/default-activation qualification is claimed here.

## Freeze the next reference candidate

Record exact engine/base and WYU SHAs, producer CI, immutable package version and
archive hash, regenerated consumer lockfiles, installer/payload hashes, fixture,
seed, camera/route, feature flags, resolution, refresh/presentation mode, hardware,
driver, warm-ups, complete pairs and every failed/interrupted attempt. Installed
verification must consume that exact package; current source alone is insufficient.

Keep CPU receipt/handoff, native DXGI Present/QPC, GPU timestamps and measured
physical display endpoints separate. [Native Present markers](../../src/Groundwork.Rendering.D3D12/D3D12NativePresentTrace.cs)
identify calls; they do not prove physical scanout. Capture resident/retained
backing, uploads and protected Movement/FirstEdit/Recovery evidence on the same
candidate. Keep existing R09 and per-feature limits.

## Subsequent bounded implementation and qualification

After the prerequisite is recorded, compare two-mesh baseline, grouped without
culling, grouped CPU horizon, compute visibility and indexed indirect separately
at equal sampling, resolution and quality. Preserve CPU indexed fallback. Use the
applicable paired five 2,000-frame protocol, per-phase CPU/GPU p95/p99, submitted
triangles/draws, compute/barrier costs, uploads, residency and installed endpoints.
Require the #212/#226 limits and zero false rejection, visual regression or new
holds; record go/no-go and measured break-even rather than speculative gains.

Future scene data must retain stable identity plus generation/revision, bounded
capacity and changed-range updates. Install only at authorized owner frame
boundaries with ready compatible resources. Keep conservative CPU visibility as
oracle; stale proofs, destructive openings, unsafe bounds, cuts and rebases must
fail open. Define bounded argument/count overflow coverage and retirement before
admission; preserve post-execution signal-failure quarantine and distinct draw
and post-Present fences. No per-frame visibility readback or blocking wait.

Test capability denial, stale generations/revisions, overflow, pressure, camera
cuts, rebase, held/failed fences and device recovery. Existing
[portable horizon tests](../../tests/Groundwork.Rendering.Tests/OrbitalHorizonTests.cs)
and [native orbital tests](../../tests/Groundwork.Rendering.D3D12.Tests/OrbitalAtlasFusionTests.cs)
are useful controls, not evidence for unimplemented compute/indirect behavior.
Stress 96/1536/24576 groups only within approved budgets. Optional meshlets and
adaptive LOD retain their separate measured-need and qualification decisions.

## Minimal shared GPU Scene data requirements for #226 and #214

This is interface analysis under approved ADR-0012 Option B, not a new runtime,
portable resource state or submission implementation. Coordinate reusable
primitives with #214 without transferring WP16-specific activation gates.

| Contract | Required applicability / existing reuse |
| --- | --- |
| Stable group ID | Canonical world/recipe/tile identity and generation, independent of camera, floating origin and temporary packed offsets. Current 96-array ordering alone is not a persistent cross-revision ID. Reuse slot-generation identity conventions. |
| Packed geometry | Generation, checked vertex/index ranges, index format/topology, material reference and fixed quality/recipe identity. Reuse `GpuMeshGeometry` packing/index ownership; do not create a duplicate resource pipeline. |
| Bounds / occluder certificate | Conservative finite bounds plus world, mesh generation, terrain/edit revision, material/opacity policy and proof validity. Geometric closure alone is insufficient for destructive-world opacity. Unknown, incomplete, stale or opened coverage disables horizon rejection. |
| Revision updates | Immutable frame cut, bounded changed ranges, explicit invalidation before changed coverage, and rejection of stale world/epoch/generation completions. Reuse `RenderResourceId` and `PropPublication` patterns without importing prop gameplay ownership. |
| Visibility inputs | Canonical double camera/origin, checked finite camera-relative conversion, frustum, planet transform and matching proof revision. Cuts/rebases cannot inherit unsafe cached visibility. CPU reference/oracle remains available. |
| Capability selection | Groundwork owns qualified capability/workload profile and measured break-even; WYU supplies scene/quality. Missing profile retains CPU/indexed fallback. Authorized ready frame-boundary switches, bounded dwell/hysteresis; no instantaneous autotuning. |
| Custody / retirement | Existing serialized render owner/direct queue, precharged bounded buffers/overlap, copy/draw/post-Present fences, safe retirement and signal-failure quarantine. No second fence authority or protected-work wait. |
| Future compute/indirect declarations | Explicit UAV-write and indirect-argument usage/state, initialization, dependencies, hazards, barriers and bounded overflow coverage. Portable declarations/pure validation are now owner-approved as recorded below; native use remains later gated work. |

**GO:** portable conservative-reference correction, package-backed consumer
checks, deterministic fixture/protocol preparation and this interface audit.
**NO-GO:** #226 runtime implementation, GPU Scene, compute terrain culling,
ExecuteIndirect, meshlets, adaptive LOD or default activation. Reasons: fixed
reference installed gates are not accepted; R09 remains blocked; actual-world C
lacks a trusted opacity proof; B package availability is cleared as recorded below;
full phase-specific collectors/installed visual/display results are missing.

Record the qualified fixed-resolution reference before #226 implementation.
Then retain separate measured decisions for compute/indirect, optional #227 and
#218/WYU #115. A recorded later no-go can retain the fastest qualified predecessor;
absence of a decision cannot silently unblock adaptive work. Existing native
Present markers do not establish physical display latency. Historical scoped
p95 exceptions and #220 triangle observations do not weaken the current gates.

## Shared contract checkpoint · 6 December 2026

The audited baseline and earlier package statements above are historical. Current
Groundwork master is `5a20da3999bf7ca90e5122f489187f0e31f7f493`; WYU master is
`a3000b061dacfb2730f7e9f727412a923880f3e6`. Both default/target branches are master.
PR #289 is merged. Issue #226 records **PASSED** B availability: immutable
`0.1.0-dev.47511523128.1` from engine `915cdde64c62f0c9349320851f7fece8c27ee853`,
consumed through WYU #141 (`55f7991941e621fd357674f77890246aa4f64ab2`).
This clears package availability only, not installed qualification. R09, trusted
current-world C opacity and full capture/installed evidence remain blockers.

The [shared G01–G03 contract](shared-gpu-scene-contract.md) specifies IDs, explicit
GPU layouts, packed-view-compatible geometry, hierarchy, revision deltas,
capabilities, overflow and future pass hazards together. Its isolated executable
design vectors are not a production GPU Scene, portable resource-state API
extension, meshlet construction or adaptive implementation. Those remain subject
to the existing later-approved-work and runtime start conditions above. No gate
waiver, native qualification or default activation is introduced.

## Approved portable API scope · 6 December 2026

After #291 merged as 0beac514c1705d344b9464252fe051eaba4c2a42, the owner
approved its narrow amendment: UAV, bounded dispatch and indirect-argument
declarations with pure validation may be implemented before fixed-reference
qualification. This supersedes earlier portable-only deferral wording; it does not
change #226/#214 runtime starts, #227/#218 decisions, R09 or installed/default
qualification. New declarations need explicit portable capability opt-in; the
existing native caller retains legacy validation. No shader, command recording,
GPU Scene, native resource, fence or package activation is authorized here.

## Start-condition recheck · 6 December 2026

Checked default/target master: Groundwork
60d6d12cb62238e1f0206bb72f9cef14e1a3d22f and WYU
e21566db2e8fe95a037bb4ed469c82b22d31d346. Both repositories have master.
Merged #293 supplies the approved portable declarations/validator. Merged #292 /
WYU #143 supply solid-density core proof and R09 diagnostic prerequisites; they
do not establish the qualified fixed-resolution reference required by #226.

**NO-GO remains:** #226 scene/compute/indirect runtime, #227 meshlet construction
and #218 adaptive runtime. Historical 134.6177/72.4709 ms R09 violations remain
unresolved; scoped source-overlay flights did not reproduce or causally correct
them. Live current-world C admission is still Recovery work, alongside the exact
successor-package handoff, complete phase capture and installed acceptance.
The successful [60d6d12 producer](https://github.com/DaveBeusing/Groundwork/actions/runs/47648816107)
is source/build evidence, not installed qualification or a gate waiver.

The next admitted step stays inside #293's pure validation scope: exact UAV hazard
requirements, read-to-write semantics, disjoint mip exclusions, deduplication,
determinism and the existing 512-access declaration ceiling. No generic transition
planner or native barrier execution is added. Recovery retains ownership of
RenderFrame/RenderScene, GpuMeshGeometry and GpuAtlasBackgroundReuse; no native
measurement slot or reference campaign is claimed by this checkpoint.
