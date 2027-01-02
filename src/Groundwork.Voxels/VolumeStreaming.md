# WP11 volume streaming

VolumeStreamingCoordinator composes immutable terrain with Core's world root. Groundwork.Voxels depends on Core for this authority. The existing standalone address, field and brick APIs continue to work.

## Host sequence

1. Configure VolumeStreamingLimits with disjoint baseline, movement, first-edit, recovery and speculative envelopes. Every dimension, including retained and retiring data, must fit the total. Candidate storage covers every envelope's retirement slots.
2. Select a bounded canonical window with VolumeStreamingSelection.Select. Pass the last selection for distance hysteresis. The support halo remains fine regardless of visibility.
3. Start each replacement with ChangeView, even when reusing the same origin, to revoke the prior view and close coverage. Call TryStage with the complete resource vector and mesh payload ceiling before dispatch. Execute the returned work outside authority locks, normally in Groundwork.Jobs. Dispose undispatched work. Use JobDispatchReservation to keep worker and queue headroom for protected handler IDs. Speculation cannot borrow that dispatch capacity or protected resource envelopes.
4. Confirm matching provider mask readiness, seal Core's CommitResults candidates, and call TryPreparePublication. Supply the host's composed gameplay root and dispositions when ordinary ECS work is present. Core.TryFinalize performs the sole authoritative swap. The permit orders cancellation and Stop against the swap and records its finalized stamp without a callback.
5. Register a frame for the committed generation and current view. Acknowledge only a successful provider Present and Signal. Call BeginTick after Core finalizes the next BeginTick barrier to revalidate evidence and open coverage. Use the [C02 collision and movement API](VolumeCollision.md) to validate and publish the player against that same generation.
6. Keep the frame registration alive through GPU settlement. Reader leases pin old generations. Stop closes admission and cancels work, while runtime custody remains until workers and retained readers settle.

The coordinator builds the portable 3D window at B01 strides 1 and 2. Renderer submission and broader planetary presentation belong to C03. Terrain brushes and their coupled ECS edits belong to D01. The publication root already binds plan, density, material, terrain revision, view, origin and frame evidence.

## Conservative density intervals

`PlanetDensityField.GetDensityInterval` bounds all quantized density vertices in
an inclusive lattice box. A box is surface-free only when its upper bound is
negative or its lower bound is nonnegative; zero remains non-solid. The radial
extrema use the scalar sampler's exact integer norm rounding. The elevation
envelope includes the complete recipe amplitudes and interpolation quantization.

Brick generation uses that proof for the complete closed 33³ sampling domain,
including shared upper faces. Sparse edit overlays widen it with every density
write in that box. Material changes do not imply density changes. Custom sources
and V2/V3 cave/connected fields currently decline analytic proofs; an uncertain
interval uses the existing final-sample sign scan. Selection retains its complete
rectangular window and mandatory collision-support halo, regardless of the proof.

Every requested density and material is still sampled exactly, stored and charged.
This avoids redundant derived sign classification, rather than replacing samples
with a constant or omitting bricks. The existing mesher skips regular and
Transvoxel cases only after a same-store/shared-face validated sign proof. Their
sign stencils stay inside the closed brick; gradient/material halos remain exact
for triangles emitted by adjacent mixed bricks. Independently borrowed stores
retain the existing conservative extraction fallback. Brick and mesh reuse,
revision, plan/save identity, collision authority and lease retirement are unchanged.

Profiled generation reports `IntervalProvenBricks` separately from
`SurfaceFreeBricks` (analytic or exact-scan classification). Neither count
represents omitted canonical sampling or guarantees that a later plan skips a
brick. See [the portable investigation](../../benchmarks/Groundwork.DensityIntervals.Benchmarks/README.md).

For a same-package diagnostic comparison, the `PlanetBrickStore` and
`VolumeStreamingCoordinator` constructor overloads accept an immutable
`DensityIntervalMode`, exposed as `IntervalMode`. Existing overloads retain
`ConservativeProof`; `FullSignScan` skips only analytic interval evaluation and
classifies the same final samples with the existing sign scan. The source object,
canonical row/material sampling, mesher early-outs, edits, reuse, lease accounting
and terrain/save identities are unchanged. The coordinator passes its mode to
every new store, including editable and restored worlds; no environment variable
or timing-based mode selection occurs in the engine.

`FullSignScanBricks` counts newly generated bricks that used the final-sample
classification, including uncertain analytic results. Together with
`IntervalProvenBricks` it accounts for every successfully newly generated brick
in a detailed profile. Imported or already-known bricks contribute neither count.
Report these separately from `SurfaceFreeBricks` and reuse; changing the mode
does not imply that canonical samples or mesh work were omitted. This comparison
option does not introduce a production performance threshold or activation gate.

## Distant terrain preview

`PlanetDistantTerrain.Build` creates an optional coarse sheet around one near window. It is an unqualified
opt-in preview for drawing only. Terrain staging without the sheet is unchanged.

The host builds the sheet on a worker and passes it to
`D3D12Renderer.TryStageVolumeTerrain(generation, groundFog, distant, out distantIncluded)`. It then raises
`VolumeCamera.FarPlane` to about three times the range of the sheet. Close to the far plane the foreground composite
cannot prove a stored depth and leaves the hills without haze. The result depends only on the source, the window and the
range. Reuse it for every generation with the same window, including edits.

- **Source:** the uncarved landform of a V1, V2 or V3 field. Caves and edits outside the window are not shown.
- **Range:** 128 to 1,024 cells, at most half of the planet radius. At the end of the range the ground stops, unless the sheet continues to the horizon.
- **Spacing:** 4 cells near the window, then one sixteenth of the distance, at most 20 cells.
- **Rough ground:** an overload takes the largest number of triangles. It halves cells in which the slope changes by more
  than 0.5, those that look roughest from the window first, until the sheet has that many. Cells beside them meet the new
  vertices, so no gap opens. Level ground, cells narrower than 6 cells and cells at the window stay as they are. The
  limit never removes triangles of the plain sheet. Without it the sheet is the same to the last bit as before.
- **To the horizon:** the overload with a `PlanetHorizon` continues the sheet with patches of 16 by 16 cells on the six sides of
  a cube that is blown up to a sphere. A patch is halved while its error, seen from the window, is larger than one limit for
  the whole view. The limit starts at 0.002 and grows until the patches fit `horizonTriangles`. The coarsest view needs 13,000
  to 29,000 triangles on a planet with 8 km radius and sea and 43,000 to 64,000 with 65 km. A short sheet needs more, and so
  does a field without a landscape recipe, because its highest and lowest ground are unknown: 47,000 to 56,000 on a planet with 4 km radius
  around a sheet of 400 m. With fewer there is no ground beyond the sheet and `ReachesHorizon` is false. Patches below the curve of
  the planet are left out, and with `hasSea` also those below the sea. The first cells lie below the edge of the sheet. Patches do not depend on the window. Keep one
  `PlanetHorizon` for each field, and the next window reuses them. Without it nothing changes. The far plane has to reach
  the farthest vertex. Depth is stored without a reversed range, so at 4 km with a near plane of 8 cm one step is about 12 m
  ([#633](https://github.com/DaveBeusing/Groundwork/issues/633)).
- **Smooth levels:** up to 1.5 times the limit a patch lies between its own shape and that of the wider patch it came from, and at
  the limit it has that shape. Corners move straight to their places on the triangles of the wider patch, normals with them, and the
  diagonals of its cells are kept. Materials do not blend. The share depends only on the field and the window. The step is that of
  the window, so no shader takes part. On three walks of 24 windows, 32 cells apart, with 120,000 triangles, 0.15 % of the places
  beyond the sheet moved by more than one pixel between two windows, 6.3 at most. Now it is one place in 27,000, by 1.01.
  Normals turned by 12.5 degrees at p99.9 and now by 3.1. The mean error rises from 0.22 to 0.26 pixels, because patches in between are less exact.
- **Exact edges:** patches that share a side differ by at most one level, and a wider one is divided if need be. Its parts then keep its
  shape. Where patches meet, all take the largest share among them, and beside a wider patch the finer one has its shape and leaves out
  every second vertex. So each edge has the same two vertices on both sides, to the last bit, also between two sides of the cube.
  Strips that hang down from the edges are not needed. Their triangles go to the ground: with 120,000 triangles the mean error at eight
  places falls from 0.187 to 0.174 pixels and at p95 from 0.69 to 0.62.
  When a neighbour changes its level, the first row of cells is cut in another way at once. In a review with windows half a cell apart
  that moved single places by up to 1.27 pixels.
- **Join:** the sheet reaches a few metres under the edge of the window. Cells that touch the window lie one cell
  below the landform, so near terrain covers them and no gap opens.
  Within two cells of the height of the sea or a lake they lie only half that height below it, and at least a tenth of a
  cell. So a flat beach around the window stays dry.
- **Own surface:** `WithSurface` returns the same ground with a color and a height that the host chooses for each place, such as the
  crowns of a forest behind the last single trees. Without it the color policy of the renderer also colors distant ground, which
  must look the same under near trees. Call it on the worker that built the ground. It asks once for each place, on several
  threads, and gives the distance from the middle of the window and the width of the cells there. Patches that meet have the same
  vertices, so they stay together at any rise. Places below the edge of the window and the first ground below the end of the sheet
  never rise, normals stay those of the landform, and the original ground does not change.
  The change from one window to the next is not blended, so let a surface appear over a wide band. With 95,820 places the work
  around the policy took 35 to 110 ms on four shared CPUs after the first window.
- **Credits:** the renderer adds the sheet only when the staged generation has enough native and packing credits
  left, with the same appearance as the near terrain. Otherwise it stages the near terrain alone. The host owns the
  managed memory of the sheet.
- **Authority:** collision, publication, fine coverage and near-clearance proofs do not use the sheet. The optical
  admission includes its bounds. Fewer sky tiles can be certified when distant hills are high.
- **One mesh:** ground to the horizon is part of the sheet. If the credits do not suffice for both, both are left out.
- **Air and clouds:** the foreground composite treats drawn hills like near terrain. Haze, clouds, aurora and fog in
  front of them are shown, so the edge of the near window has no color step.

Measured in a Linux container on 16 places of four V1 planets with 4,096 m radius and a range of 400 m: 13,900 to
14,800 triangles, 1.8 MB of native vertices with texture data, and 34 ms for one build (median). Between 120 and
400 m, 99 of 100 sampled points are less than 0.17 degrees from the exact landform as seen by the viewer.
These values are diagnostic and do not qualify a performance budget.

The way to the horizon, measured in a container with four shared CPUs on a V5 planet with 8,192 m radius and massifs up to
800 m, seeds 42, 7 and 3, sheet 1,024 m, `horizonTriangles` 120,000: the first window takes about half a second (seed 42: 0.45 and 0.53 s from
2 and 300 m) and computes 1,000 to 1,400 patches. Later ones take about 30 ms more than the sheet alone, 105 to 138 against 82 to 129 ms, with 0 to 84 new patches after 64 m.
The farthest vertices lie 4 to 8 km away, and the error limit ends near 0.008. Software images from 100 and 300 m above
the ground have no hole.

Measured in the same way on 12 mountain places of two V5 planets with 8,192 m radius, channels and ledges. The errors are
means over the triangles, weighted by their size as seen from the window:

| Range | Limit | Triangles, mean / most | Build, median | Allocated | Normals off | Height off |
| --- | --- | --- | --- | --- | --- | --- |
| 400 m | none, plain | 14,600 / 15,100 | 54 ms | 2.1 MB | 9.8 degrees | 0.89 m |
| 400 m | 60,000 | 36,600 / 44,100 | 147 ms | 7.1 MB | 7.4 degrees | 0.54 m |
| 1,024 m | none, plain | 42,100 / 42,600 | 137 ms | 5.8 MB | 10.5 degrees | 1.05 m |
| 1,024 m | 60,000 | 59,900 / 60,000 | 217 ms | 13.8 MB | 9.0 degrees | 0.77 m |
| 1,024 m | 80,000 | 78,000 / 80,000 | 298 ms | 15.6 MB | 8.1 degrees | 0.65 m |
| 1,024 m | 1,000,000 | 95,300 / 115,600 | 356 ms | 18.7 MB | 7.7 degrees | 0.60 m |

On plains a sheet of 1,024 m has 46,700 triangles on average with any of the two larger limits. Each triangle takes up to
about 126 bytes of the native credits. If the near terrain leaves too few, the renderer draws no sheet at all, so choose the limit to fit.

## Accounting and evidence

CPU credits include brick arrays, plan/request metadata, one validated triangle count per mesh region, mesh references and the reserved mesh payload. Plan validation records counts for the layout that passes the winding check, including recalculation on the all-fine fallback. Native/upload/retirement amounts are admission credits for later provider ownership. They are not measured physical GPU usage. Q01/Q02 establish production limits and reference-hardware qualification.

A bounded event FIFO stores view identities, generation, terrain revision and frame identity. Its reserved commit cell resolves from Core's atomic permit outcome. A full FIFO closes the journal epoch and retains terminal evidence. Consume events to return journal capacity. This is independent of diagnostic logging.

Late or canceled workers cannot publish and return credits only after disposing prepared artifacts. A committed root remains the authoritative save cut even while its view is held. Retained mesh and density readers stay valid until disposal.

## Reuse from a private build

When the host already needs a private build, it can admit it with `TryStagePrivate` and explicitly pass the completed work to the publishing job's `ExecuteReusing`. Dispose private work after its last use, including successful execution. The donor stays under its own reservation and cannot enter publication or native preparation. The recipient keeps its complete reservation and falls back to sampling and meshing if no compatible donor can be borrowed.

Reuse requires the same coordinator, view, source instance and base overlay. A staged edit invalidates any brick whose density vertices or material cells intersect its writes. Mesh reuse also checks the final LODs of the region and its face neighbors, the plan window used for clamping, and the gradient halo. Each recipient binds reused triangles to its own plan and revision. Without an edit, identical ordered requests and complete brick hits also let it take the donor's validated strides and triangle counts. Otherwise it prepares its plan regularly. Meshes that keep their triangles also keep the collision bounds, hierarchy and fingerprint of the donor. Brick arrays are shared, also when only some of their blocks are sampled: either store copies such an array before it samples another block. Every generation still charges its full payload. The detailed execution profile reports adoption separately from output equality.

Work staged with `TryStagePrivateAhead` can call `ExecuteReusingPublishedAhead` to start from the committed terrain. It takes over published bricks, every mesh whose window, final strides and face neighbors are unchanged, and the plan of an identical window. The rest is sampled and meshed. It borrows the committed generation through a bounded reader lease until the call returns, so the retired generation keeps its credits for that time. A view change does not end the reuse. Another renderer epoch, terrain revision, overlay or sampler does, and the call builds everything itself. The result stays a donor without publication authority.

`MaximumWorkers` lets one job sample bricks, check its plan and build meshes on several threads. The default is one, on the calling thread. The others come from the thread pool, so `JobDispatchReservation` does not cover them and the host has to choose a number that leaves room for its own work. The job stays one density and one mesh job in the resource vector, because its payload and mesh ceilings do not change. Terrain, plan identity, reuse and mesh order do not depend on the number. The first failure or cancellation stops the other threads before the call returns and releases the reservation.

A private build can call `ExecuteDetailedProfiledReusingPublishedBricks` when rebuilding coverage from the committed terrain. The committed root can supply immutable bricks after a view or renderer switch if the sampler instance, overlay and terrain revision match. The donor is borrowed through a bounded reader lease. An unavailable donor or a missing brick falls back to sampling. The private build keeps its full reservation and builds its own mesh plan and meshes. This does not grant the private build publication authority.

`ExecuteDetailedProfiledReusingPublishedTerrain` can also reuse the committed plan and meshes. It requires identical ordered requests and complete brick hits under the same overlay. Identical requests fix the window used to refine the overlay and clamp gradients and materials. The recipient binds the validated final strides, counts and immutable triangles to its own brick leases, and still charges its own mesh and metadata budgets. A changed window or stride, a missing brick, or an unavailable reusable plan uses regular planning and meshing. The detailed profile records plan reuse alongside per-brick and per-mesh reuse.
