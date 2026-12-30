# Catalogue night-sky pilot

Refs #189 and DaveBeusing/wyu#79. This opt-in extension uses the existing sky pass. It is an unqualified preview, with default/installed/comprehensive performance acceptance still open.

`RenderSky.Celestial` selects the immutable `BrightStarsJ2000V1` content. Null retains the original seeded stars. The public celestial orientation maps +X (RA zero), +Y (north pole), +Z (RA eighteen hours) into planet axes; translation/rebase never enters it. WYU supplies observer/clock policy. Star and diffuse-background gains are scene-linear radiance controls, independent of global exposure and opaque lighting.

The offline cooker in `eng/night-sky/` selects 925 HYG v4.1 stars with visual magnitude at most 4.5, preserving relative magnitude and bounded B-V-derived colour. It pins the source revision, complete input hash and selected/cooked hashes. The 1,536 cube cells contain 7,961 overlap indices, at most 23 candidates per pixel. The 0.06-radian filter support includes seams, corners and poles without dropping overflowing bins. Declared logical catalogue storage is 57,812 bytes; compiled shader and packaged evidence bytes are additional and reported separately. No runtime catalogue parsing or resource upload occurs. No new GPU allocations, descriptor heaps, CPU history or per-frame preparation arrays are needed.

Night visibility is controlled separately from scene exposure. `CelestialTwilight.Astronomical` scales the consumer's full-night star and background radiances by one smoothstep factor between solar elevations of −6° and −18°, from the sine of the solar elevation the consumer already has. Relative stellar brightness and orientation are preserved, both band edges have zero slope (no popping), and invalid bands or elevations fail closed. The consumer keeps terrain, ambient and the sky background dark through its own lighting; the renderer's existing sky-luminance masking still applies.

Portable fixtures check every one of the 925 generated shader rows against the pinned selection and the runtime catalogue limits, and check named reference stars and pairs (Dubhe–Merak, Betelgeuse–Rigel, Vega–Altair, Sirius–Betelgeuse, Polaris–Dubhe) against independent J2000 positions within 0.1° across rotated observer frames. A WARP fixture reads Dubhe–Merak and Betelgeuse–Rigel back from rendered pixels. Their positions and separation stay within 0.1° at three latitudes, from the ground to orbit and after a rebase, for both catalogues.

The Milky Way is a separately authored smooth galactic-plane/bulge/dust approximation in the same J2000 frame, not a photographic panorama. It contains no bright point sources and is combined once with catalogue radiance. Observational nebula images and full astrometric observer simulation remain future work; this pilot does not close #189.

## BrightStarsJ2000V2

`RenderCelestialCatalogue.BrightStarsJ2000V2` selects a richer sky with the same orientation, radiance controls and twilight policy. V1 stays the default and keeps its display output.

- The 925 catalogue stars keep their positions, colours and relative flux. Their filter is sharper, and a fixed share of the flux forms a glare, so only bright stars look larger.
- A seeded field adds fainter stars down to about magnitude 7.2, denser towards the galactic plane. These stars are authored and do not match real ones.
- The galactic model has star clouds, reddening dust lanes, a warm bulge, fine points inside the band, six emission nebulae and both Magellanic Clouds. Centres follow real galactic coordinates; shapes are authored noise, not a photograph.
- The model is evaluated in the pixel shader. It adds no texture, upload, descriptor or root constant. Sky away from the band skips its noise.

With scene color output, the sky marks point sources of both versions with alpha two in the linear target. The edge filter skips these pixels, because it would smear stars into small crosses. Media passes keep this mark, and the display alpha stays one.

## BrightStarsJ2000V3

`RenderCelestialCatalogue.BrightStarsJ2000V3` keeps the stars, band and Magellanic Clouds of V2. A table of 26 nebulae and galaxies replaces the six emission patches of V2, among them the Orion Nebula with Barnard's Loop, the Rosette, North America, Lagoon and Carina nebulae, the Pleiades and the Andromeda Galaxy.

- `eng/night-sky/source/nebulae.csv` lists real J2000 centres, sizes and position angles. Brightness, colour and the ring columns are authored, and so are all shapes: they are filtered noise, not images.
- `eng/night-sky/cook_nebulae.py` turns the table into shader constants. One 32-bit mask per cube cell names the objects that can touch it, at most four, so a pixel never walks the whole table. Table and masks take 3,200 bytes.
- Noise below the pixel size fades to its mean, so the shapes do not flicker while the camera turns.
- The nebulae follow `BackgroundRadiance` and the twilight factor. They are not marked as point sources.

GPU time of V2 and V3 on hardware is not measured. WYU gameplay, visual acceptance and default activation remain open.

The [existing optical contract](architecture/optical-composition-contract.md) records the exact native boundary: atmospheric RGB transmission and scattering precede one sky tone map; this does not create an opaque-scene HDR pipeline. The existing depth test blocks background celestial light. Catalogue mode excludes legacy procedural-star atlas/fused coverage certificates; legacy inputs retain their original paths.

The renderer package carries attribution, complete CC BY-SA 4.0 data licence, selected rows and provenance manifest under `licenses/celestial/` and embeds the same evidence in its assembly. Adapted catalogue data retains CC BY-SA 4.0; renderer/cooker code retains the repository licence. Use the existing prepared shaders and package provenance path for redistribution.

[Native correctness, images and diagnostic costs](validation/night-sky-preview-20261207/README.md) cover the corrected renderer. They establish the engine preview, not WYU gameplay or the existing installed/performance/default gates.
