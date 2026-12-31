"""Offline HYG v4.1 selection and conservative cube-bin shader cook. Python stdlib only.

Default: reproduce generated output from the checked-in selected CSV. To reselect from
the pinned complete upstream file, pass --source <hygdata_v41.csv>; SHA-256 is mandatory.
Code: Apache-2.0. Selected CSV and generated catalogue arrays: CC-BY-SA-4.0.
"""
import argparse
import csv
import hashlib
import io
import json
import math
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
HERE = Path(__file__).resolve().parent
REVISION = "c7f7f883fe678cc7680169a50ccd7dcc49b060ce"
SOURCE_SHA256 = "d9f69fd86bbf90a4e4d52b4c5c53eacfa6dfc0bfdef85bfd94f095e0bebe4ebd"
SOURCE_URL = f"https://raw.githubusercontent.com/astronexus/HYG-Database/{REVISION}/hyg/CURRENT/hygdata_v41.csv"
SELECTED = HERE / "source/hyg-v41-bright.csv"
OUTPUT = ROOT / "src/Groundwork.Rendering.D3D12/Shaders/CelestialCatalogue.generated.hlsli"
N = 16
SUPPORT = 0.06
FIELDS = ["id", "proper", "ra", "dec", "mag", "ci"]


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def direction(ra, dec):
    a, d = math.pi * ra / 12, math.pi * dec / 180
    # +X RA0, +Y north, +Z RA18: increasing RA is left in an outward north-up view.
    return (math.cos(d) * math.cos(a), math.sin(d), -math.cos(d) * math.sin(a))


def dot(a, b):
    return sum(x * y for x, y in zip(a, b))


def unit(v):
    length = math.sqrt(dot(v, v))
    return tuple(x / length for x in v)


def cube_ray(face, x, y):
    # Face selection in HLSL uses the same primary-axis precedence X, Y, Z.
    return unit(((1, x, y), (-1, x, y), (x, 1, y), (x, -1, y), (x, y, 1), (x, y, -1))[face])


def colour(bv):
    anchors = [(-0.4, (.55, .65, 1)), (0, (.8, .85, 1)),
               (.65, (1, .95, .8)), (1.4, (1, .55, .3)), (2, (1, .35, .15))]
    rgb = anchors[-1][1]
    if bv <= anchors[0][0]:
        rgb = anchors[0][1]
    else:
        for (lo, a), (hi, b) in zip(anchors, anchors[1:]):
            if bv <= hi:
                t = (bv - lo) / (hi - lo)
                rgb = tuple(x + (y - x) * t for x, y in zip(a, b))
                break
    luminance = dot(rgb, (.2126, .7152, .0722))
    return tuple(x / luminance for x in rgb)


def select(source):
    data = source.read_bytes()
    if sha256(data) != SOURCE_SHA256:
        raise ValueError("Pinned upstream SHA-256 mismatch")
    rows = [r for r in csv.DictReader(io.StringIO(data.decode("utf-8")))
            if r["id"] != "0" and float(r["mag"]) <= 4.5]
    rows.sort(key=lambda r: int(r["id"]))
    target = io.StringIO(newline="")
    writer = csv.DictWriter(target, FIELDS, lineterminator="\n", extrasaction="ignore")
    writer.writeheader()
    writer.writerows(rows)
    SELECTED.write_text(target.getvalue(), encoding="utf-8", newline="\n")


def cook(check=False):
    rows = list(csv.DictReader(io.StringIO(SELECTED.read_text(encoding="utf-8"))))
    if not 0 < len(rows) <= 1024:
        raise ValueError("Catalogue exceeds declared cap")
    stars, colours = [], []
    seen = set()
    for r in rows:
        source_id = int(r["id"])
        ra, dec, mag = (float(r[k]) for k in ("ra", "dec", "mag"))
        # Missing B-V is explicit neutral-ish fallback; selected v4.1 currently has none.
        bv = float(r["ci"]) if r["ci"] else .65
        if (not all(math.isfinite(x) for x in (ra, dec, mag, bv)) or
                not 0 <= ra < 24 or not -90 <= dec <= 90 or not -10 <= mag <= 4.5 or
                not -.5 <= bv <= 4 or not 1 <= source_id <= 0xffffffff or source_id in seen):
            raise ValueError("Malformed or duplicate selected source")
        seen.add(source_id)
        stars.append((*direction(ra, dec), 10 ** (-.4 * mag)))
        colours.append((*colour(bv), 0))
    # Conservative angular cell bound: normalized cube centre/corner deviation is
    # <= asin(sqrt(2)/N): raw cube vectors have length >=1. Halo covers
    # the entire 3-sigma star filter support, including face/cell boundaries.
    bound = math.asin(math.sqrt(2) / N) + SUPPORT + 1e-5
    threshold = math.cos(bound)
    ranges, indices, bins = [], [], []
    for face in range(6):
        for y in range(N):
            for x in range(N):
                ray = cube_ray(face, 2 * (x + .5) / N - 1, 2 * (y + .5) / N - 1)
                candidates = [i for i, star in enumerate(stars) if dot(ray, star[:3]) >= threshold]
                ranges.append((len(indices), len(candidates)))
                indices.extend(candidates)
                bins.append(candidates)
    maximum = max(count for _, count in ranges)
    if maximum > 64:
        raise ValueError("Cube bin cap exceeded; do not truncate catalogue")
    # Deterministic topology check: every star is in all adjacent face/cell bins
    # hit by its complete support cone, including face seams and cell corners.
    for i, star in enumerate(stars):
        tangent = unit((-star[2], 0, star[0])) if abs(star[1]) < .99 else unit((0, -star[2], star[1]))
        bitangent = (star[1]*tangent[2]-star[2]*tangent[1], star[2]*tangent[0]-star[0]*tangent[2], star[0]*tangent[1]-star[1]*tangent[0])
        for j in range(32):
            a = j * math.tau / 32
            sample = tuple(star[k] * math.cos(SUPPORT) + (tangent[k]*math.cos(a) + bitangent[k]*math.sin(a))*math.sin(SUPPORT) for k in range(3))
            primary = max(range(3), key=lambda k: abs(sample[k]))
            face = primary * 2 + (sample[primary] < 0)
            uv = ((sample[1], sample[2]), (sample[0], sample[2]), (sample[0], sample[1]))[primary]
            x, y = (min(N-1, max(0, int((v / abs(sample[primary]) * .5 + .5)*N))) for v in uv)
            if i not in bins[face*N*N+y*N+x]:
                raise ValueError("Missing support at cube seam")
    def array(name, kind, entries, fmt):
        return f"static const {kind} {name}[{len(entries)}] = {{\n" + ",\n".join("    " + fmt(e) for e in entries) + "\n};\n"
    f = lambda n: format(n, ".9g") + (".0" if float(n).is_integer() and "e" not in format(n, ".9g") else "")
    vector = lambda v: "float4(" + ", ".join(f(n) for n in v) + ")"
    # Preserve the historical generated provenance comments and manifest hash after relocation.
    # Current cooker and notice live in eng/night-sky/. The catalogue bytes are unchanged.
    shader = """// Generated by scripts/night-sky/cook_catalogue.py. DO NOT EDIT.
// HYG v4.1 selection, David Nash / Astronexus and contributors.
// Catalogue arrays are an adaptation licensed CC-BY-SA-4.0; see scripts/night-sky/NOTICE.md.
// Authored filtering and analytic background code: Apache-2.0.
#ifndef GROUNDWORK_CELESTIAL_CATALOGUE
#define GROUNDWORK_CELESTIAL_CATALOGUE
"""
    shader += array("CelestialStars", "float4", stars, vector)
    shader += array("CelestialColours", "float4", colours, vector)
    shader += array("CelestialBins", "uint2", ranges, lambda v: f"uint2({v[0]}, {v[1]})")
    packed = [indices[i] | ((indices[i+1] if i+1 < len(indices) else 0) << 16)
              for i in range(0, len(indices), 2)]
    shader += array("CelestialIndices", "uint", packed, str)
    shader += """
float3 CatalogueRadiance(float3 ray, float angularPixelRadius)
{
    float3 a = abs(ray);
    uint axis = a.x >= max(a.y, a.z) ? 0 : (a.y >= a.z ? 1 : 2);
    float primary = axis == 0 ? ray.x : (axis == 1 ? ray.y : ray.z);
    float2 uv = axis == 0 ? ray.yz : (axis == 1 ? ray.xz : ray.xy);
    uint2 cell = (uint2)clamp((uv / abs(primary) * 0.5 + 0.5) * 16, 0, 15);
    uint face = axis * 2 + (primary < 0 ? 1 : 0);
    uint2 range = CelestialBins[face * 256 + cell.y * 16 + cell.x];
    // At most MaxBinCandidates entries (recorded in manifest), never whole catalogue.
    float sigma = clamp(angularPixelRadius, 0.0007, 0.02);
    float supportSquared = 9 * sigma * sigma;
    float3 radiance = 0;
    [loop] for (uint j = 0; j < range.y; ++j)
    {
        uint entry = range.x + j;
        uint packed = CelestialIndices[entry >> 1];
        uint index = (packed >> ((entry & 1) * 16)) & 65535;
        float4 star = CelestialStars[index];
        float3 delta = ray - star.xyz;
        float distanceSquared = dot(delta, delta);
        if (distanceSquared < supportSquared)
        {
            float weight = exp(-0.5 * distanceSquared / (sigma * sigma));
            // Preserve integrated point-source brightness as pixel footprint changes.
            float energy = min(1.0, 0.000001 / (sigma * sigma));
            radiance += CelestialColours[index].rgb * (star.w * weight * energy);
        }
    }
    return radiance;
}

float3 GalacticBackgroundRadiance(float3 ray)
{
    // J2000 equatorial (+Y north) -> conventional galactic (+Z north).
    float3 g = float3(dot(ray, float3(-0.0548755604, -0.4838350155,  0.8734370902)),
                      dot(ray, float3( 0.4941094279,  0.7469822445,  0.4448296300)),
                      dot(ray, float3(-0.8676661490,  0.4559837762,  0.1980763734)));
    // Authored smooth unresolved-light approximation, not an observational panorama.
    // No point stars in this field: catalogue sources are added separately.
    float band = exp(-g.z*g.z*150);
    float bulge = exp(-max(0, 1-g.x)*12 - g.z*g.z*45);
    float dust = 1 - 0.7 * exp(-g.z*g.z*2200) * (0.65 + 0.35*sin(17*g.y + 3*g.x));
    float structure = 0.8 + 0.2*sin(31*g.y + 8*g.x)*sin(13*g.x - 7*g.z);
    return float3(0.055, 0.065, 0.09) * band * dust * structure + float3(0.13, 0.09, 0.055)*bulge;
}
#endif
"""
    shader_bytes = shader.encode("utf-8")
    manifest = {
        "format": "groundwork-celestial-catalogue-v1", "sourceRevision": REVISION,
        "sourceUrl": SOURCE_URL, "sourceSha256": SOURCE_SHA256,
        "selectedSha256": sha256(SELECTED.read_bytes()), "shaderSha256": sha256(shader_bytes),
        "starCount": len(stars), "maximumStars": 1024, "magnitudeLimit": 4.5,
        "cubeFaceSize": N, "binCount": len(ranges), "indexCount": len(indices),
        "maxBinCandidates": maximum, "filterSupportRadians": SUPPORT,
        "logicalCatalogueBytes": len(stars)*32 + len(ranges)*8 + len(packed)*4,
        "missingColourCount": sum(not r["ci"] for r in rows),
        "directionAxes": "+X RA0h, +Y north, +Z RA18h; increasing RA projects left north-up",
        "licence": "CC-BY-SA-4.0", "generator": "cook_catalogue.py, Python stdlib",
    }
    manifest_path = HERE / "manifest.json"
    manifest_bytes = (json.dumps(manifest, indent=2) + "\n").encode("utf-8")
    if check:
        if OUTPUT.read_bytes() != shader_bytes or manifest_path.read_bytes() != manifest_bytes:
            raise ValueError("Generated shader/manifest differs; rerun the documented cook")
    else:
        OUTPUT.write_bytes(shader_bytes)
        manifest_path.write_bytes(manifest_bytes)
    print(json.dumps(manifest, indent=2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path)
    parser.add_argument("--check", action="store_true", help="Verify checked-in output without rewriting files")
    args = parser.parse_args()
    if args.source:
        select(args.source)
    cook(args.check)
