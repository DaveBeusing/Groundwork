# Bright-star catalogue and galactic background

The selected source file `source/hyg-v41-bright.csv` and catalogue arrays in
`CelestialCatalogue.generated.hlsli` adapt **HYG Database v4.1**, compiled by
**David Nash / Astronexus and contributors** from Hipparcos, Yale Bright Star
and Gliese sources. They are licensed **Creative Commons Attribution-ShareAlike
4.0 International**. The licence is included in `LICENSE-CC-BY-SA-4.0.txt`:
<https://creativecommons.org/licenses/by-sa/4.0/>.

Upstream immutable revision: `c7f7f883fe678cc7680169a50ccd7dcc49b060ce`.
Source CSV: <https://raw.githubusercontent.com/astronexus/HYG-Database/c7f7f883fe678cc7680169a50ccd7dcc49b060ce/hyg/CURRENT/hygdata_v41.csv>.
Source licence: <https://github.com/astronexus/HYG-Database/blob/c7f7f883fe678cc7680169a50ccd7dcc49b060ce/LICENSE>.
Field and epoch notes: <https://github.com/astronexus/HYG-Database/blob/c7f7f883fe678cc7680169a50ccd7dcc49b060ce/hyg/README.md>.

Changes: exclude the Sun and sources fainter than apparent visual magnitude 4.5;
retain 925 sources sorted by HYG ID; select ID/name/RA/Dec/magnitude/B-V fields;
convert RA hours and Dec degrees into unit J2000 directions (+X RA0, +Y north,
+Z RA18h, so increasing RA projects left in a north-up outward view with
renderer right = cross(forward, up)); approximate linear RGB from B-V with authored linear interpolation;
four missing B-V values use 0.65; normalize colour luminance before multiplying
by `10^(-0.4 * magnitude)`. Directions are epoch/equinox J2000.0, with no proper
motion, precession, atmospheric refraction or parallax. This is a fixed distant
reference sky, not a calendar/astrometry service. Observer translation/rebase
does not rotate it; the consumer supplies a unit celestial-to-planet quaternion.

The adapted catalogue data, including its compiled representation, remains
CC-BY-SA-4.0 when redistributed. Preserve this attribution, identify later
changes, link the licence and make adapted data available under the same terms.
The code and authored filtering/background functions retain the repository's
Apache-2.0 licence; this data notice does not change the licence of unrelated
engine code. No upstream implementation code is copied.

`GalacticBackgroundRadiance` is an authored bounded analytic approximation of
unresolved galactic light and dust, aligned with the conventional J2000
equatorial-to-galactic rotation. It is not a photographic or measured panorama.
No point stars are present in that background, avoiding duplicate catalogue
sources. The constant rotation uses the conventional ICRS/J2000 matrix discussed
in Liu et al., *Reconsidering the Galactic coordinate system*, A&A 526 A16 (2011):
<https://doi.org/10.1051/0004-6361/201014961>. No paper text or source code is copied.

`NightSkyV2.hlsli` (Apache-2.0) uses the same catalogue arrays. Its fainter star field,
galactic band and nebula shapes are authored procedural content. Only the nebula centres
follow public galactic coordinates; no image, survey data or upstream code is copied.

`source/nebulae.csv`, `NightNebulae.hlsli` and its generated table (Apache-2.0) are authored too.
Centres, sizes and position angles are rounded, commonly published J2000 values. Brightness, colours
and shapes are authored; no image, survey data or upstream code is copied.

## Reproduce

Run `python eng/night-sky/cook_nebulae.py` after a change of `source/nebulae.csv`, with `--check`
to verify only. The rest of this section covers the star catalogue.

Run `python eng/night-sky/cook_catalogue.py` with Python 3 (stdlib only).
Use `--check` to verify checked-in generated output without modifying it.
This uses only the checked-in selected CSV; there is no runtime network access.
To regenerate that selection, download the pinned complete CSV separately and
run `python eng/night-sky/cook_catalogue.py --source <hygdata_v41.csv>`.
The cooker rejects a full-source SHA-256 mismatch before selecting any data.
`manifest.json` records source/selected/generated hashes, counts and logical bytes.

The generated cube index has 6 faces of 16x16 bins; every bin lists all sources
within a conservative cell-angle plus maximum 0.06-radian filter halo. Source
indices are packed two per uint. Bin overflow is an error, never a truncation;
the actual maximum is recorded in the manifest. The generator verifies support
around each star including cube seams. Native code must use the generated
filter support cap. Static shader data requires no upload, resident texture,
history, descriptor slot or retiring resource, but shader/compiler storage and
runtime costs require measurement; logical data bytes are not a physical GPU
allocation claim. Stellar visibility is independent of scene exposure.
