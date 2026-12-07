# WP16 selected-group count reuse candidate · 7 December 2026

Refs #114, #214 and [PR #285](https://github.com/DaveBeusing/Groundwork/pull/285).
Base/default/target: `master`, `482c3bcd4c0d14e11e5bd6d68bc1eb7dcbc8e7d0`.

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
- **NOT RUN:** native WARP/NVIDIA parity, current allocation/tail attribution,
  paired performance, required PR CI and independent final reviews.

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
