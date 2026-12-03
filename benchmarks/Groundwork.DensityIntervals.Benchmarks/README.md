# Portable cold-brick interval investigation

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
