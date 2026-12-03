"""Reproduce real WYU Boulder 01 and construction GLB fixtures without downloads."""

import argparse
import hashlib
import json
from pathlib import Path
import struct
import subprocess
from tempfile import TemporaryDirectory

FIXTURES = Path(__file__).resolve().parent / "fixtures" / "static-glb"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def construction():
    half = 0.125
    corners = [(-half, -half, -half), (half, -half, -half), (-half, half, -half), (half, half, -half),
               (-half, -half, half), (half, -half, half), (-half, half, half), (half, half, half)]
    faces = [(0, 2, 3, 1), (4, 5, 7, 6), (0, 4, 6, 2), (1, 3, 7, 5), (0, 1, 5, 4), (2, 6, 7, 3)]
    vertices = [corners[corner] for face in faces for corner in face]
    indices = [first + index for first in range(0, 24, 4) for index in (0, 1, 2, 0, 2, 3)]
    return (struct.pack("<4sIII", b"WORB", 1, len(vertices), len(indices))
            + b"".join(struct.pack("<3f", *vertex) for vertex in vertices)
            + struct.pack("<36I", *indices))


def glb_from_worb(worb, triangle_limit):
    require(16 <= len(worb) <= 64 * 1024, "Fixture WORB exceeds its bounded envelope")
    magic, version, vertices, indices = struct.unpack_from("<4sIII", worb)
    require((magic, version) == (b"WORB", 1) and 3 <= vertices <= 2500 and indices % 3 == 0
            and 3 <= indices <= triangle_limit * 3 and len(worb) == 16 + 12 * vertices + 4 * indices,
            "Invalid reference WORB header")
    positions = [struct.unpack_from("<3f", worb, 16 + 12 * vertex) for vertex in range(vertices)]
    payload = worb[16:]
    document = {
        "asset": {"version": "2.0", "generator": "Groundwork static fixture generator 1"},
        "scene": 0, "scenes": [{"nodes": [0]}], "nodes": [{"mesh": 0}],
        "meshes": [{"primitives": [{"attributes": {"POSITION": 0}, "indices": 1}]}],
        "buffers": [{"byteLength": len(payload)}],
        "bufferViews": [{"buffer": 0, "byteOffset": 0, "byteLength": 12 * vertices},
                        {"buffer": 0, "byteOffset": 12 * vertices, "byteLength": 4 * indices}],
        "accessors": [{"bufferView": 0, "componentType": 5126, "count": vertices, "type": "VEC3",
                       "min": [min(p[axis] for p in positions) for axis in range(3)],
                       "max": [max(p[axis] for p in positions) for axis in range(3)]},
                      {"bufferView": 1, "componentType": 5125, "count": indices, "type": "SCALAR"}],
    }
    encoded = json.dumps(document, separators=(",", ":"), allow_nan=False).encode("utf-8")
    encoded += b" " * (-len(encoded) % 4)
    return (struct.pack("<4sII", b"glTF", 2, 28 + len(encoded) + len(payload))
            + struct.pack("<I4s", len(encoded), b"JSON") + encoded
            + struct.pack("<I4s", len(payload), b"BIN\0") + payload)


def verify(executable):
    provenance = json.loads((FIXTURES / "provenance.json").read_text(encoding="utf-8"))
    references = []
    for entry in provenance["assets"]:
        source = (FIXTURES / entry["fixture"]).read_bytes()
        require(digest(source) == entry["cookedSha256"], "Boulder fixture provenance mismatch")
        references.append((entry["identity"], entry["license"], source, entry["maximumTriangles"], entry["generatedGlbSha256"]))
    block = construction()
    require(digest(block) == provenance["construction"]["cookedSha256"], "Construction generator changed")
    references.append((provenance["construction"]["identity"], "CC0-1.0", block, 12,
                       provenance["construction"]["generatedGlbSha256"]))
    with TemporaryDirectory(prefix="groundwork-static-fixtures-") as temporary:
        root = Path(temporary)
        for index, (identity, license_expression, expected, limit, source_hash) in enumerate(references):
            source = glb_from_worb(expected, limit)
            require(digest(source) == source_hash, "Generated GLB fixture identity changed")
            snapshots = []
            for run in ("first", "second"):
                directory = root / run / str(index)
                directory.mkdir(parents=True)
                input_path = directory / "source.glb"
                input_path.write_bytes(source)
                output = directory / "bundle"
                process = subprocess.run([executable, input_path, output, identity, license_expression],
                                         capture_output=True, text=True, check=False)
                require(process.returncode == 0, f"{identity}: {process.stderr}")
                manifest = json.loads((output / "manifest.json").read_bytes())
                require(manifest["source"]["sha256"] == digest(source), "Incorrect GLB source hash")
                primitive = manifest["primitives"][0]
                require(primitive["triangles"] <= limit and primitive["geometry"]["sha256"] == digest(expected),
                        "Cooked fixture does not preserve the verified WYU geometry")
                require((output / primitive["geometry"]["file"]).read_bytes() == expected,
                        "Cooked geometry differs from verified WYU bytes")
                snapshots.append({file.name: file.read_bytes() for file in output.iterdir()})
            require(snapshots[0] == snapshots[1], f"{identity}: different outputs across clean roots")
    print("PASS: authentic Boulder 01 LOD0/LOD1 and 25 cm construction block, exact WYU WORB hashes, identical clean-root bundles.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("executable", type=Path)
    arguments = parser.parse_args()
    verify(str(arguments.executable.resolve(strict=True)))
