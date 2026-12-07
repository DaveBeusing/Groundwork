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
