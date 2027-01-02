# Planet generator V5 with continents, sea basins and mountain ranges

Generator 5 gives a planet large landscapes: continents, shelves and basins, beaches, plains, hills and mountain ranges. It replaces the elevation of `PlanetDensityField`. Streaming, meshing, collision, edits, distant terrain and checkpoints work as for generator 1. V1 to V4 keep their generator, recipe digest and output. [#525](https://github.com/DaveBeusing/Groundwork/issues/525), [#594](https://github.com/DaveBeusing/Groundwork/issues/594)

## Use

Fill a `PlanetLandscapeShape`, construct a `PlanetLandscapeRecipe` with the scale and the IDs of the two materials, create a matching descriptor with `PlanetDensityField.LandscapeGeneratorVersion`, and call `PlanetTerrainGenerator.CreateLandscape`.

- **Sea level:** the reference radius of the planet, elevation 0. The field creates the basins, not the water.
- **`SeaPermille`:** the part of the planet below the sea level, for every seed.
- **`MountainPermille`:** the part of the land that ranges may cover. They fade out towards the coast.
- **`SampleLandform`:** elevation of the exact ground.
- **`SampleLandscape`:** height, share of mountains and distance from the coast at a place, for climate, plants and maps.
- **`SampleDistantElevation`:** elevation for drawing from a distance. It costs one control point instead of 64. It differs from the ground by 0.03 cells on average and by up to 3.2 cells on steep mountains. The [distant terrain](../../src/Groundwork.Voxels/PlanetDistantTerrain.cs) therefore uses the real ground for the vertices below near geometry.

- **Rivers:** `RiverScaleCells`, `RiverWidthCells` and `RiverDepthCells`, or all zero for a planet without them. Their water stands at the sea level, so `SampleLandscape` below zero means water for seas and rivers.
- **Lakes:** `LakeScaleCells`, `LakeWidthCells` and `LakeDepthCells`, or all zero for a planet without them. Each lies above the sea and has a level of its own. `FindLakes` gives axis, level and radius of the lakes near a place. Water stands wherever the direction is within the radius and the ground is below the level.
- **Erosion:** `GullyDepthCells`, 1 to 32, is the depth of the channels in the slopes of mountains. `LedgeHeightCells`, 6 to 48, is the thickness of the rock layers that form ledges. Zero leaves either out. 24 and 16 suit mountains of 125 cells. Where the ridges are only 300 cells apart, 20 and 16 keep the distant ground closer.
- **Massifs:** `Reliefs` and `ReliefScaleCells` replace the ridged mountains by massifs with the shape of height maps, such as parts of a public elevation model. A [`PlanetReliefMap`](../../src/Groundwork.Voxels/PlanetReliefMap.cs) is a square grid of 16 bit heights from the valley floor to `MountainHeightCells`. The engine ships none. `MountainPermille` still limits where massifs stand, `RidgeScaleCells` is the distance between the spurs at their edge, and `GullyDepthCells` must be zero, because the maps have their own channels. A small `ReliefScaleCells` costs time at scattered places: with 400 instead of 1,024 cells a distant height took about 8 instead of 2.3 µs, because every place asks for new massifs. [#645](https://github.com/DaveBeusing/Groundwork/issues/645)
- **Deposits:** [generator 6](landscape-deposits-v6.md) puts ore and coal into the same ground.
- **Shapes:** [generators 7 and 8](terrain-shapes-v7.md) add craters, level ground, arches and tunnels that a host places.

The radius is limited to 16,777,216 cells. The highest ground is the sum of plain, hill, mountain and detail heights. Hosts need it to place clouds and orbits.

## How the ground is computed

1. **Large forms** depend only on the direction from the planet centre. A ray from the centre therefore meets the ground once. They use gradient noise with bent coordinates: four octaves for continents, two for ranges, four ridged ones for crests, three for hills.
2. **Control points** lie every eight cells on the canonical lattice. A uniform cubic B-spline joins them, so slopes have no creases. Its weights are positive, so the 64 control points around a box bound the ground in it. Streaming uses this to skip blocks without a surface.
3. **Fine detail** of 28 and 11 cells is added at the vertex. It is strongest in the mountains and weakest at the shore.
4. **Calibration:** 3,456 fixed directions set the shoreline and the edge of the ranges once per field, in about 2 ms.
5. **Rivers**, if the recipe has them, lower the control points. A river follows the line where a smooth noise is zero. Such a line has no end, so the river runs on until it meets the sea or high ground, where its bed rises out of the water. The value of the noise divided by its slope along the ground gives the distance from the middle. Where the slope is small, the river widens into a lake. It is widest at the coast and narrows to a quarter inland.
6. **Lakes**, if the recipe has them, are bowls. A grid gives each cell that crosses the sea level at most one place. The level lies 6 cells below the lowest of 16 points on a ring around it, so the ground holds the water on every side. The bed starts flat at the shore and the bank rises evenly. A body can walk out on at least 23 of 48 sides of every tested lake. A place on a steep slope or close to the sea stays without a lake, and of two that are too close only one remains. Outside of the ring the ground is unchanged except for low spots that are filled up to the bank.
7. **Channels**, if the recipe has them, lower the control points of mountains. The slope of the two widest ridged octaves gives the direction across the slope. Waves in this direction around scattered points, 55 and 35 cells from one channel to the next, form ribs and channels that run downhill, join and end. They fade out on crests, where the slopes of both sides meet, and on level ground. Narrower channels would be lost between the control points.
8. **Ledges**, if the recipe has them, are added at the vertex after the fine detail, only where the ground is mountain. Within each layer the ground first rises slowly and then steeply. This moves it by at most 6 % of the thickness. The layers lean by about 6 degrees against the horizon.

9. **Massifs**, if the recipe has maps, take the place of the ridged octaves. A grid gives each cell that crosses the sea level at most one massif, on land and inside the ranges, with a map, a turn, a mirror image and a height from the seed. A control point takes the highest of the massifs around it, so two that meet leave a valley. From a fifth of its radius outwards and towards the coast a massif sinks into the plain with its whole relief: valleys open first, ridges run out last, and two octaves of ridged noise let spurs reach further. The lowest 8 % of the mountain height ease out into the plain like a slope of fallen rock. Rivers begin in front of a massif.

All steps use binary32 and binary64 additions, multiplications, divisions and square roots in a fixed order without fused operations. Scalar, row and partial sampling give the same bits. A change of this order, of a constant or of a noise needs a new generator version.

Each field keeps up to 2,048 tiles of 64 control points, about 1.3 MB. A tile is an immutable value of its key. A new place allocates its tile once, and warmed queries allocate nothing.

## Identity

The canonical recipe is `PLS1`, the eleven values of the shape in declaration order and the material scale as little-endian Int32, then both materials as UInt16. With rivers it is `PLS2`, and their three values follow as Int32. With lakes it is `PLS3`, and the three values of the rivers, which may be zero, and of the lakes follow. With channels or ledges it is `PLS4`, and the three values of the rivers, the three of the lakes, each of which may be zero, `GullyDepthCells` and `LedgeHeightCells` follow. With maps it is `PLS5`: the values of `PLS4`, the scale and the number of the maps as Int32, then the SHA-256 of each map in order. The digest of a map covers `PRM1`, its edge and spacing as Int32 and its heights as UInt16. A recipe without these values keeps its digest and its ground. The SHA-256 is the descriptor's parameter digest. Checkpoints use schema 1 and carry generator 5 in the descriptor, so saves of V1 and V5 are mutually incompatible.

## Cost

Container with four CPUs, one worker, 810 bricks around the surface per row, complete `PlanetBrickStore.TryGenerate` as streaming calls it. Diagnostic, not a reference measurement.

| Generator | Mean (µs) | p50 (µs) | p95 (µs) |
| --- | ---: | ---: | ---: |
| V1, Far Horizon recipe | 1,160 to 1,180 | 1,230 to 1,250 | 1,520 to 1,590 |
| V5, whole planet | 430 to 460 | 300 to 310 | 980 to 1,040 |
| V5, mountains only | 550 to 560 | 490 to 500 | 1,100 to 1,120 |

24,578 distant elevations, as many as a globe needs, take about 12 ms against 20 ms for V1.

Rivers add 5 % to p95 and 11 % to the mean: 2,098 against 1,992 µs and 1,514 against 1,369 µs, 810 bricks on land, median of 8 alternating runs on the same machine under other load than above.

Lakes cost nothing measurable: 813 against 819 µs at p95 and 296 against 294 µs on average, 810 bricks over the whole planet, median of 8 alternating runs. A tile of control points asks for its lakes once. The first query at a new place computes the lakes around it.

Channels and ledges cost time in the mountains only. With the recipe of a game, ridges 300 cells apart, 24 and 16, and 24 places on each of two seeds, all bricks around a place together take 16 to 27 % longer in the mountains, 1,041 to 1,274 against 898 to 1,001 ms. That includes 1 to 4 % more bricks, because the bounds are wider. Elsewhere the number of bricks is the same and the time differs by 4 to 6 %, about the noise of the shared machine. Distant elevations take about 5 % longer.

Each thread keeps the gradients of the last cell of each noise, about 2.7 kB, because most control points of a tile share their cells. Rows take the distances from the centre four at a time. In the same mountains, with 20 and 16, a brick takes 0.38 instead of 0.50 ms, and 0.29 instead of 0.37 ms on plains. That is less than the 0.44 ms of mountains without channels and ledges before. Measured over 911 and 573 bricks in two alternating runs, for each brick the fastest of nine times, with the same bits before and after.

The distant terrain of a recipe with channels takes the slope of a vertex over half of its cell, which is 2 to 10 cells to each side, and over two cells for other recipes. Channels are narrower than its cells, and a slope at one point would show a random side of them. On two seeds the normals then lie 5.9 degrees off the triangles instead of 7.4 to 7.5, and rock covers 16.4 to 20.3 % in the distance and 16.6 to 20.4 % on the ground.

Massifs 800 cells high from five maps cost about as much as ridges with channels and ledges of 125 cells: 1.20 to 1.24 against 1.42 to 1.44 ms for a brick on a mountain on average, 2.11 to 2.15 against 1.90 to 2.04 ms at p95, 160 bricks each, a warm field, two rounds. A distant elevation takes 2.8 to 2.9 against 1.7 to 2.2 µs. Around a place in the mountains 290 against 277 of 729 bricks may hold a surface.

## Limits of massifs

- A map has to hold a whole massif. What its circle cuts off ends in a slope of the generator, which is steeper than the foot of a real mountain.
- The same map returns several times on a planet, turned, mirrored and with another height and edge.
- On slopes of more than 60 degrees the distant elevation leaves the ground by up to 6.6 cells at 1 of 1,500 places, by 0.45 on average.
- On such slopes a place one cell beside another lies several cells higher. A ray from the centre still meets the ground once, checked on all rays through vertices with steps of up to 7 cells per axis.

## Limits of channels and ledges

- They are shapes of a formula, not the result of flowing water. A channel does not know the area above it and carries no river.
- On three seeds they move 30 to 35 % of the mountain ground by more than a cell. Broad valleys and crests stay smooth.
- Steeper slopes have fewer places for lakes: 4 and 3 instead of 8 and 10 lakes above 60 cells on two seeds. The number of all lakes hardly changes.
- On mountains with ridges 300 cells apart, the distant elevation differs by more than 4 cells from the ground at 10 and 23 of 3,000 places on two seeds, without channels and ledges at 1 and 6. The worst difference is 9.3 cells.

## Limits of lakes

- With a grid of 640 cells and widths up to 160 the test recipe has 111 to 131 lakes on three seeds, 5 to 10 of them higher than 60 cells. They cover about 0.28 % of the planet. Beds stay above the sea level, so low lakes are less deep.
- No river leaves or feeds them.
- The renderer draws one water level so far, so a host has to leave lakes out until it draws several.

## Limits of rivers

- All rivers lie at the sea level.
- Rivers have no current, no falls and no gorges through mountains.
- With the test recipe on three seeds, 78 to 91 % of the river water is connected with the sea. The rest are lakes of more than a hectare. Now and then a river closes into a ring around an island.
