# WP16 selected-group count reuse candidate · 8 December 2026

Refs #114, #214 and [PR #285](https://github.com/DaveBeusing/Groundwork/pull/285).
Base/default/target: `master`, `c037e10cc7813e9d309573dee4fb0dea8788df93`.

## Bounded change

The existing stable selection already counts every model/material/LOD group.
Expose those counts as an internal read-only span for the same validity window
as the selected references, and reuse them when advancing native draw ranges.
This removes the second scan of the selected `VisibleProp` records in both opaque
and transparent color recording. Empty groups remain in the count order.

The current `VisibleProp` representation and Shared-PBR draw body are preserved,
including full-width material IDs, legacy/material root and PSO changes, slot-1
attributes, per-draw reference offsets, LOD, uploads and fence-safe retirement.
There are no new arrays, compact references, bulk-LOD paths or additional CPU
submission architecture. The frozen #285 branch and its historical data are unchanged.

## Local verification

- **PASSED:** four new count cases compare actual selected records with group ranges,
  including unsorted/interleaved model/material cells, a full-width material ID,
  unused groups, both measured/unmeasured selection, LOD hysteresis, staged replacement,
  abort, commit and a subsequent empty selection.
- **PASSED:** ten CPU-only cases in `PropSelectedGroupCountTests`,
  `PropMeasurementSelectionTests` and `PropSelectionPerformanceTests`, including
  the existing 52,001-instance order and warm allocation controls; zero skips.
- **PASSED:** 221 portable Rendering tests; zero skips.
- **PASSED:** 17 targeted WARP/NVIDIA native cases after merging master c037e10;
  zero skipped. Shared-PBR full-width material keys, UV LOD, rotation/rebase,
  reference offsets, upload rejection/retry and held-fence/signal-failure lifetime
  controls passed. TRX SHA-256: 789D0D86CAB4CAF20F1895A65C8A3A3B86F662CBFE2C395F5A42A77BAF68F9B7.
- **BLOCKED:** current allocation/tail attribution and paired CPU/frame-time effect.
  Required CI must be renewed for this reconciled head.

The new warmed CPU test observes no additional managed allocation or owned-array
payload while consuming the counts. It is not a native render-path allocation result.

## Outstanding disposition

The historical isolated group-count candidate `7940271` already observed 7,856 bytes
in both native candidate arms. Later baseline arms also observed that amount.
Excluding the compact/bulk work from #285 therefore does not remove this blocker;
counter/callback separation from standalone diagnostics is not native attribution.

No present-day total CPU or GPU improvement is claimed. The historical clean
1,786.5-microsecond CPU p99 remains above the unchanged 500-microsecond target;
component quantiles are not additive. This candidate is not technically approved
or production-qualified. ADR-0011's known-blocking-performance rule remains binding.

Before integration, obtain scoped independent review and required CI plus current
material/LOD/reference/fence parity and a disposition of native allocation/scalar-tail
risk. Existing `PropUvMaterialTests`, `PropReferencePersistenceTests` and
`PropMeasurementNativeTests` provide targeted native controls. Coordinate their
hardware window rather than starting a parallel campaign. Full WP16 qualification
and the measured #214 start condition remain open; #214 stays **NO-GO**.

## Reconciled allocation scope

The exported historical allocation total includes DrawProps, DrawDeferredProps
and the GpuDevice PublishRecordedProps scope before SubmitPropMeasurement. The
fourth Begin/End scope wraps final AbortRecordedProps after submission; it does not
alter the already snapshotted accepted measurement and is reset at the next Begin.
This ordering is present in historical runtime190b812, isolated7940271 and current
c037e10. DrawProps includes initialization, upload preparation, selection, reference
writes, draws and memory accounting. Memory accounting is inside the allocation scope but
outside its recording timer. GpuPassPlan construction and TrySetSurface run outside
both measured scopes; their Enum validation and G07's separate post-GC controls do
not establish this observation's cause. A useful next diagnostic must preserve the
original total while attributing bounded phase counters on the same owner/thread,
including publication, with exact QPC/GC boundaries and calibrated positive/negative controls. Recording-time metrics also omit publication and memory accounting; they do not establish whole-owner CPU time. A nonrepeat
leaves attribution open. No new CPU submission architecture or full #285 import is
justified by this result.

## Current reconciliation on 12 December 2026

The candidate is reconciled without a commit against master 95eb528e66badbc43974ad4410218e1219de20b1. The current explicit PropReference equality implementation, allocation phase attribution, alpha-mask and material binding rejection, and Volume optical guards are preserved. The unchanged historical sections above describe their original snapshots.

A separate local CPU harness reuses only the existing PR #285 benchmark source against this candidate. Paired scan/count consumption can measure grouping cost and allocation without importing the compact-reference or bulk-selection runtime. Its results cannot establish native draw, GPU, installed WP16 or #214 acceptance. The coordinated CPU component observation and focused build/test results are recorded below. Native integration readiness is assessed separately.

## CPU grouping component observation on 12 December 2026

**PASSED for the CPU component only.** Six focused CPU tests passed with zero skips. The isolated harness used the repository SDK policy with SDK 10.0.404, runtime 10.0.15 and QuickJitForLoops=false. Four sequential arms ran scan/counts/counts/scan from 11:27:41.452 to 11:31:02.487 UTC within the coordinated 11:27–11:37 UTC window. The same candidate binary and WP16-shaped 53-cell/52,001-instance fixture were used throughout, with 2,000 samples for each phase and diagnostic-selection mode. The Intel Core Ultra 9 285HX reports 24 cores and 24 logical processors. Argument -1 applies no affinity pin. Actual process affinity masks were not sampled.

The harness reuses only the benchmark source from #285 head e15f3f55bc2b07f33d3be28933f5ec4a9d3f5d66 and references this reconciled candidate's Rendering assembly. Its DLL SHA256 is D04255EF0B02D9932B9966607843C3900DA34114DE12030EAD11E7F6883D3963. No compact-reference or bulk-selection runtime from #285 was imported. Source, binary, runtime-config and test-result hashes are retained in component-snapshot.json. The working engine candidate was uncommitted against the exact merged base 95eb528e66badbc43974ad4410218e1219de20b1.

An independent audit reconstructed all 24 CSVs and 48,000 sample windows, verified every reported quantile, and confirmed matching selected counts, serialized visible-output SHA256 and group checksums across the four arms for all six phase/mode cases. All sample allocation windows were zero. This does not resolve the historical native 7,856-byte observation. The mixed fixture was not run.

Each grouping cell below contains measured p50/p99 microseconds in run order. Diagnostic means the existing measured selection entry point was used before the isolated grouping block.

| Phase / diagnostic / selected | Scan 1 | Counts 1 | Counts 2 | Scan 2 |
| --- | ---: | ---: | ---: | ---: |
| Inside / false / 52,001 | 263.6 / 454.3 | 0.3 / 1.6 | 0.3 / 1.4 | 268.3 / 464.2 |
| Inside / true / 52,001 | 270.2 / 455.2 | 0.4 / 2.0 | 0.5 / 2.1 | 260.9 / 420.8 |
| Boundary / false / 16,953 | 64.6 / 138.2 | 0.2 / 1.4 | 0.2 / 1.5 | 66.9 / 199.3 |
| Boundary / true / 16,953 | 62.3 / 105.3 | 0.2 / 1.4 | 0.3 / 1.6 | 65.7 / 176.4 |
| Rejected / false / 0 | 0.1 / 0.3 | 0.1 / 0.8 | 0.1 / 0.8 | 0.1 / 0.4 |
| Rejected / true / 0 | 0.1 / 0.3 | 0.1 / 0.4 | 0.1 / 0.8 | 0.1 / 0.3 |

Count reuse substantially reduces this grouping block for populated selections. Empty selections retain equal 0.1-microsecond medians, with count-path p99 up to 0.8 microseconds versus 0.3–0.4 for scans. These observations do not establish native significance at this scale.

The complete CPU harness interval includes selection, reference-origin reading and grouping. Its p95/p99 microseconds are retained below because its tails do not uniformly improve.

| Phase / diagnostic | Scan 1 | Counts 1 | Counts 2 | Scan 2 |
| --- | ---: | ---: | ---: | ---: |
| Inside / false | 7984.1 / 12840.6 | 8067.4 / 9800.0 | 7302.6 / 8395.0 | 8868.7 / 11371.7 |
| Inside / true | 9200.3 / 13266.7 | 10331.0 / 13042.8 | 10701.7 / 13595.9 | 9104.2 / 10027.3 |
| Boundary / false | 3237.5 / 4980.4 | 3354.7 / 3936.6 | 3756.2 / 4201.4 | 4786.0 / 7215.4 |
| Boundary / true | 3838.7 / 4277.2 | 3710.2 / 4550.6 | 4541.2 / 4929.1 | 4157.8 / 5021.6 |
| Rejected / false | 479.9 / 589.3 | 580.0 / 858.4 | 561.5 / 727.0 | 601.1 / 901.2 |
| Rejected / true | 884.7 / 1169.5 | 800.4 / 843.9 | 916.9 / 1250.0 | 986.0 / 1261.5 |

For example, measured inside-selection p95 is higher in both count arms than in both scan arms, and the second count arm's p99 exceeds both scans. No component quantiles are added or subtracted to infer a total benefit. These CPU intervals exclude D3D12 calls, GPU execution, native owner publication and installed-route acceptance. They must not be compared to the 500-microsecond render-CPU gate as equivalent endpoints.

Retained local evidence under m01-group-count-reuse includes the four stdout JSON reports, 24 raw CSV files, component-run-manifest.json, component-snapshot.json, component-analysis.json and the independent-component-audit.json. All attempts and the unpinned execution setting remain part of the evidence. No additional campaign was run from these observations.

## Remaining integration checks

Native parity and current phase attribution remain BLOCKED pending a coordinated rendering window. Reuse the existing PropUvMaterialTests for full-width material keys, authored UV/LOD, rotation/rebase and held texture retirement. Reuse PropReferencePersistenceTests for stable packed references and rebase, together with the existing rejected-frame/retry, spent-upload-budget and replacement-signal-failure cases in PropTests. Preserve the current alpha-mask/material rejection and Volume optical failure branches. Run the existing measurement pixel/retirement and allocation-trace integration cases without relaxing their strict allocation, loss, completion, debug or live-child guards.

For native benefit and the historical allocation disposition, use the existing measured WP16 fixture and phase attribution against an exact current-base control and this candidate. Retain the original whole allocation counter and accepted retired sample, including pre-submit publication and separate post-submit abort. A positive raw delta remains positive. Require matching scope/QPC/thread identities, a valid completion receipt and zero loss before attribution. A nonrepeat of 7,856 bytes leaves its historical cause open. No new CPU submission architecture, warmup workaround or full installed campaign follows from this component result.

Independent review and required CI must cover the final integrated candidate and target. Native parity, present-day total render benefit, historical allocation attribution and the independent #214 start condition remain open. No WP16, GPU-driven, default or production GO is claimed.
