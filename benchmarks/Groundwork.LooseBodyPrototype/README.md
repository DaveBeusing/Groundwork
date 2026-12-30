# WP18 loose-body fleet prototype

Run correctness only (the Windows CI path):

```powershell
dotnet run --project benchmarks/Groundwork.LooseBodyPrototype -c Release -- --verify-only --output artifacts/loose-body-prototype/verify.json
```

A quick diagnostic is `--diagnostic` (one 64-tick sample after 32 warmups). The final protocol omits both flags and records 5 repetitions of 10000 ticks after 256 warmups per scenario. Coordinate the exclusive CPU window before final measurements. Diagnostic results never establish that final protocol.

The executable publishes real immutable mixed-LOD plane and slope/wall meshes through Core, and commits/adopts every fleet proposal. Before measuring, requested sleepers undergo bounded wake validation and actual physical settling until all 1024 sleep without wake debt. A following quiet tick must perform zero sweeps or wake rechecks. It retains 128 frictionless spinning active bodies and 1024 explicit sleeping bodies. Nonzero spin keeps actual active stepping alive after translation settles. These are independent spheres; the fleet does not implement sphere/sphere contacts. No tick is relabeled active after it sleeps. Every tick checks active/sleeping counts and 128-256 logical sweeps. Executed sweeps and memoized failed holds are separately recorded; reused failures do not count as successful active simulation. Query failures retain the exact previous body state and remain explicit held-body evidence.

The grid is intentionally retained when default sweep budgets are exhausted at near contacts. Functional verification can pass deterministic replay and fail-closed retention while contact/performance qualification remains NO-GO. No movement, sweep iteration, triangle-budget, sleep threshold or collision arithmetic limit is relaxed by this benchmark.

The plane scenario includes a fixed ray/sphere crossing at the actual(32,0,32) transition. The slope/wall scenario reports a surface probe and finite sweep through the actual x=48 wall; its active grid is not a wall traversal route. Geometry SHA-256, triangle and transition counts, exact probe outcomes, limits and CPU/runtime identity accompany reports.

Chronological gzip CSV reports full serialized host step time, separately observed borrowed physics prepare time, logical/executed sweep, cached-hold and held-body counts and per-repetition quantiles. The full host includes Core publication/adoption, snapshot copying and BeginTick. Calling-thread allocations for that complete host are distinct from the zero-allocation physics prepare gate. Process memory is reported separately from quota-charged terrain reservation; neither is an incremental fleet-memory proof. Full acceptance remains BLOCKED until every independent gate has direct evidence. Required timing gates are p95<=1ms AND p99<=2ms for every repetition.


## Focused closure diagnostics

- `--hold-diagnostic`: capture the first actually executed failed cache miss and
  both sweeps/iterations, with same-read accelerated/exhaustive replay. At most
  1024 ticks; preallocated trace backing and formatting after read exit.
- `--profile`: one 1024-tick exploratory sample after 256 warmups per fixture.
  This is diagnostic, not the five-repetition acceptance protocol.
- `--allocation-controls`: original raw read brackets around noop, matched spin,
  retained positive allocation and real Prepare; collection requests are outside
  brackets and do not imply observed collection overlap.
- `--allocation-no-gc-controls`: additional allocation-only control of the same
  diagnostic callback, including first Prepare after completed full GC. The fixed
  256-MiB process-wide NoGC region must start/end successfully; raw counters and
  positive controls remain unchanged. This is neither a production setting nor
  normal-GC, timing, memory or universal zero-allocation qualification.

Modes are mutually exclusive. Use a fresh `--output` path and an external hard
process deadline. Normal-GC residuals remain in their original reports; no
control subtracts, clamps or suppresses positive values. Successful active state
changes, unchanged successes and new adoptions are reported separately in the
chronological campaign samples. Held ticks cannot satisfy sustained progress.

## Explicit bounded two-lane experiment

These modes alone opt into the new Core/Jobs batch profile; normal runtime remains serial:

```powershell
dotnet run --project benchmarks/Groundwork.LooseBodyPrototype -c Release -- --batch-proof --output artifacts/two-lane/proof.json
```

Other mutually exclusive modes: `--batch-sequence-proof` (10,000 chronological prefixes per original fixture/path), `--batch-allocation-positive-control` (raw owner/worker/completion-tail checks), `--batch-control` (one 10,000-tick serial/parallel control after 256 warmups), and `--batch-bootstrap-census` (initialization observations with explicit missing physical/stack evidence). Use a fresh output and a coordinated external parent deadline.

`complete=true` and exit 0 mean the requested evidence collection completed. They do **not** mean timing, memory or WP18 qualification passed: inspect each `Timing`, the census `UNVERIFIED` status, and top-level `qualification`. The console prints the report path. All original negative values and failed attempts remain in the [11 December checkpoint](../../docs/validation/wp18-two-lane-20261211/CHECKPOINT.md). The measured two-lane control is slower and is not adopted as default.

Composition transfers a fresh Core registration to exactly one successful trusted Jobs factory call. The former caller must not reuse or dispose that registration after transfer; duplicate alias misuse is not an admitted multi-factory profile.


## Diagnostic stage ledger (not WP18 qualification)

The existing `--collision-work-diagnostic` mode, built explicitly with
`-p:Wp18CollisionWorkDiagnostic=true`, writes schema `wp18-actual-collision-work-v3`.
Value scopes partition raw QPC wall time exclusively: fleet setup/terrain staging,
body-loop bookkeeping, sphere response/integration, terrain queries, sleeper index,
statistics aggregation, commit/adoption and host verification. One body slot rotates
through the fixture's actual 128 active slots each tick. Only that body's query
candidates acquire detailed timestamps. The sampled candidate block includes
per-triangle plane checks, exact geometry, separating proofs and nearest-result
aggregation. Its complementary scan interval includes traversal and advancement;
neither interval is a pure broadphase/narrowphase measurement. Certificates are
reported separately, including terminal/refusal paths. QueryUnsplit covers other
bodies. Sampled proportions cannot be extrapolated without inspecting slot coverage.

Schema v3 adds `WholeMeshGapEvents/Ordinals` and `IntraMeshGapEvents/Ordinals`:
the former omits a whole nonempty mesh at the cached-leaf gate; the latter omits
local triangle-index gaps inside a participating mesh. Their sums must equal the
unchanged `GapEvents/Ordinals`, including budget-capped refusal attempts. Mask
and combined-leaf skips remain separate. `SampleFirstIterations` and
`SampleSubsequentIterations` count entered iteration0/later iterations only for
the rotating selected body, across both of its actual sweeps. Earlier query
refusals contribute neither. Other work counters remain whole-tick. These are
scalar observations with no additional timestamps, geometry or traversal changes.
The functional proof schema is `wp18-stage-ledger-proof-v2`; its comparison includes
all new non-timing counters. Normal FleetHost CSV schemas are unchanged.
The six added Int64 fields add48 bytes per diagnostic row (984,576 bytes across
the two fixed10,256-row long-collector arrays), plus48 bytes per counter instance.
No arrays or per-query heap objects are added; this diagnostic retention remains
outside the existing production8MiB qualification scope.

Each row retains exclusive sums, raw root-minus-sum residual, scope balance,
empty timestamp bracket and entry count. No overhead is subtracted. Chunk process
CPU and QPC deltas only indicate possible descheduling; they do not prove an
exclusive CPU window or assign cost per stage. Fixed diagnostic row storage and
report I/O remain outside production memory qualification. Normal builds have no
ledger code; marked diagnostic assemblies remain prohibited from Pack/Publish.

Before interpreting a short coordinated run, build normal and marked configurations,
run focused `StageLedger` tests and actual fleet regression tests, then compare
canonical prefix/state/status/work/budget results with an ordinary uninstrumented
control. Record binary/source hashes, window/competing work and raw allocations.
No profiling result closes 1/2 ms, 8 MiB, request, protected-work, installed or full
WP18 gates. Do not run during another owner's measurement reservation.


`--stage-ledger-proof [--output fresh-report.json]` is a separate compile-gated
functional witness. It reuses the actual collector row capture and the ordinary
FleetHost path. For each original mixed-LOD plane/slope fixture, two sequential
hosts run 256 warmups and 128 observed ticks: counter-only ordinary control with
stage scopes disabled, then the ledger enabled. Both retain work counters. This
is not an unmarked-binary equivalence test or a performance comparison.

Every canonical cumulative state/statistics prefix, non-timing work field, status
histogram and tick/sequence/revision progression must agree. Each observed tick
requires 128 actual active changes and zero holds; all 128 selected slots and
positive real stage partitions must be witnessed. Owner/revision authority is
validated independently within each arm, without treating fresh identities as
shared authority. The proof reuses the 180-second cooperative collector limit;
its caller must enforce a 220-second process/cleanup bound. Rows, partial failures,
prefixes and source/assembly hashes are retained. The isolated required CI step
runs this proof from its marked RUNNER_TEMP closure without touching normal
packaging outputs. No long diagnostic protocol or qualification gate changes.


Source provenance is read from the explicit physical checkout working directory,
which must contain `Groundwork.slnx`, `Directory.Build.props` and every required
source file. CI sets the proof process working directory to `GITHUB_WORKSPACE`.
Deterministically mapped compiler paths such as `/_/...` are not filesystem roots;
missing physical sources still fail the proof. Source hashes remain observations,
separately bound to assembly hashes and reviewed commits by the owning runner.


`FinalSnapshotJsonHash` is a separate SHA-256 of JSON snapshot bytes using exactly
`IncludeFields=true` and otherwise default System.Text.Json options, matching
normal Program's `finalSnapshotHashes`. It is computed after every Advance bracket
has ended and is required alongside the retained canonical binary
`FinalExposedStateHash`. The proof compares both formats separately; a JSON hash
must never be compared directly to a canonical tick/statistics hash.


### Terrain dependency observation

Run `--terrain-dependency-proof --output <fresh-report.json>` only under a bounded external parent. This opt-in decorator observes separate density/material provider calls after the existing sleeping bootstrap, 256 warm steps and two lifecycle bootstrap steps, then eight actual serial steps with 128 active/1024 sleeping bodies per existing fixture. The existing single journal consumer retains the complete observed interval; admitted work is counted, not all rejected attempts. A real existing restoration publication with a fresh source decorator is the positive control. Ordinary Source sampling and normal timing paths are unchanged. This is not attribution of historical timing rows, a timing qualification, an 8 MiB peak proof or native renderer evidence. The 80-second cooperative deadline requires an external hard parent timeout because constructors and meshing are synchronous.

Required Windows CI runs this functional mode once after the normal fleet build, before the isolated stage ledger, under a bounded two-minute child inside the existing fleet step. It requires a fresh report with the exact schema and both cases, and retains that one JSON file with existing fleet diagnostic evidence. The normal benchmark is reused with --no-build/--no-restore; no timing campaign or native run is added.

## Memory peak

`--memory-overlap-no-gc-controls --output <fresh-directory>` builds six real generations at the same
time, the most that the terrain admits, and compares all additional fleet data with the 8 MiB limit:
collision acceleration of every generation, fixed fleet storage, Core publication values, two
snapshot buffers and 128 KiB of stack. It runs the two legacy maps, the same two terrains on the
32/32 reference map, and five stacked surfaces that fill about 91 % of the admitted 10 MB mesh
payload. Exit 0 needs all five within the limit and a valid no-GC control. `--memory-overlap`
observes the same fixtures under normal garbage collection and never qualifies them.

## Opt-in reference mesh topology

`--verify-only --reference-mesh` checks a separate frozen 64-brick map: the
first two local X columns are stride one (32 bricks), the other two stride two.
The report records canonical keys, per-group regular/transition counts, recipe,
limits and the unchanged geometry digest. Eight groups, at least 4096 triangles,
and actual transition geometry are required. The surface sweep remains at x=0. The reference transition witness is the
first finite nonzero-area transition triangle in stable publication group/triangle
order: a normal ray through its interior centroid, offset cellSize/8 on each side.
The exact group/triangle indices, centroid, unit normal, endpoints and offset are
recorded; the ordinary collision ray must return an actual transition hit. This
is one geometry-selected witness, without searching by query success. It does
not qualify active-body seam crossing. The legacy default retains its x=32 ray
and existing geometry/hash calculation.

The flag accepts only `--verify-only`, plus optional fresh `--output`.
All timing and other combinations are rejected before dispatch. It is intentionally unavailable for
lifecycle or other diagnostics that reconstruct their own legacy selection.
The memory diagnostic below always includes the reference map and takes no flag.
Default runs retain the old 8-fine/56-coarse diagnostic map and are explicitly
labelled nonconforming to the 32/32 reference layout. Archived results remain
valid only for their original geometry and scope; a changed map requires new
matched results. This is a **mesh-only prerequisite**, not complete WP18
qualification: the existing vertical/spinning body paths, full crossing matrix,
dense admitted-memory peak, protected work, playback and integrated frame gates
remain open. No timing campaign is implied by adding this flag. The first
functional workstation control passed mesh topology and repeatable state
prefixes, but the Slope case retained 3334 BudgetExceeded body-ticks per
128-tick repetition (two repetitions); Plane retained none. This is a
contact NO-GO, not a successful active-physics qualification. Limits and
conservative held-state handling are unchanged. Timing modes remain blocked
for this mesh until that failure is resolved. Exit zero from verify-only
means the deterministic/invariant checks completed; read the separate
contactQualification field before claiming contact success.


### Bounded reference-mesh failure witness

`--reference-mesh-hold-proof [--output fresh-report.json]` is a standalone,
opt-in diagnostic: at most 128 observed ticks on the exact 32/32 slope/wall
reference mesh. Do not combine it with `--reference-mesh` or any other mode.
It reuses the existing all-body collector: the first actually executed failed
query freezes the original and accelerated/exhaustive replays inside the same
borrowed read. Memoized holds cannot satisfy capture. The report retains the
reference geometry/LOD map, body/terrain/stamp/query-limit identities, original
input bits, raw work and replay rows, equality/overflow flags and owner release.
The existing 80-second cooperative deadline and mandatory 100-second hard
parent timeout remain; use a fresh path and sufficient cleanup reserve. Missing
failure, replay mismatch, overflow or incomplete cleanup cannot pass. This is
not a timing, allocation or WP18 acceptance measurement, and does not change the
legacy 1,024/10,000-tick hold routes. Any actual capture still requires its
published bounded plan, reviewed binary/operator and resource coordination.

### Exact second-query diagnostic comparison

`--reference-exact-second-proof [--output fresh-report.json]` is a separate,
opt-in comparison on the same first executed reference-mesh failure. After
unchanged original/accelerated/exhaustive records, it delegates the captured
second capsule/displacement to the existing exact-TOI query with explicit
margin zero, unchanged limits and the same borrowed generation. Only value
copies survive the borrow. No motion, cache result or ordinary response changes.

This adds one diagnostic query to an already instrumented collector; it does
not demonstrate a two-query product step, performance or zero allocation.
`FEASIBILITY_ONLY_NOT_ADOPTION` requires certain Clear. Contact, uncertainty,
Invalid or BudgetExceeded records `NO_GO_NO_RECOVERY_EXPERIMENT`; missing or
incomplete capture remains blocked. Even certain Clear permits only a new,
separately reviewed hypothesis, never automatic recovery or default adoption.
The existing 128-tick/80-second cooperative/100-second hard-parent bounds,
fresh output and first-failure-stop requirements remain mandatory.

### Contacts between bodies

`--body-contacts [--output fresh-report.json]` times the opt-in
[body contacts](../../docs/architecture/loose-body-fleet-runtime.md#contacts-between-bodies). It lets 1,024
rough spheres come to rest in a heap, drops 128 frictionless ones on it and records 2,000 ticks, three times.
It fails when the heap does not come to rest, a warmed step allocates or the runs differ. It is a diagnostic,
not a qualification.
