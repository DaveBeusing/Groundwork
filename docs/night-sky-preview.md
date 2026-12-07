# Catalogue night-sky pilot

Refs #189 and DaveBeusing/wyu#79. This opt-in extension uses the existing sky pass. It is an unqualified preview, with default/installed/comprehensive performance acceptance still open.

`RenderSky.Celestial` selects the immutable `BrightStarsJ2000V1` content. Null retains the original seeded stars. The public celestial orientation maps +X (RA zero), +Y (north pole), +Z (RA eighteen hours) into planet axes; translation/rebase never enters it. WYU supplies observer/clock policy. Star and diffuse-background gains are scene-linear radiance controls, independent of global exposure and opaque lighting.

The offline cooker in `scripts/night-sky/` selects 925 HYG v4.1 stars with visual magnitude at most 4.5, preserving relative magnitude and bounded B-V-derived colour. It pins the source revision, complete input hash and selected/cooked hashes. The 1,536 cube cells contain 7,961 overlap indices, at most 23 candidates per pixel. The 0.06-radian filter support includes seams, corners and poles without dropping overflowing bins. Declared logical catalogue storage is 57,812 bytes; compiled shader and packaged evidence bytes are additional and reported separately. No runtime catalogue parsing or resource upload occurs. No new GPU allocations, descriptor heaps, CPU history or per-frame preparation arrays are needed.

The Milky Way is a separately authored smooth galactic-plane/bulge/dust approximation in the same J2000 frame, not a photographic panorama. It contains no bright point sources and is combined once with catalogue radiance. Selected observational nebula assets and full astrometric observer simulation remain future work; this pilot does not close #189.

The [existing optical contract](architecture/optical-composition-contract.md) records the exact native boundary: atmospheric RGB transmission and scattering precede one sky tone map; this does not create an opaque-scene HDR pipeline. The existing depth test blocks background celestial light. Catalogue mode excludes legacy procedural-star atlas/fused coverage certificates; legacy inputs retain their original paths.

The renderer package carries attribution, complete CC BY-SA 4.0 data licence, selected rows and provenance manifest under `licenses/celestial/` and embeds the same evidence in its assembly. Adapted catalogue data retains CC BY-SA 4.0; renderer/cooker code retains the repository licence. Use the existing prepared shaders and package provenance path for redistribution.

[Native correctness, images and diagnostic costs](validation/night-sky-preview-20261207/README.md) cover the corrected renderer. They establish the engine preview, not WYU gameplay or the existing installed/performance/default gates.
