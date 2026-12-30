# WP17 · Planet generator V4 with a second deposit

Generator 4 is V3 terrain with one more finite deposit material. A game can use it for a resource that is separate from its ore, for example a fuel.

## Use

Construct a `PlanetSeamRecipe` from a `PlanetConnectedRecipe`, a noise scale, a threshold, a minimum depth and a material ID. Create a matching generator-4 descriptor and call `PlanetTerrainGenerator.CreateSeamed`.

- The material ID must be nonzero and differ from the four geology materials.
- The threshold is the minimum signed noise value, as for ore. 32768 disables the seam.
- Prefer a noise scale of the form 2^n or 3 × 2^n. Brick rows then use the vector path.

## Guarantees

- Density, landform, caves and all bounds are those of V3 with the same seed and `PlanetConnectedRecipe`. Only materials differ.
- A seam cell is solid middle rock or ore in V3 and lies at least the minimum depth below the uncarved surface. The seam takes precedence over ore. Shallow and deep rock never contain it.
- V1, V2 and V3 worlds keep their generator, recipe digest and output. A V3 world does not become a V4 world.
- The canonical recipe is `PLS4`, 32 bytes of the connected recipe digest, three little-endian Int32 values (noise scale, threshold, minimum depth) and a UInt16 material. Its SHA-256 is the descriptor's parameter digest.

## Mining

`VolumeOreDepletion` reports both deposits of one edit. `Deposits` counts ore. `SeamDeposits` counts cells of `SeamMaterial`. Either count can be zero. Both are zero only when the host sets `TracksSolidPoints` and the edit changed ground without a deposit. The host stages both counts in one inventory change, or rejects the whole edit. A mined cell of either kind leaves the middle rock material and never yields again after a refill.

The volume checkpoint keeps schema 2 and its row layout. Generator 4 is part of the descriptor, so V3 and V4 saves are mutually incompatible. Restoring an overlay checks each depletion mark against the natural deposit of the selected generator.
