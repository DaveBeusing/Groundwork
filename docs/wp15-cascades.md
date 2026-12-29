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
