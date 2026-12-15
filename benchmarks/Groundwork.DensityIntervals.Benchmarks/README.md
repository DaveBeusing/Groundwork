# Portable cold-brick interval investigation

## Separate portable ray oracle (#340)

`--ray-mesh-verify` adds a separately bounded comparison against the public
`VolumeStreamingLease.Raycast` path. Its normal Core host publishes the minimum
4³-brick (64-brick) window, with explicit CPU credits and cleanup; the oracle
borrows only brick (0,0,0). Both read the same immutable source instance. Four
fixtures cover a plane, cavity, overhang and enlarged carved cavity, with mixed
materials and eight identical local rays apiece. The edited fixture is explicitly
an immutable synthetic replacement, not a gameplay edit or VolumeEditOverlay.
Old identity/new revision negative controls remain required.

Raw stdout records source/publication identities, setup costs, query ticks,
cell/subdivision/triangle work, resource counters, and depth/normal/material
differences. Plane agreement is checked against the existing mesher quantization;
other representation differences and uncertainty are retained. The public mesh
query currently enumerates triangles; it is **not** a fastest qualified renderer
or GPU baseline. New output uses schema `portable-ray-mesh-v2`; historical v1
results remain unchanged. `RaycastWithTriangleRefs` returns caller-owned parallel
mesh/triangle indices for the first representative of each collision hit. Their
valid prefix is `Count`, under the same retained lease and publication identity;
coincident transition contributors can set IsTransition without changing that
representative. The diagnostic indexes that triangle directly, without another
raycast or triangle scan. `CollisionMaterialEqual` compares vertex-A material.
`RepresentativeTexturedMajorityMaterialEqual` predicts the current textured
renderer's majority-ID/minimum-ID tie policy on that representative triangle.
The raster-selected triangle may differ at coincident/shared-edge ties.

The raw published vertex normal is barycentrically interpolated using the
largest-area projection only when plane residual <=1e-8*max(1,edgeLength) local
cell units and negative barycentric-weight residual <=1e-8. Residuals are reported;
nonfinite/degenerate/out-of-bound cases retain null/unresolved normals. This
comparison excludes normal packing, raster interpolation, normal maps and shading,
and does not establish rendered-normal/material or image equivalence. These single diagnostic query timings establish neither tail
percentiles nor a speedup. Adoption remains NO-GO pending the missing comparison
and quality gates. No native
execution, image-quality acceptance or production activation follows.

The radius-seven edited-cavity fixture was rejected by the existing mesh plan:
`The field cannot produce outward triangles at this resolution.` Retain that
adverse observation. Only this exact immutable fixture/message, with successful
host cleanup, receives an explicit MeshRepresentationRejected/NotCompared
disposition followed by all eight oracle-only rays. Other exceptions still fail.
Thus a completed diagnostic proof does not mean a complete equivalent-mesh
comparison. No mesher check, fixture geometry or quality threshold is relaxed.

`--ray-verify` selects correctness controls only. It starts no renderer or native
GPU work and produces no speedup or fastest-mesh comparison. The first slice
borrows a single immutable 32³-cell lease and the existing derived 8-cell bounds;
no density/material payload copy or second world authority is introduced. Identity,
epoch, revision and density reader binding must match. A disposed lease is checked
even when metadata would otherwise skip the complete segment.

Local segment coordinates are finite binary64 values within [0,32]³, converted
exactly to rational numbers. Grid event fractions implement bounded DDA with exact
simultaneous ties and adjacent closed-cell treatment for rays on faces/edges.
Out-of-coverage segments return Missing. Zero-length/nonfinite inputs are Invalid.
Only strictly positive or strictly negative node intervals skip the zero-locus
test; #338's nonnegative sign-homogeneous skip is insufficient for tangencies.

The exact trilinear polynomial restricted to each ray interval is cubic. Rational
Bernstein subdivision certifies empty intervals and isolates the first root,
including same-sign-endpoint/thin-feature cases. It stops at 512 cell tests,
8192 subdivision nodes and depth48. Unresolved multiple/degenerate roots,
coincident zero faces and zero gradients return Uncertain; exhausted work returns
BudgetExceeded. Neither status is a miss. An initially negative sample is recorded;
if no exit occurs within coverage the result remains Inside.

Returned distance/position are in local cell units. ErrorBound covers the isolated
depth bracket with a conservative output-conversion allowance. Normals use the
analytic trilinear gradient at the reported point, with deterministic one-sided
cell selection at shared faces. Material uses the reported rational point's
half-open containing cell (floor per axis, clamped to 0..31 at snapshot boundaries),
independently of the closed cell selected for geometry/gradient. This identifies
the material of the reported point; a depth bracket crossing a material boundary
does not certify the exact root's material. These policies differ from the mesher's
quantized edge positions, interpolated finite-difference normals and
negative-edge-endpoint material rule. The collision ray reports triangle vertex A's
material; the textured renderer instead selects the triangle's majority material
(with a minimum-ID tie break). Thus collision material equality is not rendered
material equivalence. Mixed-material face/edge/corner and reversed-ray controls
cover ownership, and analytic overhang controls retain the trilinear depths at
z=24 and z=8 rather than forcing agreement with a mesh triangle chord.
No mesh/image equality follows; an equivalent mesh comparison remains future work.
The exact-rational CPU implementation is a reference, not a proposed GPU kernel.

## Separate derived hierarchy experiment (#338)

The original invocation and evidence remain unchanged. Two additional modes are:

```powershell
dotnet run --project benchmarks/Groundwork.DensityIntervals.Benchmarks -c Release -- --hierarchy-verify
dotnet run --project benchmarks/Groundwork.DensityIntervals.Benchmarks -c Release -- --hierarchy-benchmark --output artifacts/fresh-hierarchy-run
```

The benchmark compares the existing whole-brick skip against 9-node 32/16 and
73-node 32/16/8 derived bounds. Every bound scans its **closed final sampled box**;
zero is outside. No density/material copy or second voxel authority is retained.
Identity/revision mismatch, absent bounds and invalid ranges fail open. There is
also an exact density-reader target/method binding: another lease or read target
cannot reuse old bounds merely by repeating the descriptor/name/token. Tokens
are local derived snapshot identifiers (original 1, immutable edited fixture 2),
not an authoritative world revision API. Children scan closed 17³ or 9³ boxes;
parents reduce exact child extrema. This costs 39,304 density loads for level16
and 46,656 for level8, without redundant parent rescans. There is
no asynchronous publication or production mesher integration. Changed payloads
receive a complete derived rebuild, including ancestors and both sides of closed
boundaries; no incremental-edit optimization is claimed. The existing overlay's
±4 refinement closure remains intact, including all eight neighboring bricks in
the boundary edit fixture. This does not implement #339.

All arms traverse z/y/x and share the same rolling four-value face cache and
material reads. Only emitted nontrivial regular-cell sign codes, coordinates and
materials are hashed; candidate output is compared with an independent unskipped
scalar traversal. Skipped runs invalidate face reuse. Reported visits count cell
classification, not outer-loop iterations; loads count actual density accessor
calls, including duplicate closed-box samples during node construction. The
public store API does not expose its existing whole-brick uniform flag, so a
common untimed exact root scan supplies identical already-existing baseline
information. Homogeneous whole bricks cannot count as new hierarchy savings.

Eight paired observations per fixture/level alternate baseline-first order.
Nearest-rank p50/p95/p99 are reported for build, cold total, warm traversal and
edited rebuild total; at eight samples p95 and p99 both select the maximum.
They are descriptive tails, not percentile qualification. Environment, immutable
fixture descriptors, protocol and actual binary hashes are written before work,
so interrupted runs retain their provenance and already-flushed adverse rows.
Raw ticks retain generation, node build, cold total, warm traversal and allocated
bytes, exact identities and ordered-output hashes. Cold here means new derived
metadata over an already leased canonical brick; generation is common and its
separate measured cost is included in cold totals. Edited fixtures include full
canonical generation and derived rebuild, not an incremental update claim.
Logical metadata, observed managed allocations and old/new metadata overlap are
distinct quantities; these are not physical peak memory measurements.

Synthetic controls include hidden negative interior samples, zero, homogeneous
signs, cave/overhang shapes, shared upper faces and missing/stale/foreign bounds.
Verification also exercises V1/V2/V3, edited payloads, and unchanged mixed-LOD
plans/meshes. This validates regular-cell inputs; it does not qualify accelerated
Transvoxel transitions, collision changes or renderer behavior. Benchmark rows
are diagnostic: require at least 20% fewer classified cells **and** consistent
paired net benefit for each claimed cold, warm and rebuild case. A failed gate
is NO-GO; isolated fast rows do not establish adoption. Preserve adverse rows.
Work admission stops after three minutes; source/binary identity, exact host and
an exclusive CPU measurement window must accompany any performance conclusion.

This fixed cohort measures Issue #211 against the unchanged integration baseline.
It uses public APIs present on master so the same harness can reference either
source tree. It does not replace the installed WYU R09 movement, first-edit and
recovery qualification or establish a production budget. The proposed 10% p95
improvement is an investigation hypothesis.

## Predeclared workload and measurement

Each iteration runs 18 independent cold stores: seeds `0`, `42`, `ulong.MaxValue`
and six eight-brick neighborhoods for each seed. V1 covers axis surface,
homogeneous interior, homogeneous exterior, cube-sphere chart edge and chart
corner directions. V2 covers caves with every eligible portal/shaft enabled.
All have radius 128 m, cell size 1 m and the same bounded relief recipe. Exact
minimum bricks and recipe hashes are written to `environment.json`; exact recipe
parameters are fixed in `Program.cs`.
One requested brick is fine and seven coarse; normal plan refinement and
Transvoxel fallback remain enabled. This is a fixed synthetic CPU cohort, not
an installed game route or comprehensive chart-seam correctness test.

Cold means a fresh store, all eight bricks generated and a new mesh plan and
mesh. The JIT, OS and source objects remain warm. There is one synchronous
serial worker and no job scheduler: queue wait is exactly zero by construction,
which gives no evidence about queue contention or protected dispatch latency.
The timed interval includes store creation, generation, plan preparation and
meshing. Brick, plan and mesh phases are separate. Stopwatch reports elapsed
wall time of CPU work, not hardware CPU cycles. Process CPU time is recorded
separately and can have coarse OS resolution. File output, exact sign scans and
canonical little-endian density/material/ordered geometry SHA-256 hashing occur
outside the timed interval. All output hashes must remain stable within a run;
compare them across baseline/candidate CSVs as well.

`skipped_mesh_bricks` counts closed 33³ sample boxes with all negative or all
non-negative values. The mesher on master already skips these bricks; this
counter is not a claim that the candidate introduced that skip. Full sign scans
include upper faces and zero is non-solid. Logical charged brick bytes, plan
bytes, returned triangle bytes, current-thread allocated bytes, process working
set and private bytes are reported separately. Process memory is sampled after
the workload; it is not a peak instrument or a terrain-only measure. Every store
is evicted after leases settle and must return its charged payload to zero.

Nearest-rank p50/p95/p99 are reported separately for each seed/fixture. Default
12 measured iterations plus one warmup are a portable smoke: p95 and p99 both
select the maximum with this denominator. Use at least 100 measured iterations
for a more useful p99, retain failed/partial output, and alternate independent
baseline/candidate runs to reduce order and thermal bias. No timing is a world
input. Warmups are preserved in raw CSV and excluded from summaries.
The `all-cold-cohort` summary sums the 18 timed workloads per measured iteration;
it excludes the untimed gaps for hashing/output and is not end-to-end route time.
Its charged/returned/allocated byte totals sum independent stores, rather than
claiming concurrent residency. Process memory columns retain maxima instead.

## Running the identical harness

From the candidate repository root:

```powershell
dotnet run --project benchmarks/Groundwork.DensityIntervals.Benchmarks -c Release -- --label candidate-SHA --iterations 12 --warmup 1 --output artifacts/interval-candidate
dotnet run --project benchmarks/Groundwork.DensityIntervals.Benchmarks -c Release -p:GroundworkRoot=D:/absolute/unchanged-master -- --label master-SHA --iterations 12 --warmup 1 --output artifacts/interval-master
```

Use separate output locations and rebuild when changing `GroundworkRoot`; do not
use `--no-build` for the switch. Record both full commit IDs, SDK (`dotnet --info`),
CPU and memory configuration, power/settings, OS, sample counts and aborted runs
alongside the raw files. The harness writes `environment.json`, `samples.csv`
and `summary.csv`. A/B comparisons require equal fixture hashes and output
hashes. Compare per-fixture tails as well as total cold-cohort elapsed times;
do not hide cave or surface regressions in homogeneous cohorts.

For directories named `pair-1-master`, `pair-1-candidate`, through pair 5:

```powershell
python benchmarks/Groundwork.DensityIntervals.Benchmarks/Compare.py artifacts/issue211-comparison
```

The standard-library aggregator requires equal iteration/warmup counts, complete
unique fixture rows, finite nonnegative observations, identical fixture inputs,
resource counts and canonical output hashes. It writes pooled `comparison.csv`
and separate `paired-p95.csv`. A zero baseline with nonzero candidate cost has
an undefined (blank) percentage. See [the recorded workstation results](results/2026-12-03/Report.md).
