# Issue #211 portable density-interval investigation

## Result and scope

**PASSED** for conservative classification and exact output parity in this portable cohort.
The proposed 10% cold-brick CPU p95 hypothesis is **not established**: the observed
pooled reduction is about 8.0%, with inconsistent pair results. This is not a new
production limit or installed R09 qualification. Meshing p99 increased in this
sample; retain that tail observation rather than claiming all phases improved.

Master already classified final brick samples and skipped homogeneous regular
and Transvoxel work. This candidate replaces redundant sign scanning with an
analytic proof where possible. It does **not** skip canonical density/material
sampling, remove selected bricks, allocate lazy payloads or introduce additional
mesh-brick skips. V2/V3 and unknown sources retain complete exact fallback.
Global recipe envelopes deliberately favor correctness over proof hit rate.

## Reproduction and identities

- Baseline: unchanged master `aeb7fc449357c718e4803bc4973703e50c8ffc6a`.
  During the run #274/#275 advanced master to `251b6173084ce2155b9daa782904749657930fc2`.
  The candidate is integrated on that newer target. A direct Git comparison
  confirms identical Voxels/Core sources and benchmark build inputs between
  both master snapshots; the intervening changes are rendering code/tests/docs.
  The subsequent #276 cooker integration advanced master again to
  `4e133951e73e05cbc353727c95d53ae0663d0c28`; it is also integrated, with the same
  affected-source equivalence verified. Its workflow changes are respected by PR CI.
- Candidate implementation: `83f675f7d7c6f63934af719b873875b85fdba79d` plus the
  `SurfaceFreeBricks` XML wording correction; executable statements are identical.
  Later report/aggregator/documentation changes do not alter the timed algorithm.
- The identical `Program.cs` Git-blob/LF-normalized SHA-256 is
  `97b9fb1539ae7134fdd1539452fdc72bd3444c85dc6b4053e24b50d4c6b7ee60`.
  Windows CRLF checkout bytes have a different file hash.
  Raw evidence contains individual assembly hashes in `measurement-manifest.json`.
- Windows 10.0.26300 x64; .NET SDK 10.0.404/runtime 10.0.15; Intel Core Ultra 9
  285HX, 24 logical processors; 68,137,205,760 physical RAM bytes; workstation GC.
  Balanced power scheme, no affinity, thermal/frequency or background-work isolation.
  No GPU, driver or display endpoint is exercised by this CPU-only harness.
- Five process pairs, order M/C, C/M, M/C, C/M, M/C; one preserved warmup and
  20 measured iterations per variant/process. Each iteration has 18 independent
  eight-brick stores. Each fixture and the summed cohort therefore has 100
  measured observations per variant. All 10 runs completed: 3,600 measured
  fixture rows and 180 preserved warmup rows, no failed/cancelled measurement runs.

Build the same harness in separate candidate and baseline trees using
`dotnet build benchmarks/Groundwork.DensityIntervals.Benchmarks -c Release -p:RestoreLockedMode=true`.
For each tree execute its built DLL:

```powershell
dotnet artifacts/bin/Groundwork.DensityIntervals.Benchmarks/release/Groundwork.DensityIntervals.Benchmarks.dll --label VARIANT-SHA --iterations 20 --warmup 1 --output ABS/pair-N-VARIANT
python benchmarks/Groundwork.DensityIntervals.Benchmarks/Compare.py ABS
```

The [harness README](../../README.md) fixes seeds, recipes, strides and sampling
boundaries before measurement. [Raw evidence](raw-evidence.zip) SHA-256:
`1cd7a80a025f1d29f87e3cfab31d80192af64b5daa2edb742ebf583693758dcc`.
Unzip it beside the two comparison CSVs to reproduce aggregation. The raw archive
contains all per-run `environment.json`, `samples.csv`, `summary.csv` files.
The comparison CSVs also retain every individual seed/fixture's tails.

## Observed summed cold-cohort timings

Nearest-rank quantiles, milliseconds. Elapsed CPU-work wall time is distinct from
process CPU accounting. Each cohort observation sums 18 separately timed stores;
it excludes fingerprinting, output, teardown and gaps between stores.

| Metric | master p50 / p95 / p99 | candidate p50 / p95 / p99 |
| --- | --- | --- |
| Elapsed CPU work | 847.368 / 1066.250 / 1202.457 | 817.807 / 1014.278 / 1193.302 |
| Process CPU | 859.375 / 1109.375 / 1187.500 | 812.500 / 1015.625 / 1203.125 |
| Cold brick generation | 594.163 / 779.196 / 847.583 | 573.304 / 716.596 / 812.351 |
| Mesh planning | 127.797 / 160.087 / 194.755 | 123.307 / 148.870 / 165.118 |
| Mesh construction | 127.454 / 165.452 / 170.569 | 119.229 / 149.304 / 201.140 |
| Queue wait | 0 / 0 / 0 | 0 / 0 / 0 |

Queue wait is zero **by construction** in a direct serial caller. Scheduler
contention, protected dispatch and installed queue behavior are **NOT APPLICABLE**
to this harness; they are not demonstrated as zero-cost production operations.

Cold-brick p95 deltas per pair are -13.82%, +2.61%, -3.65%, -4.70%, -5.97%.
Total elapsed p95 deltas are -18.85%, +12.19%, -3.76%, -3.32%, -4.35%.
Pooled mesh p99 is about +17.9%; process CPU p99 is about +1.3%. The observation
does not isolate cause or establish a reproducible regression/improvement. The
source change only avoids sign scanning, while planning and mesh algorithms are
unchanged. Do not attribute all observed differences to interval analysis.

## Geometry, bytes and settlement

All 18 canonical output hashes agree across both variants and every run,
including warmups. Each hash covers exact density, material, plan identity and
ordered triangles with transition flags. The aggregator also verifies unchanged
resource/triangle counts and rejects unequal denominators or non-finite data.

| Metric | master | candidate |
| --- | --- | --- |
| Surface-free mesh-brick eligibility / requested bricks per cohort | 67 / 144 | 67 / 144 |
| Newly omitted canonical samples or additional mesh-brick skips | 0 | 0 |
| Charged brick bytes per eight-brick store | 2,824,256 | 2,824,256 |
| Sum of independently charged brick bytes per cohort | 50,836,608 | 50,836,608 |
| Sum of plan metadata bytes per cohort | 2,376 | 2,376 |
| Returned triangle bytes per cohort | 7,663,656 | 7,663,656 |
| Current-thread allocated bytes, cohort p95 | 58,576,840 | 58,576,840 |
| Process working set, maximum sampled after a fixture | 55,017,472 | 55,193,600 |
| Process private bytes, maximum sampled after a fixture | 29,167,616 | 28,655,616 |

Byte sums are not concurrent residency. Process samples are not terrain-only
high-water measurements. All 3,780 fixture executions, including warmups, returned
their full brick charge to zero after plan/lease disposal. The diagnostic timing
record gains two counters, with no new per-brick payload/cache/lease reservation.
The #88 budget vector and #89 qualification limitations remain unchanged.

## Verification and remaining qualification

**PASSED:** final affected Release suite 298/298, zero skipped; candidate and
baseline locked Release benchmark builds both have zero warnings/errors.
Independent code and separate security source reviews passed without unresolved
findings. UI/UX is **NOT APPLICABLE** because this change has no interface or flow.
The reviews cover quantization, overlay bounds, fallback, authority/leases and
the benchmark/aggregation claims. Local TRX evidence, including the first failed
fixture and its corrected rerun, is retained in [validation evidence](validation-evidence.zip).

New tests exercise interval containment across three seeds, signed noise boundaries,
quantized zero, extreme coordinates/amplitudes, exact scalar payload/mesh parity,
shared-upper-face edits, outside edits, quota/cancellation and retained leases.
Existing affected tests cover cave/overhang fields, all 256 LOD layouts, cube-sphere
seams, collision, edit publication, reuse and failure recovery.

An initial integration test expected a mesh for a far-air isolated added point;
both samplers instead rejected its winding. The corrected test asserts the same
fail-closed rejection on both paths. No winding rule was weakened. Initial sandbox
restore failures and two invalid `dotnet build --locked-mode` invocations were
followed by successful authorized restore and the documented MSBuild property.
The comparison validator accepted a complete pair and rejected deliberately
unequal denominators and a NaN observation.

**BLOCKED for production qualification:** no immutable consumer-package pin,
installed WYU movement/first-edit/recovery, protected queue-pressure measurement,
native/GPU memory or physical-display evidence is supplied here. Those belong
to the subsequent comparison against the approved rendering reference under
ADR-0011, ADR-0012, #112, #210, #88/#89 and DaveBeusing/wyu#42. No D3D12 source is changed.
This portable implementation contributes to #211; it does not close its installed acceptance.
