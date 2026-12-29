# WP17-A01 connected relief

Construct a PlanetConnectedRecipe from a WP12 geology recipe and bounded scale and amplitudes. Create a matching generator-3 descriptor and use PlanetTerrainGenerator.CreateConnected. SampleLandform exposes the combined uncarved profile for orbital callers. SampleUncarvedDensity subtracts the same connected relief from the WP12 baseline. Density carving, rock and ore depth, and portal admission use this uncarved density.

The linear profile uses canonical Cartesian X/Z coordinates. It repeats every 256 × ScaleCells and has no chart-dependent branches. It uses two bounded triangular waves and four bands per query. A seeded phase translates the pattern. The tributary branches from the main channel and tapers toward their shared floor. The implementation repeats the feature pattern globally. WYU route and recipe selection remain pending.

Signed coordinates wrap into a nonnegative period before quantization. Wave and envelope divisions truncate toward zero. Bands use the existing integer RoundDivide rule. Valid scales are 1–4096 cells and each amplitude is at most 256 lattice cells. Before reduction each coordinate is at most 2^54 plus the bounded phase. The wrapped coordinate scaled by 256 is below 2^29. Band products fit Int64. Portal margins include a bound on relief change over twelve Manhattan steps, with allowance for the cut's combined X/Z distance and tributary fade.

Streaming proves the sign of sub-blocks without sampling them. For V3 the proof uses `PlanetConnectedRelief.Bound`, which bounds the relief over the X/Z range of a box from the distance to each band at its centre. Every change to a wave slope, band width or the branch weight must keep these bounds valid. `PlanetConnectedFieldBoundTests` compares them with every sample.

The canonical recipe contains PLF3, 32 bytes of underlying geology digest and five little-endian Int32 values in constructor order after geology. Generator 3 requires that digest. V1 and V2 use their existing recipe identity and unchanged golden fixtures. V3 checkpoint dispatch and production streaming, meshing and traversal qualification belong to B01 and C01. Full brick performance qualification and WYU integration remain open.

## Fixed CPU control transects

`PlanetConnectedTransectTests` freezes controls for the existing WYU Ember Ridges
recipe (`CavePlanet.cs` at WYU `df73fdca`): radius 4148 m, scale 2, amplitudes
512/384/256/128 density units; 256 units = 1 m. The underlying flat and geology
parameters match that recipe. No generator, recipe identity or previous golden changes.

For seed 42 subtract `(16,498)` from every tabulated `(X,Z)`; for 20261111
subtract `(82,222)`; for UInt64.MaxValue subtract `(280,38)`. These are frozen
canonical translations, not a feature search. Set Y=4148 for relief sampling.

| Control | Untranslated canonical X,Z | Sampling | Expected contribution / elevation |
| --- | --- | --- | --- |
| Ridge cross-section | -92,128 | X +/-64 m, 8 m steps | crest +512 units (2 m), symmetric shoulders, zero beyond 52 m |
| Main cross-section | 24,128 | X +/-64 m, 8 m steps | floor -384 units (-1.5 m), main component zero beyond 38 m |
| Tributary cross-section | 67,128 | X +/-32 m, 4 m steps | isolated negative floor, 240..256 units tributary; zero outside 24 m |
| Bounded cut | -122,336 | X +/-36 m, 4 m steps; Z +/-24 m controls | cut 128 units maximum, zero beyond 24 m; total ridge remains positive |
| Off-feature controls | 256,128 and 320,128 | two fixed points | all four contributions zero |

Longitudinal Z controls are `[64,96,128,160,192,224,256]` m (32 m spacing).
Their ridge X controls are `[-124,-108,-92,-100,-108,-116,-124]`, main X
`[0,12,24,12,0,-12,-24]`, tributary X `[64,65,67,44,21,-1,-24]`. The ridge
retains its crest and the main its floor. The tributary remains negative and
joins the final main-floor point while its own contribution tapers to zero.

CPU orbital controls use the shipped level-2 cube-grid spacing (16 canonical
cube units; actual metre spacing varies by projection), on +Y (cube Y=512).
For each fixed anchor below, X +/-64 cube units in 16-unit steps forms a nine
sample profile. Entries are `(cube X,cube Z)` in ridge/main/tributary/cut/off order:

| Seed | Fixed orbital anchors |
| --- | --- |
| 42 | (-16,-32), (0,-16), (-128,-112), (-448,-112), (16,0) |
| 20261111 | (176,0), (-144,-32), (128,-16), (256,16), (0,0) |
| UInt64.MaxValue | (16,16), (96,48), (-240,-64), (16,352), (0,0) |

The test uses `PlanetPatchMesh.Build` and the existing three-pass WYU uncarved
height sampling rule. Every resolved profile sample is compared with the zero
of trilinearly interpolated V3 **uncarved** density along the same ray, within
the existing 0.12 m integration-fixture tolerance. Fixed anchor height ranges
are ridge 1.5..2 m, main -1.5..-1.25 m, tributary -1..-0.7 m, cut-bearing ridge
above 0.5 m but below the ridge anchor, and off-feature zero. Each feature profile must
vary by more than 0.5 m, preserving a control against flattening; the off-feature
profile keeps its zero anchor and the same near/orbit comparison without requiring
a feature in its neighborhood.

At the five canonical feature/control columns, depths -4/32/64/112 m below
the reference sphere check shared uncarved relief plus selected density/material
equivalence with V2 geology using the same fixed local elevation. These are
selected CPU equivalence controls, not a global cave/portal equivalence claim.

Control selection is derived from the existing implementation and analytically
specified feature shapes. This is a fixed CPU regression fixture, **not**
independent visual acceptance, published near collision, the actual installed
WYU globe composition, new cross-process brick evidence or reference performance.
Installed fixed visual transects, landing Save/Continue, edit/collision gates
and paired reference budgets in Groundwork #115 / WYU #45 remain open.

## Portable geology and allocation controls

`PlanetGeologyFieldTests` runs the existing WP12 portal, depth-fade closure,
sealed-chamber and entrance-ramp cases for both V2 and nonzero V3 relief.
The V3 fixture uses seed 42, scale 2 and amplitudes 512/384/256/128 with the
existing WP12 test geology. It checks all three portal axes at signed feature
boundaries, independently generated neighbour faces and the full positive
aperture stencil. This exercises canonical density and brick data; it does not
establish published collision traversal or installed WP12 acceptance.

`PlanetConnectedFieldTests` checks zero managed allocations for warmed relief,
landform, uncarved density, carved density and material queries. Its three
seed/scale pairs are 42/1, 20261111/2 and UInt64.MaxValue/4096, with maximum
accepted amplitudes. A retained-reader case checks that a V3 brick cannot
release its payload charge or admit a replacement until the last reader ends.
These controls do not measure the 8 MiB incremental peak across concurrent
landform jobs, native memory or persistent GPU bytes.

The existing V1/V2/V3 recipe and brick goldens remain unchanged. Reference
performance, the three-seed installed route and the remaining WP12 mesh,
collision and persistence gates still belong to Groundwork #115 / WYU #45.
