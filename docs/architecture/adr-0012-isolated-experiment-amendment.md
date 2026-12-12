# ADR-0012 amendment for isolated native experiments

**Status: Owner adopted this amendment and approved E0 experimental implementation on 12 December 2026.**
Refs #210, #212, #214, #226; WYU #114/#121. This document proposes a narrow
admission change. Adoption is the explicit Owner decision, independent of merge.

## Approved scope on 12 December 2026

The Owner explicitly approved both this amendment and the bounded [E0 profile](native-gpu-e0-profile.md). Reconciliation used Groundwork master 7d4b72bc10f380d04b539b48446f7b6e2b725a49 and WYU master c200eb1aef2ced513af61e458c0faf9514884ab6. Tier E implementation may begin in the dedicated qualification target. Actual dispatch requires recorded device/driver and a coordinated hardware window. Tier P, tier A and the independent #214 start gate remain unchanged.

The original decision basis below is historical. Subsequent WYU #158 established 6,420 installed 1080p Known frames with zero Unknown/mismatch on its exact frozen cohort. WYU #160 adds 1,606 Known C additive-edit frames with zero mismatch and unique native Present joins. These checkpoints do not establish full-phase CPU/GPU timing, physical display, equal-quality pairing, destructive edits or full reference qualification. They do not extend Oracle admission to newer packages. Historical R09 failures remain unresolved.

## Decision basis and alternatives

Audited bases: Groundwork `c037e10cc7813e9d309573dee4fb0dea8788df93` and WYU
`bc05cfd5615f2f367bd92e5a11e242bd6b41cdca`, both default/target `master`.
[ADR-0012](../adr/ADR-0012-gpu-driven-planetary-terrain.md) currently requires a
qualified fixed reference before native #226 implementation. The approved portable
UAV/dispatch/indirect declarations admit pure validation, not native execution.
[Consolidation](performance-first-consolidation.md) requires an explicitly reviewed
amendment to change a runtime start dependency. [ADR-0011](../adr/ADR-0011-reference-measurement-policy.md)
diagnostic-package policy does not override that start gate or its prohibition on
merging/previewing known blocking performance findings.

A retains full fixed-reference qualification before any native implementation.
It minimizes integration risk but delays real ABI, hazard and lifetime validation.
B admits isolated native experiments while reference qualification continues.
It can resolve concrete implementation feasibility without claiming end-to-end
benefit; its risk is accidental admission to the live renderer. Recommend B only
under the proposed boundary below. Until adopted, the existing A gate remains.

The current reference is not qualified. The original C capture had 2,476 known
and 735 unknown oracle frames. A revision-bound offline follow-up now resolves all
3,211 C frames with zero observed mismatches, without new native captures; it does
not qualify full-phase timing, installed payload or physical display. The 12,843
unique native Present joins remain separate from physical display. Historical
R09 134.6177/72.4709 ms failures remain above 50 ms. #214 independently retains its
installed/measured start gate; historical CPU p99 1,786.5 us exceeds 500 us. These
facts motivate separate experiments, not a waiver or evidence of GPU benefit.

## Proposed admission and delivery tiers

Owner approval of both this amendment and an exact experiment profile would admit
only tier E. The profile names the owner, files, ABI, capabilities, fixtures,
resource/capacity inventory, custody, recovery behavior and exclusive hardware window.
No code starts merely because this proposal exists, passes CI or is merged.
Only #226 experimental entry is proposed for amendment. The separate #214 prop-runtime
start gate is unchanged; frozen WP16 inputs may inform shared-primitive experiments.

| Tier | Proposed permission | Required decision/evidence |
| --- | --- | --- |
| E: isolated experimental development | Native compute-only and indexed-indirect development in a dedicated qualification host/test target; reviewable diagnostic-only PRs | Explicit amendment/profile approval; independent relevant reviews, actual targeted native correctness/lifetime checks and required CI for authorized delivery |
| P: live rendering-path preview integration | No admission from tier E, even when default-off | Existing qualified fixed reference and separate live-path integration decision; ADR-0011 integration/provenance rules and known-blocking-finding rule |
| A: production/default activation | Unchanged, no admission from E/P | All existing feature, installed, R09, equal-quality, performance, memory, visual and endpoint gates; measured selected winner |

Diagnostic-only E integration must demonstrate that shipping/R09 construction and
normal frame hot paths cannot select or allocate the experiment. No new normal-frame
hook, dispatch, buffer, callback or readback is implicitly permitted. If isolation
requires a production-owner hook or changes normal execution, stop and obtain a
separate scope decision; default-off alone is insufficient. Known blocking findings
in the experiment prevent its delivery. Existing failed reference paths remain
blocked; this proposal creates no ADR-0011 exception for them.

## Mandatory authority and resource boundary

- Canonical density, edits, collision, saves and publication remain CPU-owned.
  Freeze one immutable snapshot with world/epoch/publication/terrain/geometry/material
  identity; stale completions cannot become current because their bytes match.
- Reuse existing owner/device test-target custody, graphics queue and signalling,
  GpuRetirement and WindowsSwapChain roles. No new fence authority, render thread,
  readiness receipt, first-content release path or retirement shortcut is admitted.
- Unknown execution or failed signal retains existing quarantine. Device-loss
  recovery uses the existing confirmed-removal/fresh-epoch policy, never early reuse.
- Use the [shared GPU Scene contract](shared-gpu-scene-contract.md): stable IDs and
  generations, checked little-endian serialization, geometry-view adapter, immutable
  material generations, pass hazards and descriptor custody. Do not build another
  geometry arena, allocator or renderer. Freeze ABI revision and map later work to
  these same artifacts instead of a disposable alternate foundation.
- Precharge finite scene/range/batch/dispatch/list/argument/count/status/descriptor/
  telemetry/readback storage and resident/staging/replacement/retiring overlap.
  Existing geometry backing and approved memory/work limits are mandatory ceilings.
  Numerical experimental capacities are profile proposals, not new product budgets;
  increasing an existing ceiling requires its own approval. Deny admission if a
  complete safe representation cannot fit. Requested stress counts are not capacity promises.
- Initial compute uses the graphics queue. Async compute, Hi-Z, wave-specific paths,
  mesh shaders, meshlets and adaptive LOD retain separate admission/qualification gates.

## Separate experiments and coverage

Measure four controls separately: CPU visibility/direct indexed; diagnostic GPU
visibility while CPU reference coverage is unchanged; CPU-generated bounded indexed
arguments through ExecuteIndirect; and GPU visibility/arguments plus ExecuteIndirect.
The compute-only control may use delayed readback after confirmed completion, never
synchronous per-frame CPU visibility readback or a production frame decision. Account
for its extra conservative work; a combined result proves no isolated compute benefit.

Rejection requires conservative CPU-oracle agreement and matching current-world
opacity/bounds/material authority. Stale, uncertain, nonfinite or unsafe inputs fail
open. Unknown capture or borderline oracle results remain unknown; tier E cannot
convert the existing 735 unknown frames into false-rejection passes. Begin with fully
specified fixtures, retaining camera-cut/rebase/edit invalidation and CPU fallback.

A compatibility batch fixes PSO, root/material bindings, VBV/IBV, index format,
vertex layout and topology. Preserve the five-word/20-byte indexed argument layout,
signed base vertex, aligned offsets and checked allocation ranges. Current per-mesh
views cannot silently become one global view. Binding-changing signatures or vertex
pulling require their own reviewed contract. Unsupported batches are denied or split
within the declared budget; batching overhead must appear in the results.

Preflight maximum candidate coverage; guard every output write and use bounded or
saturating reservation/counts. If variable compaction can overflow, reserve an
initialized complete GPU-executable fallback for that affected batch and select it
on GPU before consumption. Never treat a truncated stream as complete or draw both
streams. Without full fallback capacity, deny GPU admission and retain the CPU route.
Delayed status readback is diagnostic only, never same-frame overflow protection.

## Entry checks and evidence

Before a profile can claim E readiness, record exact source/base and ABI/profile
identities, package provenance where applicable, device/driver/capabilities and raw
attempts. Portable capability bits are not hardware support. Unsupported or failed
native admission is explicit, never a successful skipped implementation test.

Required targeted cases include capability denial; 0/capacity/capacity+1/UINT32_MAX;
stale slots/materials/imports; edit/rebase/cut invalidation; initialization and UAV
ordering/state transitions; indirect signature/range checks; held fences and reuse;
cancellation, close, failed signal, device loss and final resource settlement.
Use native Debug Layer/DRED correctness evidence where supported, bounded loss-aware
capture and actual serialization/shaders. Offline vectors alone are insufficient.

Experiments cannot coexist with protected R09 in one process/profile. Reject the
combination, preserve both 50-ms endpoints/cohorts/settings, and use separately
coordinated exclusive hardware windows; separate processes do not isolate GPU load.
No system-policy change, concurrent performance campaign or new protected-work wait
is implied. Preserve failed attempts and existing reference results at their identities.

G01/G02 handoff reports CPU visibility/recording, upload, dispatch, compaction,
barriers, argument generation, graphics and total-frame costs with denominators,
resident/staging/retiring bytes and fallback/overflow status. Bind WP16's exact
workload and Shared-PBR/LOD/reference-offset contracts. Its non-additive quantiles
cannot be summed, and four draws do not establish ExecuteIndirect-only benefit.
A kernel or command experiment does not establish a qualified path break-even.

## Decisions unchanged

The explicit adoption/profile approval above admits only native #226 tier E.
The independent #214 implementation gate remains unchanged. Live preview integration and production/default activation
still retain their existing prerequisites. Full-phase CPU/GPU, physical display,
equal-quality PBR/geometry, destructive edits, movement, memory, installed provenance,
paired A/B/A/C acceptance and historical R09 recovery remain required. No limits are
relaxed and no reference, production, meshlet/adaptive or prop activation follows.
