# Bounded solver executable fixture

Headless .NET 10 Release fixture for Groundwork #216. It consumes the optional `Groundwork.Physics.Bepu` module, the approved [ADR-0013](../../docs/adr/ADR-0013-bounded-local-physics-solver.md), and the [solver contract](../../docs/architecture/bounded-solver-adapter-contract.md). No renderer, GPU, game assets or test-framework dependency is needed by this executable.

```powershell
dotnet restore benchmarks/Groundwork.SolverPrototype --locked-mode
dotnet run --project benchmarks/Groundwork.SolverPrototype -c Release --no-restore -- --verify-only
dotnet run --project benchmarks/Groundwork.SolverPrototype -c Release --no-restore -- --output artifacts/solver-prototype/measurement.json
dotnet test tests/Groundwork.Physics.Bepu.Tests -c Release -p:RestoreLockedMode=true
dotnet test tests/Groundwork.Voxels.Tests -c Release -p:RestoreLockedMode=true --filter FullyQualifiedName~VolumePhysics
```

The shared host uses real Core BeginTick/CommitResults publication, `VolumeWorldRoot.WithState`, reader admission, late terrain checks and immutable actor roots. It is synchronously owned; terrain/view/edit/stop and actor publication are serialized. A controlled clock keeps timing/deadline inputs reproducible; measured CPU times use Stopwatch. This is a finite reference host, not installed WYU qualification or unrestricted concurrent production integration.

| Scenario | Bodies / source elements | Purpose |
| --- | --- | --- |
| contacts | 2 / 2 | Equal sphere collision proxies approaching at ±0.1 m/s |
| gravity | 1 / 1 | Quader falling onto authoritative finite terrain under -Z gravity |
| constraint | 2 / 2 | Ball socket with opposite tangential velocities |
| rebase-pause | 1 / 1 | Slow canonical travel, deterministic physics-origin changes, 100 paused calls, independently forced presentation rebases |
| edit-coverage | 1 / 1 | Closed aggregate mass edit, terrain replacement/burial/recovery and revoked/restored coverage |
| fleet-max | 16 / 64 | Maximum body/element load, four cuboids per body |

The terrain is an exact finite volumetric plate; it does not pretend an infinite plane or replace published collision with an analytic height proxy. Sources freeze dimensions, initial states, wrenches and event ticks. Sphere proxies keep the aggregate inertia; the equal-mass collision reference checks normal momentum/approach, not an unstated solid-sphere rotational model.

`--verify-only` runs two 10000-call traces per scenario, reversing equivalent paired inputs and disabling presentation rebases for the control. Traces include status, terrain revision, ordered contact points and every committed body state. It fails on different hashes or unexpected statuses; unit tests additionally assert actual physics/presentation rebases and analytic contact/constraint bounds. Quantization uses ties-to-even signed little-endian int64: 1e-4 m, 1e-6 quaternion/normal components, 1e-4 linear/angular momentum units and contact depth. The promise is same build/runtime/architecture repeatability.

Full mode performs 256 warm-up calls followed by five repetitions of 10000 measured complete host steps per scenario. p50/p95/p99/max use nearest-rank percentiles. The stopwatch region includes terrain snapshot and density queries, solver reset/rebuild/solve, recheck, Core publication/observer and next BeginTick, plus applicable pause/edit/hold events. Initial terrain construction and replay hashing are outside timing. Raw chronological samples are retained as gzip CSV alongside the JSON, with hashes. Warm/end pool capacities expose plateau behavior.

Allocation counters cover the calling thread, including immutable host publication objects. Zero heap allocation for the complete Core host is not claimed. Pool capacity is retained upstream buffer storage, not total process memory. Sampled managed memory is not a peak. OS high-water marks include the whole executable, runtime, JIT, measurement arrays and all fixtures. The optional caller retention ceiling is checked after allocation and cannot enforce a transient byte quota.

Measurements are diagnostic workstation observations, not newly approved time budgets. The existing #116 sphere and #88 protected terrain limits remain independent. See [the retained validation record](../../docs/validation/bounded-solver-adapter.md) for source/package identities, failed attempts, raw evidence and limits.
