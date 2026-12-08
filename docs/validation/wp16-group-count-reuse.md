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
