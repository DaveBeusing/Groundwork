# Planet generators V7 and V8 with craters, level ground and solids

Generator 7 adds shapes that a host places to the ground of [generator 5](landscape-generator-v5.md), generator 8 to that of [generator 6](landscape-deposits-v6.md) with ore and coal. Craters, arches, pillars, pits and tunnels are then part of the ground: the near mesh, collision, edits, the distant terrain and a globe read the same field. Ground beyond the reach of a shape keeps every bit. V1 to V6 keep their generator, recipe digest and output. [#638](https://github.com/DaveBeusing/Groundwork/issues/638)

## Use

Construct a `PlanetShapeRecipe` from a `PlanetLandscapeRecipe` or a `PlanetDepositRecipe` and up to 65,536 shapes, create a descriptor with its `GeneratorVersion` and `ParameterSha256`, and call `PlanetTerrainGenerator.CreateLandscape`. A host that places shapes on the natural ground first makes a field without them to ask for heights.

| Shape | What it does |
| --- | --- |
| `Crater` | Moves the ground down by a bowl with a raised rim, along a line for a trail. Follows the slope. Two that overlap add up. |
| `Level` | Makes the ground level at a height, as for a pad or a building, and joins it with the slopes around. |
| `Sphere`, `Capsule`, `Box`, `Cone`, `Ring` | Add rock to the ground or remove it, with a smooth join of up to 32 cells. |

- **Identity:** each shape has an `Id`. Shapes apply in the order of the IDs, whatever the order of the list. A recipe refuses an ID that occurs twice.
- **Limits:** a shape reaches at most 512 cells from its middle, and at most 32 solids can reach into one brick. The constructors refuse more.
- **Details:** craters and level ground move the control points, which are eight cells apart. Their radius is therefore at least 16 cells, and a narrow rim becomes lower and rounder: a rim of 3 cells around a crater of 32 cells ends up about 1 cell high. Use solids for sharp edges.
- **Water:** the field does not know why a host places a shape. It can dig below the sea level or through the bank of a lake. Hosts keep their shapes away from water.
- **Deposits** keep their place and depth from the ground without solids. A cell that a solid removed has no deposit.
- **From a distance** each direction has one height, that of the outermost surface. A tunnel does not show there, and an arch has no opening until the near mesh takes over.

## How the ground is computed

1. Craters and level ground change the elevation of each control point as the landscape computes it. Bounds, distant heights and the 64 cached control points of a tile include them, so nothing later has to know about them.
2. Solids change the density of each vertex. Each has the exact distance to its surface. Adding takes the smaller of density and distance, removing does the same for air, and both are smoothed where the two are closer than the width of the join.
3. From `blend + 2` cells to twice that distance the change fades to zero, so a shape ends at a fixed distance and the density has no step there.
4. The density of a box gets its bounds from the distance at its middle and the half diagonal. Streaming skips blocks without a surface as before. A test compares the bounds with the samples of 100,000 random boxes.
5. A grid of 64 cells finds the shapes of a brick or a vertex. In a brick, each block of eight cells skips the solids that cannot reach it.

All steps use binary64 additions, multiplications, divisions and square roots in a fixed order without fused operations. Scalar, row and partial sampling give the same bits. A change of this order, of a falloff or of a join needs new generator versions. The recipe digest does not cover the code, so a test pins the bricks of twelve places.

## Identity

The canonical recipe is `PSH1`, the generator version and the number of shapes as little-endian Int32, the digest of the landscape or deposit recipe, then each shape in the order of the IDs: ID as UInt32, kind, 1 for adding, and 13 values as binary64. The SHA-256 is the parameter digest of the descriptor. Checkpoints use schema 1 for generator 7 and schema 2 for generator 8. A save of a world is refused if a shape was added, moved or removed, and saves of generators 5 and 6 do not load into 7 and 8 or the other way round. Edits by players lie on top of the shapes and are stored as before.

## Cost

Container with four shared CPUs, one worker, complete `PlanetBrickStore.TryGenerate`, for each brick the fastest of several alternating runs. Diagnostic, not a reference measurement.

| Bricks | Without shapes (µs) | With shapes (µs) |
| --- | ---: | ---: |
| No shape in reach | 572 to 620 | 576 to 613 |
| Crater, level ground | 578 to 645 | 580 to 634 |
| Sphere | 576 to 579 | 655 |
| Capsule | 579 to 596 | 672 to 687 |
| Ring | 570 to 571 | 695 to 711 |
| Box | 581 to 589 | 715 to 738 |
| Cone | 575 to 577 | 755 to 793 |

Craters and level ground cost nothing measurable. A brick with one solid takes 14 to 38 % longer, and with one to three random shapes 14 to 15 % in the median. Only the bricks around a solid pay that. Warmed queries allocate nothing.
