# Isolated F/E3 chunk-staging comparison

Source `0607a19c5c0eacd1a3b571d1042fc7eed3adcc89`, tree `0ebbca454f6be734ac52c0f400f47094099d68a8`; [implementation #359](https://github.com/DaveBeusing/Groundwork/pull/359), [CPU/HLSL contract #357](https://github.com/DaveBeusing/Groundwork/pull/357). The six CPU contracts, zero-warning Release build, separate code/math and security/lifetime reviews and [required CI 49563055362](https://github.com/DaveBeusing/Groundwork/actions/runs/49563055362) passed. Actual CI checkout `00ed1037455e7445f91ebe94f9cf9bc75a0f039e` has the same tree. A preflight native poison-expectation defect was fixed before any GPU run; its original record remains local.

Exactly one WARP invocation (34 rows, 39 submissions) and one physical-device invocation (306 rows, 311 submissions) passed: 340 rows and 350 submissions overall, no skips. Both exited 0 with verified empty-job cleanup, no timeout or quarantine. Each retained the prior controls plus two poisoned F-only malformed-count/ID controls with complete current-bin fallback. Independent arithmetic audited all 340 rows, 60 metric summaries and 120 paired comparisons with zero discrepancies.

Hardware phase 1 contains 64 samples per arm, eight per arm in each of eight paired blocks. Medians in microseconds:

| Arm | CPU preparation to submission | GPU G0 to G7 | Direct GPU G1 to G6 |
|---|---:|---:|---:|
| A | 514.400 | 332.304 | 5.056 |
| D | 330.800 | 433.136 | 82.016 |
| E | 279.300 | 521.696 | 170.816 |
| F | 322.350 | 442.208 | 90.672 |

F reduced direct work versus the E control captured in this same invocation by 80.144 us; direct and enclosing GPU intervals were lower in all eight blocks. F staging and finalization medians were 41.504 and 46.912 us. Enclosing intervals were computed directly from integer endpoints, never by summing stage medians. CPU and GPU clocks remain separate.

F remained GPU-slower than both A and D in all eight blocks. CPU preparation to submission was lower than A in all eight, lower than D in five and lower than E in three. The F-versus-E hypothesis has descriptive support; the baseline/production selection remains **NO-GO**. No prior E1/E2 run is pooled into these numbers.

Aligned caller-native precharge was 23,461,888 bytes under 64 MiB. Scoped CPU staging was 29,587,744 bytes under 32 MiB, including the total 8 MiB E2-plus-F blob allowance. No new GPU resource, descriptor, heap, queue, fence or Graph was introduced. All observed added shader/cache blobs were below 1 MiB. Compiler/driver-private memory and physical residency remain unmeasured; these are not whole-process memory caps.

Each invocation reported 53 warnings: seven id1328 and 46 id1418, with zero native errors, corruption, discarded messages or live children. All stored messages were enumerated; retained text contains group counts and two representative descriptions, not 53 individual descriptions. Warnings are preserved, not reclassified as a clean-warning run.

These are instrumented synthetic offscreen observations. Peer resource coordination does not prove global load exclusion or causality. No p99, display, installed, full-reference, R09 or production qualification follows; R09 retains its 50 ms limit. No default, renderer path, package provenance, activation threshold or issue state changed. Raw machine/process metadata and archives remain local; the accompanying JSON/CSVs expose allowlisted aggregates and relative durations only.
