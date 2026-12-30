# WP11-D01 terrain edits

Construct an editable VolumeStreamingCoordinator with an immutable brick source
and a maximum number of sparse overlay rows. The source object identifies the
generator lineage for every subsequent stream operation. Budget each generation
with RequiredEditableCpuBytes. This includes the full overlay arrays and the
refined request array. Renderer packing credits are in addition to this amount.

A brush uses inclusive integer lattice vertices, one input tick, a nonzero ID
and an expected terrain revision. Add and remove stamp the selected vertices
to at least half a cell on the solid or empty side of the density field.
Incident material cells receive the specified nonzero material on addition
or their generator material on removal. Density remains the solidity source.
Rows equal to the generator are removed from the sparse overlay.

At a finalized BeginTick with admitted terrain, call SealEditTick with the
explicit tick and the whole input set. It sorts by brush ID, validates lineage, revision and coverage,
and reserves bounded journal capacity. The current sealed tick retains receipts
and accepts an identical retry. A newer accepted tick replaces the retained
receipts. Only the first unresolved ID can stage. After a successful edit, the
remaining IDs in that tick are stale and must be resubmitted with new IDs and
the new revision. The journal's queued intents and Core-backed commit record
determine those stale outcomes.

Call ChangeView to hold movement before TryStageEdit. Execute the returned
work outside the authority lock. RejectEdit settles an abandoned head before
Core preparation. Recovery can stage in its own envelope and publish once the
edit is rejected, even while canceled work and private readers retain credits.
Failure leaves the previous root in place. Compute the dirty
dependency box with TryGetEditDependencies. Default editable builds conservatively
regenerate the whole selected window and refine bricks around edited samples,
including material, normal and transition dependencies. This accounts for LOD
plan changes that can extend beyond the brush. Rebuilding a different window
uses the same committed global overlay.

Use the existing C03 native staging and mask protocol before preparing
CommitResults. The earliest eligible cut is strictly later than worker,
mask, and native readiness. Work that becomes ready during a tick cannot
enter that tick's already sealed Core candidates. Each readiness event uses
the same sampled Core stamp for journal evidence and cut eligibility. Core publishes the overlay, complete mesh and collision generation
in one root. Movement remains held until the provider retires the corresponding
frame and a later BeginTick admits it. An edit is terrain-only. Gameplay effects
and checkpoint storage are separate work packages.

TryWriteEditOverlay on a retained committed lease writes a little-endian Int32
density count and material count, followed by sorted density rows then material
rows. Each row has signed Int64 X, Y, Z and value fields in lexicographic XYZ
order. The payload digest contributes to mesh-plan identity. A checkpoint
consumer uses EditLineage and Info.TerrainRevision from the same lease.
Private renderer leases cannot export edit rows.


## Portable local-edit reuse screening

`VolumeLocalEditReuseTests` compares the existing optional private-donor path with
complete rebuilds through actual Core publication. It covers attached add/remove/add
sequences, density/material/normal boundary cases, V2/V3 cave geology, and reopening
a captured baseline overlay as explicit checkpoint reversion. Add-phase rays require
published contacts with the edited material in the brush neighborhood. The x=31
boundary witness requires both mixed LODs and nonempty Transvoxel geometry.
Opposite brush stamps
are not general undo: a zero-density surface is conservatively stamped to either side.

Reuse still requires identical source and base-overlay lineage, an eligible retained
donor, unchanged payload dependencies, identical prepared region/neighbor LODs and
window clamping. Missing or stale donors retain the full rebuild path. This screening
adds no published-edit reuse, resource credit change, reduced halo or native uploader.
Reported rebuilt triangle bytes are a payload proxy, not measured GPU upload bytes.
Donor preparation is reported separately; warm donor execution alone cannot establish
an end-to-end CPU benefit. Numeric screening hypotheses do not change existing gates.

## Opt-in committed edit-base reuse

`ExecuteReusingCommittedEditBase` can borrow the exact committed pre-edit generation
instead of building a separate private donor. The ordinary `Execute` path remains
the default. The opt-in path requires the current held FirstEdit/head, committed
source generation and revision, identical immutable source and base overlay, and a
charged baseline reader retained through execution. Missing reader capacity or an
incompatible base uses the full rebuild; stopped or superseded work still refuses
publication. Existing import, edit dependency/halo, region/neighbor LOD and window
layout checks remain unchanged. Mesh plans and collision metadata are rebuilt;
publication and next-frame movement admission retain their existing gates.

A portable CPU screen on 2026-12-15 measured source
`cabbd66086ccc64a97a34743c06a3993cca2383e`: one unmeasured warmup pair followed
by four alternating A/B, B/A, A/B, B/A pairs on the existing planar EditRun
Add/Remove/Add fixture. Both arms include lease lifetime, meshing, collision metadata,
real Core publication, fake frame acknowledgement, next BeginTick and cleanup.
Initial baseline preparation is also reported separately and in inclusive totals.
Heavy geometry/overlay/hit parity witnesses run only in the unmeasured warmup pair.

| Median cost for a three-edit arm | Full rebuild | Committed base |
| --- | ---: | ---: |
| Process CPU including cleanup | 460.94 ms | 210.94 ms |
| Process CPU including initial baseline | 664.06 ms | 382.81 ms |
| Wall time including cleanup | 392.18 ms | 181.08 ms |
| Wall time including initial baseline | 495.01 ms | 310.09 ms |
| Process-wide allocated bytes including cleanup | 72,140,828 | 2,492,408 |

These are four-pair screening bookends, with no observer-overhead subtraction,
p95/p99 estimate or production qualification. Baseline-inclusive CPU reductions
varied from 24.24% to 51.28% per pair. This screen did not cover the native upload.
The D3D12 provider packs and uploads only changed triangles of an edit in the same
render origin, with or without this option. See `VolumeTerrain.md` in
`Groundwork.Rendering.D3D12`. Runtime/game activation and package pins do
not change. Raw evidence is retained under
`artifacts/committed-edit-base-339-20261215/pilot/pilot-report/` in the coordinating
workspace, with the frozen source, binary/input hashes and owned-run receipt.
