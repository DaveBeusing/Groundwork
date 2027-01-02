# Plants in the wind

`VolumeCamera.PropWind` moves the near meshes of props that have `D3D12PropAsset.NearWind`. Trunks sway slowly, branches bend by their stiffness and leaves flutter. It is off by default. A stream without weights, a frame without wind and wind of strength zero draw with the same shaders, constants, number of draws and pixels as before. [#617](https://github.com/DaveBeusing/Groundwork/issues/617)

This is an opt-in preview. Its GPU time holds the limit on the reference laptop.

## Use

```csharp
var weights = PropWindWeights.Create(near, vertices, new PropWindBend(Trunk: 0.14f, Branch: 0.3f, Leaf: 0.5f));
var asset = new D3D12PropAsset(model, near, far) { NearWind = weights };
// Each frame:
camera = camera with { PropWind = new RenderWind(direction, strength, seconds, travelMeters) };
```

- **Weights.** Each vertex names the root, the direction and the flexibility of its branch, and the root of its leaf. These values must be equal for all vertices of a connected part, otherwise the part tears. Weights take 16 bytes per vertex in a stream of their own. The mesh stands on its origin and grows along the Y axis. A blade of grass is a branch whose root lies on the ground.
- **Wind.** The host gives one direction, a strength, the time and the distance that the air has moved so far. Add up the velocity of the wind for that distance. Gusts then cross the ground with the wind and do not jump when it turns.
- **Other effects.** `RenderWind.Gust(place)` gives the gust at a canonical place from 0 to 1, so that sound and particles follow the gusts that bend the plants.
- **No state.** The renderer keeps nothing between frames. Plants stand still while the values do, and continue where they stopped.

## Movement

`PropWind.hlsli` moves the vertex before the unchanged position code of props places it. `PropWind.Bend` is its CPU reference.

| Layer | Movement | What keeps its length |
| --- | --- | --- |
| Leaf | turns around its root, 2.3 times a second | the whole leaf |
| Branch | turns around its root, downwind and a little up and down | the whole branch with its leaves |
| Trunk | bends into an arc around the foot; tall plants swing slower | the line along the trunk |

- **Gusts** are four waves of 47 to 113 m in canonical space. They are sampled once per plant. Phases are reduced to fractions in double precision for the local origin, so a new origin moves nothing. Each plant, branch and leaf gets its own phase from its place, and instance data stay as they are.
- **Far mesh.** It stands still. The movement fades out between 70 % of `NearEnter` and `NearEnter`, so the change of detail starts from a plant at rest.
- **Shadow.** The shadow maps include the same function and read the same constants. A map is drawn again only while the wind moves a plant that casts into it. Plants beyond `NearEnter` stand still and do not count. While time and eye stand still, both maps are kept.
- **Received shadows.** With `PropReceiveShadows` a moving plant receives the same shadows as one at rest. That needs one more root signature and pipeline, created in the first frame that uses both. If that fails, moving plants stay lit as without the option.
- **Bounds.** `PropWindWeights.Radius` holds every vertex in any wind. The model sphere grows to it, which culling, fades, shadows and the bounds for optical passes use. A model whose sphere is already larger keeps it.

The vertex shaders of props at rest keep their reviewed [position profile](precise-prop-position-profile.md). The moving variant ends in the same position functions, but it is not part of that profile.

## Limits

- Only opaque props without a material. Props with material textures or an alpha mask stand still.
- [Textures on props](prop-sunlight.md#textures-on-props), such as bark and outlined leaves, move with the plant, and so does the outline
  in the near shadow. Their normals stay as they are at rest, so the light on a leaf does not change while it turns.
- If the shaders or the constants cannot be created, plants stand still in color and shadow.
- There is no motion for the temporal antialiasing of #582 yet. It looks for the last image of a plant where the plant is now, and the colors around a pixel bound the error. Moving leaves get softer. A share of the history or a motion target has to be decided there.

CPU comparison with the tree meshes of WYU b93e796, guessed weights, one sample per pixel, 1080p and 60 Hz, eye at rest. The error is the mean distance to an image with 25 samples. A false pixel differs by more than 0.05 from the change which that image shows.

| Distance | Wind | Error, one sample | Error, temporal | False, one sample | False, temporal |
| --- | --- | ---: | ---: | ---: | ---: |
| 8–20 m | 0 | 0.016 | 0.007 | 0.0 % | 0.2 % |
| 8–20 m | 0.5 | 0.016 | 0.019 | 7.5 % | 4.3 % |
| 8–20 m | 1 | 0.016 | 0.024 | 10.9 % | 9.3 % |
| 25–45 m | 0 | 0.030 | 0.012 | 0.0 % | 0.6 % |
| 25–45 m | 0.5 | 0.029 | 0.023 | 8.5 % | 5.0 % |
| 25–45 m | 1 | 0.028 | 0.027 | 13.0 % | 9.7 % |

## Measurement

The limit is 0.15 ms more at 1920x1080 on the reference laptop, for color and shadow together. If it is missed, shadows follow the trunk only. The comparison draws 512 plants at rest and in the wind, in alternating order. Both runs draw the shadow maps in every frame:

```powershell
$env:GROUNDWORK_PROP_WIND_SCREEN = 'Hardware'
dotnet test tests/Groundwork.Rendering.D3D12.Tests -c Release --filter "FullyQualifiedName~OptInPropWindGpuScreen" --logger "console;verbosity=detailed"
```

`Warp` instead of `Hardware` only checks that the command works. Use an exclusive measurement window. On 2027-01-02 the reference laptop measured 31 to 32 µs in every run, without received shadows. Measure both together before a game turns them on. In a game, plants at rest keep their shadow maps. Where a plant moves, wind also costs the terrain in its map. The forest of Summit Sea has to show that part.
