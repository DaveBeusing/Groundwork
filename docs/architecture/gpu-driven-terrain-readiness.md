# GPU-driven terrain readiness

Refs [#210](https://github.com/DaveBeusing/Groundwork/issues/210),
[#212](https://github.com/DaveBeusing/Groundwork/issues/212),
[#226](https://github.com/DaveBeusing/Groundwork/issues/226) and
[WYU #114](https://github.com/DaveBeusing/wyu/issues/114).

## Audited baseline and integration

The source audit covers Groundwork `master`
`aeb7fc449357c718e4803bc4973703e50c8ffc6a` on 3 December 2026.
This is a source comparison baseline, not a frozen installed candidate.
Both the actual default branch and the integration target are `master`.

- [#220](https://github.com/DaveBeusing/Groundwork/pull/220) merged as
  `b217fa5814724c3f4308d0e12dcf81d160623ae4`: the fixed 96-tile CPU/grouped/horizon
  preview already exists. Do not implement that path again.
- [WYU #117](https://github.com/DaveBeusing/wyu/pull/117) is merged and pins
  `0.1.0-dev.46541171743.1`. That historical package does not identify a new
  candidate built from the audited source baseline.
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
