# ADR-0012 · GPU-driven planetary terrain rendering

**Status:** Option B approved by the owner on 2026-11-30; repository integration remains subject to review and required checks. Implementation and production activation remain gated by measured outcomes.

## Context and decision

WYU is the practical reference for Groundwork's reusable rendering capabilities. Extend the existing D3D12 render-pass and resource custody contracts (ADR-0008), residency (ADR-0010) and measurement policy (ADR-0011). Do not build a speculative universal renderer or change authoritative voxel sampling, collision, saves or gameplay ownership.

The delivery sequence is fixed-resolution grouped terrain and CPU visibility, compute visibility, indexed indirect submission, optional meshlets, and adaptive LOD. The selected Option B is an incremental shared GPU Scene, initially implemented only for orbital terrain in #226. Its minimal reusable data model stores stable IDs, packed geometry references, bounds, material references and revision metadata. WP16 props (#214), voxel chunks, vegetation, construction, asteroids and spacecraft may reuse or extend the infrastructure only when concrete WYU requirements and profiling justify it. Neither a terrain-only duplicate pipeline nor a wholesale GPU-driven renderer rewrite is selected. Update only changed ranges; retain resource ownership, bounded capacity and fence-safe retirement. Keep CPU visibility as reference and fallback. Select the fastest qualified path; no technology is mandatory for activation.


## Performance-first consolidation · 5 December 2026

Design the common scene, resource, visibility and geometry contracts for orbital terrain, WP16 props/vegetation, meshlet-compatible geometry and adaptive LOD together, as described in the [consolidated delivery plan](../architecture/performance-first-consolidation.md). Plan shared infrastructure once and pull forward independent design and already-authorized development. The staged runtime start conditions and measured activation decisions remain binding; #226 does not start runtime implementation before its qualified fixed reference. Keep separate terrain/prop gates, CPU oracle/fallback, current-world opacity proof, protected work and all qualification limits. This planning amendment does not qualify or activate any path.

## Isolated experimental admission approved on 12 December 2026

The Owner adopted the [isolated experimental amendment](../architecture/adr-0012-isolated-experiment-amendment.md) and its bounded [E0 qualification profile](../architecture/native-gpu-e0-profile.md). Native #226 tier E implementation may precede fixed-reference qualification solely in the dedicated test target under that profile. This is the exception to the earlier native implementation start wording and the later historical statement that the portable amendment was the sole admission change. Live preview integration, production/default activation and the independent #214 start gate remain unchanged. Actual dispatch requires recorded device/driver and a coordinated hardware window. No existing failed reference evidence or numeric limit is waived.

## Visibility and submission

Use conservative frustum and planet-horizon predicates in camera-relative coordinates. A horizon occluder is valid only when proven opaque for the current planet revision, including relief and destructive edits. Invalidate stale proofs and fail open on uncertain data, openings, camera cuts or unsafe bounds. Never infer opacity from nominal radius alone. Compare GPU results against a conservative CPU oracle.

Start compute dispatch on the graphics queue. Generate bounded indexed indirect arguments and counts, transition resources correctly, avoid per-frame CPU visibility readbacks and blocking waits. On overflow, preserve coverage using a safe bounded fallback; test lifetime, device loss and recovery. Evaluate simple generation versus compaction and wave intrinsics. Consider async compute, vertex pulling, shared index buffers and quantization only after measurements show benefit without quality loss.

## Rendering path selection

Owner-approved Option B (2026-11-30): capability- and workload-driven selection belongs to Groundwork; WYU supplies scene data and quality settings. Use qualified hardware/workload profiles, capability detection and measured break-even thresholds, not hard-coded speculative group counts. Default to the qualified CPU/indexed path when a profile is unavailable, unsupported or outside its envelope. Allow explicit diagnostic overrides without implying production qualification. Change paths only at authorized render-owner frame boundaries with ready resources, compatible view/revision, fence-safe retirement and bounded hysteresis/dwell to avoid oscillation. Never block protected content or introduce movement holds to switch; retain the valid predecessor or existing recovery policy. Do not continuously tune from instantaneous frame times. Mesh shaders require separate capability and workload qualification. Record selected path and reason in bounded telemetry; test capability denial, threshold crossings, pressure, camera cuts, rebase and device recovery. No new runtime implementation is implied by this decision.

## Meshlets and adaptive terrain

Evaluate meshoptimizer and optional mesh shader support; retain indexed rendering. Compare 64/64, 64/96, 64/126 and 128/128 vertex/triangle caps where supported, respecting winding, sidedness and edit revisions. Hi-Z is optional and must handle stale depth and camera cuts conservatively.

Use bounded cube-sphere hierarchy, projected screen-space error, hysteresis, neighbor seam stitching and ready-parent coverage until children are resident. Propagate edits across representations. Evaluate reusable patch topology, displacement and geomorphing only with canonical agreement; volumetric near field remains authoritative. Independent design can proceed while earlier stages qualify; activation requires recorded go/no-go decisions.

## Qualification

Fixed reference: at least 20% fewer submitted triangles in declared orbit views; no CPU/GPU p95 regression, p99 <= +2% separately per phase; zero false rejection, visual regression or added movement holds. Preserve R09 and approved feature budgets. Compare baseline, grouping, CPU culling, compute/indirect and optional meshlets separately. Use ADR-0011 and applicable paired five 2,000-frame runs, exact packages and installed WYU evidence. Report per-pass costs, barriers, draws, primitives, uploads, residency and display endpoint. Stress 96/1536/24576 groups and optionally 100k/1M instances only within approved budgets; determine break-even rather than mandate scale. Meshlets and LOD require measured benefit; no-go retains the qualified predecessor.

## Tracking and references

- Groundwork #210, #212, #214, #226, #227, #218; WYU #114, #121, #115.
- [Cesium horizon culling](https://cesium.com/blog/2013/04/25/horizon-culling/)
- [D3D12 ExecuteIndirect sample](https://learn.microsoft.com/en-us/samples/microsoft/directx-graphics-samples/d3d12-execute-indirect-sample-win32/)
- [meshoptimizer](https://github.com/zeux/meshoptimizer)
- [GPU-driven rendering pipelines](https://advances.realtimerendering.com/s2015/)
- [Nanite documentation](https://dev.epicgames.com/documentation/en-us/unreal-engine/nanite-virtualized-geometry-in-unreal-engine)

References inform candidate design, not proof of Groundwork performance or current backend support.

## Shared contract elaboration · 6 December 2026

The [G01–G03 contract](../architecture/shared-gpu-scene-contract.md) defines the
common identity, proposed GPU ABI, geometry addressing, bounded revision and
visibility/indirect obligations, adaptive coverage and residency handoffs. It
preserves the existing GpuMeshGeometry allocation/view model and render-owner
custody. Executable offline vectors validate design invariants only. Native/runtime implementations retain their existing start
gates; the later portable amendment below is the sole admission change; proposed layouts are not an installed or qualified ABI. G04–G06 interface requirements align with the counterpart source review of PR #290; concrete native schemas remain open. Meshlet and adaptive measured
decisions remain separate. This elaboration does not accept or activate a path.

## Portable declaration/validation admission · 6 December 2026

The owner approved the narrow amendment in the [shared contract](../architecture/shared-gpu-scene-contract.md):
portable UAV access, bounded dispatch and indirect-argument declarations with
pure validation may precede fixed-reference qualification. The existing
validation entry point remains legacy-only; explicit portable capabilities admit
the new declarations without native execution. This supersedes only earlier
portable-API deferral wording. All native/runtime, meshlet/adaptive, R09, custody
and installed/default qualification gates are unchanged.

## Risk-based development and qualification

Apply [RBLD](../../AGENTS.md) and ADR-0011 to implementation and review. Use bounded portable or authorized isolated experiments for individual hypotheses, integrate only within the existing admission conditions and defer complete reference campaigns to the applicable milestone or activation decision. Reuse still-valid independent results; do not repeat unrelated checks. This does not amend the explicit runtime start dependencies, E0 admission conditions, protected work, numeric limits, or release/default activation gates.

## Outcome-driven experimental decisions · 15 December 2026

Apply RBLD 2.0 Option B. Prioritize a measured bottleneck in a real WYU workload over a new isolated GPU technique. Record the hypothesis, comparator, equivalent quality, bounded budget, endpoints, go/no-go and stop conditions before implementation; new native execution still needs the applicable separately approved exact profile. A reduction in one stage or CPU submission alone is not an end-to-end rendering win. Keep CPU/direct or the fastest qualified predecessor unless the measured decision and independent activation gates justify adoption. After two unsuccessful attempts without new evidence, stop the hypothesis and move to independent authorized work. Optional meshlets, adaptive-path candidates and other experiments retain existing dependencies and may receive a documented no-go or justified deferral; this does not remove a committed milestone outcome or waive any numerical, fallback, resource, review or execution gate.
