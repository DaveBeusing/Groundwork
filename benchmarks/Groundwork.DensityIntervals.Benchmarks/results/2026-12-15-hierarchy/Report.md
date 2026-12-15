# Issue #338 portable hierarchy screening

**PASSED** for the portable regular-cell parity controls. **SCOPED CANDIDATE ONLY** for selected fixtures; production activation remains **NO-GO**. No R09, mesh extraction, transition, collision, runtime p99 or GPU benefit is established.

Measured source `5aca72b87779cdd476ef1f0cb60dd9a22ab60998`, base `47f5a668df8dc03775bc1b71fdbbd36144f87780`; Release benchmark SHA256 `91235557952A28878B43C52FEF086EE2F1D319F5C9B89C8B3613347ED220E29F`. Release build and portable synthetic/canonical/mixed-LOD input parity passed. Required CI [49512141179](https://github.com/DaveBeusing/Groundwork/actions/runs/49512141179) passed the same implementation; final documentation-head CI is tracked on PR #350.

The peer-coordinated CPU window was 10:00–10:05 UTC on 15 December 2026; the single process finished by 10:00:31, exit0. Intel Family6 Model198,24 logical CPUs, affinity16777215, normal priority, Balanced power scheme, .NET10.0.15, Windows10.0.26300. Settings were observed, unchanged. Peer workload exclusivity does not exclude global background activity.

All648 observations (27 fixtures ×3 levels ×8 pairs) and81 decisions are retained in `raw-evidence.zip`, together with pre-run environment/context and the standard-library verifier. `paired-summary.csv` records each fixture/level, including failures. Output hashes match across all levels and repetitions. Cold pairs alternate order; each separately alternated warm arm receives one immediate untimed prime. Cold totals include metadata construction and common canonical generation. Edited cases charge a full derived rebuild; no incremental update saving is claimed. Existing whole-brick proofs are common and untimed, so homogeneous skips are not counted as new benefit.

| Finest cells | Scoped candidates /27 | Visit reduction in candidates | Median paired cold candidate/baseline | Median paired warm candidate/baseline |
|---|---:|---:|---:|---:|
|32|0|0|No new skip|No new skip|
|16|14|50–75%|0.6472–0.9936|0.2656–0.5357|
|8|18|59.375–90.625%|0.5891–0.9866|0.1097–0.4709|

A scoped candidate requires all eight paired observations to show ≥20% fewer relevant visits **and** lower cold and warm time. Level8 passes that screen on all eight edited halo bricks; level16 passes on four. Thin cold margins and a single short cohort require independent controlled reproduction before integrating acceleration. Other fixture/level decisions remain NO-GO. Nearest-rank n8 p95 and p99 both equal the maximum; these are descriptive tails, not percentile qualification.

Logical metadata payload is16/144/1168 bytes for1/9/73 nodes. Finest16/8 construction reads39,304/46,656 exact samples. Raw rows distinguish build/current-thread allocations, canonical charged payload and logical old+new metadata payload; the latter is not physical peak memory. Every store settles leases and returns charged payload to zero. Canonical density/materials and all product paths are unchanged. Metadata identity, closed boundaries and edit-halo semantics are shared with the separate portable #340 oracle; ray zero-locus skipping additionally requires strictly positive minima.