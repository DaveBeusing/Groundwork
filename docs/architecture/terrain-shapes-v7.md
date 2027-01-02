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
- **Limits:** a shape reaches at most 512 cells from its middle, and its effect may come closer than 112 cells to at most 31 others. Shapes above each other in the same direction count too. The constructors refuse more.
- **Details:** craters and level ground move the control points, which are eight cells apart. Their radius is therefore at least 16 cells, and a narrow rim becomes lower and rounder: a rim of 3 cells around a crater of 32 cells ends up about 1 cell high. Use solids for sharp edges.
- **Heights:** a high pillar or a deep shaft widens the bounds of the height for the whole planet, also where there are no shapes. Local bounds stay as tight as before, so this matters only for code that asks for the whole range.
- **Water:** the field does not know why a host places a shape. It can dig below the sea level or through the bank of a lake. Hosts keep their shapes away from water.
- **Deposits** keep their place and depth from the ground without solids. A cell that a solid removed has no deposit.
- **From a distance** each direction has one height, that of the outermost surface. A tunnel does not show there, and an arch has no opening until the near mesh takes over.

## How the ground is computed

1. Craters and level ground change the elevation of each control point as the landscape computes it. Bounds, distant heights and the 64 cached control points of a tile include them, so nothing later has to know about them.
2. Solids change the density of each vertex. Each has the exact distance to its surface. Adding takes the smaller of density and distance, removing does the same for air, and both are smoothed where the two are closer than the width of the join.
3. Up to 3.5 cells from its surface a solid has its exact distance, which covers both ends of each edge in fine and coarse meshes. The change ends one cell farther out, or one cell beyond the width of the join. Vertices that lie more than 4 cells inside the ground, or in open air away from both, keep their natural density, because they decide nothing. Where a solid with a wider join applies after another, all three distances of the earlier one grow to that width, so a join sees the exact shapes that it meets. Only long chains of wide joins differ a little, because each join between may lower a distance by up to a quarter of its width: eight dense spheres with joins of up to 32 cells moved a few surfaces by at most 1.4 cells. A test compares the surface of overlapping spheres with joins that are computed without these shortcuts.
4. The density of a box gets its bounds from the distance at its middle and the half diagonal. Streaming skips blocks without a surface as before. A test compares the bounds with the samples of 100,000 random boxes.
5. A grid of 64 cells finds the shapes of a brick or a vertex. In a brick, each bar of 8 x 4 x 4 cells skips the solids that cannot reach it.

Solids compute distances in binary32 relative to the shape, eight vertices at once, and round to density units. Lattice places are exact there. All other steps use binary64. All use a fixed order without fused operations. Scalar, row and partial sampling give the same bits. A change of this order, of a falloff or of a join needs new generator versions. The recipe digest does not cover the code, so a test pins the bricks of twelve places.

## Identity

The canonical recipe is `PSH1`, the generator version and the number of shapes as little-endian Int32, the digest of the landscape or deposit recipe, then each shape in the order of the IDs: ID as UInt32, kind, 1 for adding, and 13 values as binary64. The SHA-256 is the parameter digest of the descriptor. Checkpoints use schema 1 for generator 7 and schema 2 for generator 8. A save of a world is refused if a shape was added, moved or removed, and saves of generators 5 and 6 do not load into 7 and 8 or the other way round. Edits by players lie on top of the shapes and are stored as before.

## Cost

Container with four shared CPUs, one worker, complete `PlanetBrickStore.TryGenerate` with every vertex sampled, for each brick the fastest of 8 or 12 alternating runs after warming up. Joins of 4 cells, shapes of 8 to 16 cells. Diagnostic, not a reference measurement.

| Shape | All bricks that it reaches | The brick in its middle |
| --- | ---: | ---: |
| Crater, level ground | 0 % | 0 % |
| Sphere | 5 % | 7 % |
| Capsule | 6 % | 9 % |
| Box | 5 % | 10 % |
| Ring | 7 % | 11 % |
| Cone | 4 % | 13 % |

The natural bricks take 0.60 to 0.67 ms. Bricks that no shape reaches take the same time as before, within 1 %. Warmed queries allocate nothing.
