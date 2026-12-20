# Reference workstation batch

`Measure-ReferenceBatch.ps1` collects the open reference-hardware evidence for
#116, #211, #114 and #212 in one unattended pass. It reuses the existing
harnesses, limits and assertions; it changes none of them and qualifies nothing
by itself.

## Run

Use an interactive Windows x64 session with the NVIDIA reference GPU, AC power,
no other measurement on the machine, a clean checkout of the candidate and
PowerShell 7.2 or later. Python 3 must be on `PATH` (`py -3` or `python`).

```powershell
git switch --detach <candidate-sha>
pwsh -NoProfile -File benchmarks/Measure-ReferenceBatch.ps1 `
  -ExpectedCommit (git rev-parse HEAD) -OutputDirectory D:\measurements\reference-batch-<date>
```

Expected duration is about 45–75 minutes, most of it the fleet protocol and the
density cohort. Each child process has a hard limit (`-ProcessTimeoutMinutes`,
default 30). A failing section is recorded and the remaining sections still run.
`-Section Fleet,Density` selects sections; Fleet and Density also run on Linux
(diagnostic only, `referenceHost=false`).

The script checks that HEAD equals `-ExpectedCommit`, that tracked files are
clean and that every baseline is an ancestor. Baselines are detached worktrees
under the output directory and are removed at the end. Each tree is built once
per configuration with its own `ArtifactsPath`; runs use `--no-build`.
Benchmark programs are built with `TreatWarningsAsErrors=false` because newer SDK
analyzers report CA1869 in them (also on master); this is recorded in
`environment.json`.

## Sections

| Section | Issue | Baseline (default) | What runs | Decision data |
| --- | --- | --- | --- | --- |
| Fleet | #116 | `a7dc7cb` (master before #391) | `--verify-only` on both arms, then `FleetPairs` alternating pairs of the final protocol (5 × 10,000 ticks after 256 warmups, plane and slope/wall) | Unchanged gate: full step p95 ≤ 1 ms and p99 ≤ 2 ms in every repetition, zero prepare allocation; replay and final snapshot hashes must match the baseline |
| Density | #211 | `42016a1` (master before #382) | Identical harness, engine tree switched by `GroundworkRoot`; `DensityPairs` alternating pairs, `DensityIterations` measured iterations; `Compare.py` | Per-pair cold-brick p95 change against the proposed 10 % threshold; Compare.py rejects any output-hash or resource-count difference |
| Props | #114 | `8f74bd7` (master before #390) | 52,001-instance warm selection test in fresh processes, `PropPairs` alternating pairs; the twelve-case balanced cold control matrix (8 December order); `Hardware` prop tests; portable plane-mask/admission tests | Selection p50/p99 per process (selection only, not the 500 µs installed CPU gate); 12/12 cold controls; native pixel/depth tests |
| Orbit | #212 | none | Portable cone/horizon tests; native normal-cone control on WARP and NVIDIA; existing native orbital capture, visibility policy and suppression tests | Bit-identical color and depth with and without the cone, submitted groups a subset, one decision per group; submitted triangles per view |

Tests that need extra preview environment variables report Inconclusive and are
listed as such; they are not counted as passed.
Sections containing such results report `INCOMPLETE`, retaining exact TRX
total/executed/passed/failed/error/timeout/inconclusive/not-executed counters and
individual outcomes. Missing selection p50/p99 or either adapter's four fixed
normal-cone views also prevents `COMPLETED`; failed tests remain `FAILED`.
Other standard TRX outcome counters are retained too; aborted/disconnected runs
fail, and pending or otherwise unfinished outcomes remain incomplete. The batch
exits nonzero if any selected section is failed or incomplete, after saving its
summary and manifest. Unselected sections do not affect that exit code.
Offline reader controls (no builds or native execution):
`pwsh -NoProfile -File benchmarks/Test-ReferenceBatchEvidence.ps1`.

## Output

`summary.md` (one line per section), `summary.json` (all numbers),
`environment.json` (commits, SDK, CPU, memory, GPU and driver, power scheme,
script hash), `sha256-manifest.json`, raw reports, CSVs, TRX files and one log per
process under `logs/`. Keep the whole directory; report the summary and the
manifest hash in the issue.

## Not covered here

The installed WYU comparisons need a verified package that contains #386–#391
and a consumer pin, built into an installer:

- #211: installed R09 movement, first-edit and recovery with
  `scripts/Measure-WyuR09.ps1 -DensityIntervalMode FullSignScan` versus
  `ConservativeProof` in the same installed build.
- #212: installed 1080p A/B/A/C (grouped/no culling versus grouped/culling) with
  CPU and GPU p95/p99 per phase; the consumer must first opt in to
  `enableNormalConeCulling`.
- #114: installed WP16 stress route against the 500 µs CPU p99 gate.
