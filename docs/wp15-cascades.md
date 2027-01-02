# WP15 D3D12 terrain cascades

Set TerrainShadows on a sunlit VolumeCamera to use the installed volume
geometry as the caster set. Generic identity-world terrain frames can supply
RenderScene.ShadowOrigin in canonical metres. Unshadowed sunlight and legacy
frames preserve their existing rendering paths.

The two 1024-square D32 maps cover 0–26 m and 22–64 m clipped to the camera
interval. Comparison-filtered visibility blends across 22–26 m and fades
out over 60–64 m. A clipped or empty band uses the remaining map where
available. Each orthographic fit uses a camera-slice bounding sphere with
a two-texel guard band and canonical light-space snapping with ties to even.
The texel grid is anchored at the nearest canonical multiple of 16 m, not at the
planet center. A moving sun turns the grid around its anchor, so it drifts by less
than a tenth of a texel per frame on a ten-minute day. Around the center of a
planet with an 8 km radius, one frame moved it by up to 1.4 m and edges flickered.
The fitted XY extent is invariant under turns at a fixed lens. Projected
batch bounds select resident casters, including batches outside the camera
frustum. A shared depth range encloses the selected bounds with a metre of
padding on each side. The filter is a tent
over 4-by-4 depth comparisons (four gathers) with lit border taps and a
receiver bias of 0.012 m plus up to 0.04 m for slope.

Terrain triangles bend within one shadow texel (0.06 m and 0.15 m at the WYU
field of view). The comparison therefore lifts the receiver along its
interpolated normal by one texel times the sine of the light angle. Each tap
compares depth on the tangent plane of that normal at the texel centre. The
plane of the rasterized triangle was used before. It put small dark patches
on 1.5 to 3.5% of the sunlit pixels of a curved surface without any shadow.
Steep shapes with few triangles bend more, which left fine ribs on their sunlit
side. The angle between the triangle and the interpolated normal therefore adds
three times its sine to the lift, at most one texel. Flat ground keeps the
smaller lift, so its shadows stay attached under a low sun. Shadow edges can
move by up to one texel, on such steep shapes by up to two. Surfaces with less than 0.003 of
the direct light skip the comparison.

The renderer records both cascades and the color pass from the same installed
mesh buffers in one command list. Shadow resources are lazy, surface-size
independent and share the existing graphics queue. The maps transition
between depth-write and pixel-shader-resource states. They stay in custody
until queue retirement or confirmed removal. Each depth allocation is capped
at 8 MiB. This is a per-map limit. Reference-class total peak memory and
performance qualification remain in the WP15 acceptance work.

The Windows tests use paired synthetic casters to compare sun direction,
split, rebase, replacement, low-sun self-shadowing and Package E fog.
The live brush fixture generates an open floor and adds a solid caster
through volume publication. The test copies the swap-chain color and
depth buffers before Present, reads them after successful retirement,
and checks the submitted sequence and installed generation. The first
presented edit frame must darken unchanged receivers compared with the
baseline and with matched shadow-disabled frames.

## Prop casters

Opaque props can add their shadow to the terrain shadow maps. This needs two
switches, and both are off by default. `D3D12PropAsset.CastsShadow` marks the
models, for example trees and boulders but not grass. `VolumeCamera.PropShadows`
turns the effect on for a frame and works only together with `TerrainShadows`.
Without them the renderer creates no pipeline and no buffer, and both maps are
drawn and reused as before. Once created, these objects stay until the renderer
ends, also when the switch is turned off again. Transparent props cannot cast. Props receive
shadows only with [another option](architecture/prop-sunlight.md#shadows-on-props).

**Terrain stays identical.** The props are drawn into a map after its terrain.
Projection, texel grid and depth range still come from the terrain alone. The
range is often shorter than a tree is high. The prop pipeline therefore clamps
depth instead of clipping it, so a crown above the range still shadows all of
the terrain below. The tests compare every pixel outside the prop shadow with
the same frame without prop shadows.

**The shadow matches the drawn prop.** Its vertex shader uses the position
functions of the drawn prop. The caster uses the near or far mesh that was
selected for the last frame, its model range and its alpha mask with the same
sampling. A masked prop whose mask is not resident is neither drawn nor casts.
During a fade the shadow dissolves with the prop. The props come from the
installed cells, so props outside the camera view cast as well. A new cell, a
mesh change and a fade step reach the shadow one frame after the prop. Models
that [blend their meshes](wp16-d3d12-props.md#blending-between-the-meshes) need
no such step: both shares come from the distance in the same frame. Inside that
range a prop takes two of the places below. An
evicted cell loses its shadow in the next frame. If a cell is evicted between
recording and submission, the frame is recorded again without props and without
their shadows.

With the opt-in mip tail the mask uses the mip level that fits a shadow texel.
That level is usually smaller than the one on the screen. Textures without
preserved alpha coverage can then cast thinner crown shadows.

**Bounds.** Each map takes at most 4,096 props. When more qualify, complete
rings of 1 m around the camera are dropped from the outside until the rest
fits. The result does not depend on the order of the cells. The covered area
is that of the two maps, so shadows end at 64 m as for the terrain. The
additional memory is an upload buffer of 128 KiB per frame in flight, about
260 KiB of CPU memory, and 28 bytes per caster plus about 100 bytes per cell for
the block that keeps the casters of a cell together. The number of triangles has
no limit of its own. It depends on the meshes of the marked models.

A map is reused as long as terrain, projection, prop cells, meshes and material
maps are unchanged and no caster in its light is fading in. With blended casters
the eye must also stay within the same 0.25 m. `D3D12PropStatistics.ShadowDraws` and
`ShadowInstances` report the draws of the last frame. They are zero while both
maps are reused. If the pipelines or the buffer cannot be created, the terrain
keeps its shadows and props cast none.

The opt-in GPU comparison draws 1,024 props with 96 masked leaf quads per tree
at 1920×1080. The camera turns by equal steps, so both maps are redrawn in
every frame. It alternates terrain shadows without and with props over five
pairs of 2,000 frames and prints one JSON line per run:

```powershell
$env:GROUNDWORK_WP15_PROP_SHADOW_SCREEN = 'Hardware'
dotnet test tests/Groundwork.Rendering.D3D12.Tests -c Release --filter "FullyQualifiedName~OptInPropShadowGpuScreen" --logger "console;verbosity=detailed"
```

`Warp` instead of `Hardware` only checks that the command works. The comparison
is a diagnostic and has not been run on AEROG yet. Use an
exclusive measurement window. The WP15 limits for GPU time, CPU time and memory
also apply with prop casters, and the effect stays off until a measurement there
shows that they hold.

On 31 December 2026 the comparison ran once on L-KOLDBEUSING (Core Ultra 9
285HX, RTX PRO 5000 Blackwell Laptop) at 993185d. This is a workstation result,
not the reference result. Each value is the highest of the five pairs:

| 1920×1080, p95 / p99 (µs) | WP15 limit | Terrain shadows | With props |
| --- | ---: | ---: | ---: |
| Whole GPU frame | 1,500 / 2,000 for the shadow work alone | 121.0 / 126.7 | 139.2 / 145.5 |
| Near map, GPU | - | 8.8 / 9.2 | 26.6 / 29.2 |
| Far map, GPU | - | 6.4 / 7.2 | 9.8 / 10.5 |
| Shadow CPU, with caster selection | - / 300 | 25.0 / 35.4 | 178.2 / 205.8 |

The whole GPU frame stayed below the limit for the shadow work, and no frame
allocated managed memory. Both maps together held 1,839 props with at most
35,493 triangles. Denser places in a game need their own measurement: the CPU
time grows with the number of casters and has the smaller reserve.

On 1 January 2027 the game was measured on the same laptop in a dense forest of
Summit Sea (WYU db1987f, about 3,100 props in both maps). Two runs each, while
the camera turned. The CPU limit **FAILED**:

| Shadow CPU (µs) | p50 | p95 | p99 |
| --- | ---: | ---: | ---: |
| Terrain shadows | 70.5 / 69.4 | 95.9 / 94.2 | 124 / 129 |
| With props | 441 / 444 | 540 / 545 | 615 / 634 |

Since then the casters of a cell lie in one block, and the selection tests eight
of them at a time. It picks the same props. In a container, with 8,928 props in
896 cells and about 3,900 casters, selection and writing take about 30 percent of
the earlier time at p50, and about 36 percent when other data has displaced the
props from the processor cache. These are comparison values only. The game has to
be measured again before the limit can count as met: **NOT RUN**.

The five pairs above are reused evidence; they were not repeated for this
documentation change. AEROG and the installed game's workload remain **NOT RUN**.
Prop shadows remain off by default.
