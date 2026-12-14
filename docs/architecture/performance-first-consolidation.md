# Performance-first architecture consolidation

Owner direction, 2026-12-05. Refs #210, #211, #212, #214, #226, #227, #218, #161, #162, #215, #189–#192, #116, #187, #216.

## Decision and boundaries

Design the shared target architecture before building further temporary rendering foundations. Separate design, experimental development, integration and production activation. Preserve ADR-0001, ADR-0006, ADR-0008, ADR-0010, ADR-0011, ADR-0012 and ADR-0013; existing acceptance criteria, known blocking failures, R09 and exact candidate evidence remain binding. This is not a wholesale renderer rewrite, a new production qualification, or permission to bypass existing runtime start gates. Independent portable prototypes may proceed only within existing authorized scope; any proposal to relax a runtime start dependency requires explicit reviewed contract amendment. Prefer a single shared contract and small independently reviewable PRs. WYU supplies concrete workloads and quality, Groundwork owns reusable mechanisms. No speculative universal abstractions or backward compatibility requirement; preserve data safety and authoritative density/collision/persistence.

## Consolidated delivery lanes

| Package | Planning priority | Scope and dependencies |
| --- | --- | --- |
| G01 shared GPU infrastructure | P0 | #226/#214/#227/#218: shared stable IDs/generations, packed ranges, bounds, material IDs, revision updates, bounded residency and retirement, UAV/indirect pass declarations, capability and workload selection. Reuse existing packed geometry and render owner. Design now; runtime admission follows existing gates. |
| G02 visibility and submission | P0 | #226/#214: CPU oracle/fallback, conservative frustum/horizon, compute visibility, bounded argument/count generation, ExecuteIndirect; compare compute-only and indirect separately, optional compaction/Hi-Z only if beneficial. Share infrastructure, separate terrain and prop qualification. |
| G03 adaptive geometry | P0 design / P1 experiments | #218/#227: cube-sphere hierarchy, parent/child identity, screen error, hysteresis, seam and edit propagation, ready-parent coverage, meshlet-compatible ranges. Meshoptimizer and optional mesh shaders subject to separate measured decisions; no forced technology. |
| G04 streaming and memory | P0/P1 | #211/#212/#161/R09: reuse merged interval proofs and density work, investigate queue priority, scratch reuse, changed ranges, staging/upload batching, bounded residency and memory high-water. Profile before adding suballocation, GPU generation or meshing. CPU world authority unchanged. |
| G05 materials and lighting | P1 | #161/#162/#215/#114/#113 and merged GLB cooker: align material IDs, descriptors, mip residency, batching and shadows with G01. IBL follows existing gates. Bindless/virtual textures only with evidence. |
| G06 optical composition | P1 design | #189/#190/#191/#192/#112/#111: shared linear radiance/transmittance, depth and exposure, bounded integration, history invalidation and quality profiles. Evaluate reduced-resolution reconstruction for volumetrics; no mandatory full-resolution effects or global rewrite. |
| G07 simulation scalability | P1 | #116/#187/#216: reuse merged aggregate/BEPU prototype, selective wake, bounded spatial queries and 60 Hz publication. Independent of renderer. Retain solver ownership and terrain coverage guards. |

Planning priorities are not defect severities. Audio and inspector are independent, not accelerated without measured performance need. Keep original issue IDs and qualification history; avoid duplicate tasks. Future options are hypotheses, not performance promises.

## Parallel ownership and handoff

- Recovery/reference lane owns R09 diagnostics, fixed-orbit reference, cold-brick acceptance and existing WP16 PR #285 reconciliation. Verify current states before changing files. Coordinate exclusive native/installed measurement sessions; never run competing timing campaigns. Publish exact candidate evidence and go/no-go.
- GPU architecture lane owns G01–G03 contract and portable interface design, GPU scene/visibility/indirect runtime only after applicable gates, no concurrent edits to native owner/pass/resource files with another lane. Define shared boundary first.
- Resource/optics lane owns G04–G06 design, independent asset/material/optics work within existing authorization, and coordinates G07 independent scope without modifying solver code unnecessarily. Shared native files require explicit handoff to GPU architecture lane; use separate PRs.

Each lane refreshes master, PRs and issues, claims exact files, reuses merged work, records dependency and conflict status, tests affected projects, and opens separate PRs targeting master. No direct master pushes, no duplicate work, no unqualified default activation. Shared docs have one editor at a time; link instead of copying contracts.

## Resource, material and optical handoff · 6 December 2026

The [shared resource/material boundary](shared-resource-material-contract.md) and
[optical composition contract](optical-composition-contract.md) define G04–G06's
handoff to the G01–G03 owner. Portable tangent-basis validation and homogeneous
optical reference arithmetic accompany the design; no central native renderer,
GPU Scene, IBL or volumetric feature is activated. [G07 follow-up](simulation-scalability-follow-up.md)
remains a separate runtime scheduling PR. Existing runtime and activation gates remain binding.

## Measurement and acceptance

Retain current fixed-reference prerequisite: R09 50 ms gate, true uncullable B, authoritative current-world opacity for C, full phase capture and exact installed evidence. #210 records B package integration as passed; recheck current evidence before rerunning. Historical 134.6177/72.4709 ms failures cannot be erased. #285 diagnostic prop p99 1.7865 ms versus 0.50 ms limit is not qualification. Compare each GPU technique against its appropriate equal-quality qualified predecessor, retain all existing p95/p99, triangle, memory, visual and protected-work requirements. No false rejection, new holds, blocking visibility readback or unsafe resource lifetime. Record scoped results as PASSED/FAILED/NOT RUN and exact package/installer hashes. Use incremental ablations plus integrated milestone campaign rather than redundant full campaigns. No-go retains fastest qualified predecessor.

## Implementation ordering

Start recovery and independent contract work concurrently. Freeze interfaces before shared native edits. On applicable gate clearance, implement reusable infrastructure once, then separate terrain/prop indirect, meshlet and LOD experiments with individual measured decisions. Integrate material/optical features against the same contracts; validate the combined installed WYU outcome. Do not build an obsolete temporary foundation merely to satisfy a planning sequence, but do not conflate prototype readiness with release acceptance.

## G01–G03 contract milestone · 6 December 2026

The [shared contract](shared-gpu-scene-contract.md) supplies concrete ID/buffer/
geometry and resource-hazard obligations plus isolated executable design vectors.
This is the GPU architecture lane's design milestone; production scene/pass API,
compute/indirect, meshlet and adaptive implementation retain existing gates.
B package availability is cleared as recorded in #226, while installed reference
qualification remains blocked. G04–G06 shared requirements align with counterpart PR #290; concrete native schemas remain open and shared-file ownership is unchanged. Preserve both PR milestone sections when integrating the parallel plan additions.

## Lean execution

Use [RBLD](../../AGENTS.md) to select scoped validation for each lane. Coordinate one evidence owner per shared check; reuse compatible findings and group related candidate changes. Avoid repeating full R09, installed, visual or reference campaigns for ordinary integration or isolated experiments. The explicit prerequisites, existing failures and activation gates in this plan remain binding.
