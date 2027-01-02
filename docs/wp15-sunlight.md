# WP15 sunlight and terrain normals

The [WP15 contract](architecture/wp15-sunlight-shadow-contract.md) defines the
sunlight API and the later cascades. This slice implements unshadowed direct
and ambient light for the existing D3D12 volume terrain draw.

RenderSunlight takes a direction toward the sun with squared length within
0.0001 of one and finite linear RGB gain channels in [0, 4]. An invalid
explicit value is rejected by frame validation before acceptance. With lighting
present, the terrain RGB is multiplied by ambient plus direct Lambert light,
then Package E fog is applied. Alpha and depth are unchanged. The sky remains
a background pass.

Terrain and props with a material take the direct light through a BRDF whose
diffuse part is the color divided by pi, while ambient light keeps the plain
gain. The same color is then about a third as bright in the sun as without a
material, and its shadows are pale. `RenderSunlight.FullOnMaterials` scales the
direct light of these draws by pi on the CPU. It is off by default, changes no
shader and costs no GPU time. Lamps are not affected.

Meshes of a whole planet count their positions from its centre. `RenderMesh.Create`
takes one normal per vertex for them, and `TryBuildOrbitalTerrainMesh` keeps it, so
mountains show a lit and a shaded side from orbit. Without normals the textured mesh
takes the radial ones, which light it like a smooth ball, and a plain mesh gets
ambient light only. `RenderSunlight.PlanetRadiusMeters` lets the body of the planet
hide the sun. Slopes behind its edge then stay dark even if they lean towards the
sun, and a summit keeps the light longer than the valley. The light fades over about
seven degrees above the visible edge. The shader reads the radius from an unused lane
of the frame constants and skips the test when it is zero. Volume terrain, shadow maps
and a light at the eye cannot be combined with it, and terrain with a single material
ignores it. The GPU time is not measured yet.

The volume path stores the unit normal as three signed 10-bit integers scaled
by 511, with two spare bits. Component rounding gives a vector error of at
most sqrt(3)/1022 before renormalization, or at most 0.10 degrees of angular
error. The shader renormalizes the interpolated vector. Zero, nonfinite or
unrepresentable source normals encode as zero and receive ambient only.
Canonical surface normals do not change under translation or rebase.
The format costs four additional GPU bytes per volume vertex. Mesh packing
charges these bytes in the retained and scratch CPU payload and the aligned
native geometry budget. Meshes without normals retain their 16-byte stride.

The WARP sunlight readback is required in Windows CI. The Windows test suite
also checks NVIDIA with Debug Layer and DRED, signed packing, LOD transition
vertices, rebase, optional frame validation, and fog ordering. Shadow maps,
caster selection and production performance qualification belong to follow-up
work under the WP15 contract.
