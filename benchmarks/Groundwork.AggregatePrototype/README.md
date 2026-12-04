# Aggregate rigid-body executable fixture

Headless .NET 10 Release fixture for [Groundwork #187](https://github.com/DaveBeusing/Groundwork/issues/187), using the portable [prototype contract](../../docs/architecture/aggregate-rigid-body-prototype.md). No renderer, native physics library, game assets or test-framework dependency is needed.

From the repository root:

```powershell
dotnet restore benchmarks/Groundwork.AggregatePrototype --locked-mode
dotnet run --project benchmarks/Groundwork.AggregatePrototype -c Release --no-restore -- --verify-only
dotnet run --project benchmarks/Groundwork.AggregatePrototype -c Release --no-restore -- --output artifacts/aggregate-prototype/measurement.json
dotnet test tests/Groundwork.Voxels.Tests -c Release -p:RestoreLockedMode=true --filter FullyQualifiedName~Aggregate
```

`--verify-only` runs two 10,000-tick replays of each scenario with reversed construction input order and with/without presentation rebase. It fails on different hashes, rejected fixture steps or excessive quaternion normalization error. Unit tests additionally verify analytic mass/inertia, force response, total angular momentum, input validation, edits, pause, tensor inversion and torque-free energy drift. The executable shares the fixture source with those tests, not the test framework.

| Scenario | Bodies × elements | Input |
| --- | --- | --- |
| isotropic | 1 × 1 | Unit cube; force/torque-free coasting |
| anisotropic | 1 × 1 | 1 × 2 × 3 m cuboid; force/torque-free rotation |
| gravity | 1 × 2 | Uniform -Y gravity, no propulsion wrench |
| wrench | 1 × 64 | Constant world force and torque |
| edit-pause-rebase | 1 × 2 | 100 paused calls, one closed mass/COM edit, presentation rebases |
| fleet | 64 × 1 | Force/torque-free cubes |
| fleet-max | 64 × 64 | Maximum 4096 elements; force/torque-free anisotropic bodies |

Every body begins at canonical X=1,000,000+10i m, Y=200 m, Z=-300 m, v=(2,1,-0.5) m/s and omega=(0.13,0.21,0.34) rad/s. Individual elements have mass 2 kg and centres spaced 0.5 m along local X. The edit changes the second element to 3 kg at X=0.75 m. Explicit links, rather than geometry overlap, define each rigid component. Sources declare the exact gravity, wrench and quantization values.

Full mode performs five repetitions of 10,000 measured fleet steps per scenario after 256 warm-up steps per repetition. p50/p95/p99/max use nearest-rank percentiles. The stopwatch region includes fixture status/normalization checks and, where applicable, the closed edit or rebase. Hashing and initial fixture construction are outside step timing. Rebuild costs for 1/2/64 parts use 256 warm-up builds followed by 5000 complete validation/topology/mass-property builds each.

Allocation counters cover the calling thread. Build/rebuild intentionally allocate; the edit scenario includes one allocating rebuild. Scalar payload estimates exclude headers, references and shared infrastructure. Construction-plus-warmup cumulative allocation bounds include temporary topology scratch. Managed total-memory samples are not a peak. OS process high-water marks cover the entire executable including runtime, JIT, measurement arrays and all fixtures, and cannot be interpreted as incremental physics peak memory. Timing and memory observations are not approved production budgets, and this executable does not qualify an installed WYU build.

See the [acceptance evidence](../../docs/validation/aggregate-rigid-body-prototype.md) for the recorded machine, source snapshot, hashes and measurements.
