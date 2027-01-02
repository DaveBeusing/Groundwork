# Far props as volumes

Most triangles of a far crown are narrower than a pixel. Single samples miss them, so the crown loses leaves and flickers while the eye moves. `RenderPropVolume` replaces the far mesh of such a model with a small grid that holds what the triangles add up to. It is an opt-in preview. Its GPU time on the reference machine is not measured yet, so nothing turns it on by default.

```csharp
var volume = RenderPropVolume.Create(nearMesh, cancellation); // about one to two seconds, in the background
cells.SetFarVolume(model, material, volume);                  // any thread, once per model
```

Without `SetFarVolume` a stream creates no object for volumes and draws as before. `D3D12PropStatistics.FarVolumes` tells how many models are drawn this way.

## What the cells hold

The grid has 48 cells along the longest side of the near mesh and three coarser levels, each half as fine. Rays along the three axes collect the triangles of a cell. A cell stores the optical depth along each axis, the mean linear color and how the planes lean. An alpha below 255 marks leaves, as for [`PropGroundReflectance`](prop-sunlight.md#sky-ground-and-leaves). Only a mesh with such colors gets one more byte per cell for the share of leaves. A mesh that is flat, or that has normals or terrain materials, is refused.

Cells do not know whether their surfaces hide each other or fill each other's gaps. `Create` therefore compares each level with images of the near mesh, seen from the side, from 30 degrees and from above. It stores corrections for density, color and sunlight. The result depends on the mesh alone, and `FormatVersion` changes with the method. Hosts that store a volume need no new asset format, because it can always be made again.

## Drawing

`PropVolume.hlsl` draws up to three sides of the bounds that face the eye. The pixel shader steps through one level, one cell at a time, and adds up coverage, color, light and distance. `RenderPropVolume.Trace` is its CPU reference and reads the same bytes.

- **Level.** It is chosen once per plant, so that a cell is between half a pixel and two pixels wide. Plants change it at slightly different distances.
- **Outline.** A pixel is opaque if more than half of it is covered. Where a cell is wider than two pixels, that threshold varies with the place on the plant, so edges stay ragged and stay where they are. Nothing is blended and nothing needs sorting.
- **Depth.** It is the mean distance of the visible surfaces, and never nearer than the bounds of the near mesh. The bounds of the prop for optical passes stay valid.
- **Light.** Sunlight, cloud shadow, tint and fog follow the rules of props without a material. The direction of the surface comes from the lean of the planes. With `PropGroundReflectance` the same lean tells how far the surfaces look up and how much sunlight reaches their other side, so light from sky and ground and light through leaves follow `PropSkyLight`. A lamp at the eye shines on the whole plant from one direction.
- **Received shadows.** `PropReceiveShadows` needs a second pixel shader, created in the first frame that uses it. It reads the two terrain maps at the hit, with the bands of the other props. A hit is the mean of several surfaces, and the first ones lie in front of it. They must not shade it, so a caster counts only from 0.1 m plus 1.75 cells in front (times 1.4 for each coarser level). If the shader cannot be created, scenes with the option keep the far mesh, which shows the shadows.
- **Blend and fade.** They use the same pattern and the same shares as the meshes, so every pixel still belongs to exactly one of them.
- **Cast shadows.** The shadow maps keep the far mesh.

## Limits

- Only opaque models without vertex attributes, whose near mesh ends at least two radii away.
- `NearEnter` does not grow with the scale of a plant. Once a stream has accepted an instance whose bounds could reach the eye at that distance, its whole model is drawn with the far mesh. A stream without a fade uses the largest instance of all models for this.
- At most 16 models and 16 MiB for all volumes of a device, including a staging buffer and padding. A model beyond that keeps its far mesh, and so does one whose textures cannot be created. If the pipeline or the staging buffer cannot be created, all models keep their far mesh.
- One texture is copied per frame, at most 0.8 MB. A model is drawn as a volume when all three are on the device. Until then the far mesh stays, and a preserved image is not reused.

## Evidence

CPU comparison with the tree meshes of WYU b93e796, one sample per pixel, 1080p, 60 Hz and the temporal antialiasing of Groundwork#582. A false pixel differs by more than 0.05 from the change that an image with many samples shows.

| Distance and movement | False pixels, far mesh | False pixels, volume |
| --- | ---: | ---: |
| 28–45 m, 4.5 m/s on the ground | 5.9 % | 4.8 % |
| 60–90 m, 4.5 m/s on the ground | 2.9 % | 2.1 % |
| 250–380 m, 4.5 m/s on the ground | 3.6 % | 2.0 % |
| 28–45 m, 60 m/s at 40 m height | 42.2 % | 32.0 % |
| 60–90 m, 60 m/s at 40 m height | 45.5 % | 27.4 % |
| 250–380 m, 60 m/s at 40 m height | 7.7 % | 7.2 % |

The volume loses the thin tips of palm fronds, so their outline looks chopped. A host can leave such a model on its far mesh.

At the change of detail, the coverage of all five models differs by at most 3 % from 16 samples of the near mesh, seen from 2, 30 and 65 degrees. Color differs by at most 5 %, except for the acacia seen from 2 degrees, which is up to 13 % too dark. From 250 m on the ground, the mean error of the image is slightly larger than with the far mesh (0.063 against 0.055). The five volumes hold 3.4 MB of cells.

Light from sky, ground and leaves and the shadow of a plant on itself were compared on the processor with the near meshes of three WYU plants and the tree of the tests, from four directions and with four positions of the sun. All meshes got marks for leaves of 80 %, which WYU does not set yet. The maps had the texels of the near map at 26 m and of the far map at 45 m.

| Plant | Mean brightness at 26 m | at 45 m | Largest difference of one view |
| --- | ---: | ---: | ---: |
| Spruce | -2.5 % | +3.9 % | 17 % |
| Broadleaf tree | -3.9 % | +0.1 % | 14 % |
| Bush | -1.5 % | +1.8 % | 14 % |
| Test tree | +0.4 % | -1.0 % | 12 % |

The opt-in GPU comparison draws 1,024 trees across the whole image, with far meshes and with volumes, in alternating order:

```powershell
$env:GROUNDWORK_PROP_VOLUME_SCREEN = 'Hardware'
dotnet test tests/Groundwork.Rendering.D3D12.Tests -c Release --filter "FullyQualifiedName~OptInPropVolumeGpuScreen" --logger "console;verbosity=detailed"
```

`Warp` instead of `Hardware` only checks that the command works. The comparison has not been run on the reference machine yet. Use an exclusive measurement window.
