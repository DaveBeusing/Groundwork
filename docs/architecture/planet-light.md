# Light from the sun and a planet in space

`PlanetLighting` gives the light at one place near a planet, from the ground to
far space. It answers two questions: how much sunlight is left behind the air and
the planet, and how the lit globe shines on objects near the camera. It is an
opt-in preview. Without it, all constants and pixels stay the same as before.

## Use

```csharp
var lighting = new PlanetLighting(sky, new PlanetColors(columns, rows, colors));
var light = lighting.At(eyeFromPlanetCenter, sunDirection, sunlight);
camera = camera with
{
    Sunlight = new(sunDirection, light.Sunlight, ambient),
    PlanetLight = light.Planet,
    PropSunlight = true,
};
```

Create `PlanetLighting` again when the planet, its air or its colors change. Call
`At` each frame, or less often when the camera is slow. `ambient` is the light from
everything else, such as the sky on the ground or the stars in space. In space it
should be close to zero, because the light of the planet comes on top of it.

## Sunlight

The sun is a disc of even brightness. It is cut into strips around the center of
the planet, so the edge of the planet is always the end of a strip. Each strip
passes its own way through the air. This gives a soft edge at the end of the shadow
and a red light shortly before it. If the planet looks smaller than the sun, a ring
of the sun stays visible.

## Light from the planet

96 rays cover the visible part of the globe. Each ray adds two parts:

- Ground: its color from a coarse map, lit by the sun through the air and by half
  of the light that the air scatters.
- Air: single scattering at six heights between the ground and the eye. Each place
  takes its own sunlight from a table that the constructor fills, because at dusk
  only the high air is lit.

The color map is averaged to 16 columns and 8 rows. Finer details do not change the
light on an object much, and the rays could not follow them without flicker.

The result is kept as ten moments for each color channel: the sum, three linear
parts and six products. `RenderPlanetLight` turns them into the light on a surface
with any normal. It has seven rows of four numbers, so the shader needs a few
multiplications and no texture. The weights of the moments follow the apparent size
of the planet, because from far away it is almost a point.

## What takes the light

| Object | Light from the planet |
| --- | --- |
| Props with a material | Yes, with the normal and the occlusion of the material |
| Props without a material | With `VolumeCamera.PropSunlight` |
| Terrain | No, it is a part of the planet |

The sunlight applies to everything that uses `VolumeCamera.Sunlight`.

The values follow the constants of the cloud shadow. Without a drawn cloud shadow
they use a small buffer of their own. If there is no memory for it, the frame is
drawn without the light from the planet. The root signature, the pipelines, the
vertex format and the number of draws stay the same.

## Accuracy

The tests compare both parts with a fine integration over the disc and the globe,
for two small planets with little and much haze and for one with half the radius of
the Earth, from the ground to five radii above it and with many cases at dusk.

| Value | Largest difference | Limit |
| --- | --- | --- |
| Sunlight, as part of full sunlight | 0.08 % | 2 % |
| Light from the planet, as part of the brightest light of that place | 4.4 % | 5 % |

Where the brightest light is below 2 % of the sunlight, an absolute limit of 0.001
applies instead. Steps between neighbouring places get smaller by the same
factor as their distance, so there is no jump between the ground and space or
during a day.

One call takes about 13 µs on a development machine and allocates nothing. The
tables need about 1 ms in the constructor.

## Limits

- Hills do not cover the sun or the globe. Clouds count only as a color of the map.
- The air scatters light once. Around the edge of the shadow the real globe is a
  little brighter.
- The accuracy holds for air like in the tests. With several times more of it, the light
  at dusk can differ by about 10 %.
- The glow around the sun at the edge of the planet is not part of this.
- On the reference laptop at 1920x1080 the light adds 6 µs to a plain prop that fills the image and 8 µs to
  one with a material. The limit is 30 µs. The CPU time of the call is not measured there.

This command compares a prop that fills the image with and without the light, for plain props and for props with a
material. It needs an exclusive measurement window and the developer mode of Windows:

```powershell
$env:GROUNDWORK_PLANET_LIGHT_SCREEN = '1'
dotnet test tests/Groundwork.Rendering.D3D12.Tests -c Release --filter "FullyQualifiedName~OptInPlanetLightGpuScreen" --logger "console;verbosity=detailed"
```
