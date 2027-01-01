# Planet generator V6 with ore and coal in the landscape

Generator 6 puts two kinds of finite deposits into the ground of [generator 5](landscape-generator-v5.md). The shape of the ground is that of generator 5 for the same landscape recipe, bit by bit. Only the material of cells in deposits differs. V1 to V5 keep their generator, recipe digest and output. [#548](https://github.com/DaveBeusing/Groundwork/issues/548)

## Use

Construct a `PlanetDepositRecipe` from a `PlanetLandscapeRecipe`, a `PlanetDepositShape` for the ore, one for the seam and the lattice axis through the poles. Create a matching descriptor with `PlanetDensityField.DepositGeneratorVersion` and call `PlanetTerrainGenerator.CreateLandscape`.

- **Where:** `LowlandPermille` applies on the lowest ground that has deposits, `HighlandPermille` from `HighlandCells` up, and the part changes evenly between them. More on high ground suits ore in mountains, more on low ground suits coal below plains. `PolarPermille` is the part that is left at the poles.
- **Never:** below ground lower than `LowestGroundCells`, which is at least 4, so beaches, the sea and rivers stay free, and below lakes.
- **How much:** `FewestCells` to `MostCells` for each deposit, with `ThicknessCells` for its height.
- **How deep:** `LeastDepthCells` to `GreatestDepthCells` for the middle. A deposit whose middle is less deep than half of its thickness shows on the surface.
- **`FindDeposits`** gives material, direction, ground height, depth, radius and size of the deposits near a place, the nearest first. A host can use it to choose a start or to lead the player. It reads the natural ground and knows nothing about mining.

Mining works as in generators 2 to 4: a cell depletes once when its last corner becomes empty, the publication reports it as `VolumeOreDepletion`, and the base material of the landscape stays behind.

## How deposits are placed

1. A grid for each kind gives every cell at most one deposit. A random point of the cell moves along its direction to the ground. Only the cell that holds this place owns the deposit, so none is counted twice.
2. The height of the ground there, the distance from the poles and the lakes decide whether it exists.
3. A deposit is an ellipsoid around the line from the planet centre through that place. Its height follows the depth below the exact ground of each cell, so it keeps its size and depth on every slope. A hash of each cell makes the edge ragged.
4. Where ore and seam meet, the ore takes the cell.

The [distant terrain](../../src/Groundwork.Voxels/PlanetDistantTerrain.cs) shows the rock without deposits. Its triangles are much larger than a deposit.

All steps use binary64 additions, multiplications, divisions and square roots in a fixed order without fused operations. Scalar, row and partial sampling give the same materials.

Every change of the place, size or edge of deposits needs a new generator version. A save names the cells that were mined, and it is refused if one of them no longer holds a deposit. The recipe digest does not cover the code, so a test pins the bricks of 32 deposits.

## Identity

The canonical recipe is `PLD1`, the digest of the landscape, the polar axis as little-endian Int32, then for the ore and the seam the material and the eleven values in declaration order as Int32. The SHA-256 is the descriptor's parameter digest. Checkpoints use schema 2, which remembers mined deposits and placed ground. Saves of V5 and V6 are mutually incompatible.

## Cost

Container with four CPUs, one worker, complete `PlanetBrickStore.TryGenerate`, median of 12 alternating runs of 64 bricks around each of 16 places. Diagnostic, not a reference measurement. The differences lie within the noise of the machine.

| Place | V5 mean / p95 (µs) | V6 mean / p95 (µs) |
| --- | ---: | ---: |
| Highest summits | 668 / 1,411 | 673 / 1,447 |
| Random land | 481 / 1,272 | 482 / 1,211 |

A brick asks once for the deposits around it. Most have none and then cost nothing more. `FindDeposits` within 300 cells takes 34 µs at a new place (p95 85 µs) and about 1 µs at a known one. Each field keeps up to 1,024 places per kind.
