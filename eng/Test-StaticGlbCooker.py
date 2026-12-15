"""Verify the static GLB cooker with in-memory, original fixtures."""

import argparse
import hashlib
import json
from pathlib import Path
import struct
import subprocess
from tempfile import TemporaryDirectory
import zlib


def png_chunk(kind, data):
    return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))


def make_png(red, width=1, repetitions=1):
    header = struct.pack(">IIBBBBB", width, 1, 8, 6, 0, 0, 0)
    pixels = zlib.compress(bytes((0, red, 37, 83, 255)) * repetitions)
    return (
        b"\x89PNG\r\n\x1a\n"
        + png_chunk(b"IHDR", header)
        + png_chunk(b"IDAT", pixels)
        + png_chunk(b"IEND", b"")
    )


def make_glb(red=51, defect=None, height=1.0, split_images=False, full_material=False):
    binary = bytearray()
    views = []

    def view(data):
        binary.extend(b"\0" * (-len(binary) % 4))
        views.append({"buffer": 0, "byteOffset": len(binary), "byteLength": len(data)})
        binary.extend(data)
        return len(views) - 1

    position = view(struct.pack("<9f", 0, 0, 0, 1, 0, 0, 0, height, 0))
    indices = view(struct.pack("<3H", 0, 1, 3 if defect == "index" else 2))
    normal = view(struct.pack("<9f", *([0, 0, 1] * 3)))
    uv = view(struct.pack("<6f", 0, 0, 1, 0, 0, 1))
    tangent = None
    if full_material or defect in ("parallel_tangent", "bad_tangent_handedness"):
        basis = [0, 0, 1, -1] if defect == "parallel_tangent" else [1, 0, 0, -1]
        if defect == "bad_tangent_handedness":
            basis[3] = 0
        tangent = view(struct.pack("<12f", *(basis * 3)))
    embedded = view(make_png(red, width=1025 if defect == "png" else 1,
                             repetitions=4096 if defect == "png_inflate" else 1))
    second_image = view(make_png(77)) if split_images else None
    document = {
        "asset": {"version": "2.0"},
        "buffers": [{"byteLength": len(binary)}],
        "bufferViews": views,
        "accessors": [
            {"bufferView": position, "componentType": 5126, "count": 3, "type": "VEC3",
             "min": [0, 0, 0], "max": [1, height, 0]},
            {"bufferView": indices, "componentType": 5123, "count": 3, "type": "SCALAR"},
            {"bufferView": normal, "componentType": 5126, "count": 3, "type": "VEC3"},
            {"bufferView": uv, "componentType": 5126, "count": 3, "type": "VEC2"},
        ],
        "meshes": [{"primitives": [{"attributes": {"POSITION": 0, "NORMAL": 2, "TEXCOORD_0": 3},
                                    "indices": 1, "material": 0}]}],
        "nodes": [{"mesh": 0}],
        "scenes": [{"nodes": [0]}],
        "scene": 0,
        "materials": [{"pbrMetallicRoughness": {"baseColorTexture": {"index": 0}},
                       "occlusionTexture": {"index": 0}}],
        "images": [{"bufferView": embedded, "mimeType": "image/png"}],
        "textures": [{"source": 0}],
    }
    if tangent is not None:
        document["accessors"].append({"bufferView": tangent, "componentType": 5126, "count": 3, "type": "VEC4"})
        document["meshes"][0]["primitives"][0]["attributes"]["TANGENT"] = 4
    if full_material:
        material = document["materials"][0]
        material["pbrMetallicRoughness"].update({"baseColorFactor": [0.25, 0.5, 0.75, 1],
                                               "metallicFactor": 0.25, "roughnessFactor": 0.75,
                                               "metallicRoughnessTexture": {"index": 0}})
        material["normalTexture"] = {"index": 0, "scale": 0.5}
        material["emissiveTexture"] = {"index": 0}
        material["emissiveFactor"] = [0.1, 0.2, 0.3]
        material["occlusionTexture"]["strength"] = 0.35
    if split_images:
        document["images"].append({"bufferView": second_image, "mimeType": "image/png"})
        document["textures"].append({"source": 1})
        document["materials"][0]["occlusionTexture"]["index"] = 1
    if defect == "bounds":
        document["accessors"][0]["max"] = [0, 0, 0]
    if defect == "unused_textures":
        document["textures"] *= 65
    if defect == "unused_sampler":
        document["samplers"] = [{}] * 65
    if defect == "sparse":
        document["accessors"][0]["sparse"] = {}
    if defect == "normal":
        offset = views[normal]["byteOffset"]
        struct.pack_into("<f", binary, offset, 2.0)
    if defect == "uri":
        document["images"] = [{"uri": "../outside.png"}]
    if defect == "offset":
        document["accessors"][0]["byteOffset"] = 16
    if defect == "transform":
        document["nodes"][0]["translation"] = [1, 0, 0]
    if defect == "external_buffer":
        document["buffers"][0]["uri"] = "https://example.invalid/model.bin"
    if defect == "oversize":
        document["accessors"][0]["count"] = 1000000000
    if defect == "control_in_attribute":
        document["meshes"][0]["primitives"][0]["attributes"]["INVALID\nREPORT"] = 0
    if defect == "min_version":
        document["asset"]["minVersion"] = "2.1"
    if defect == "accessor_extension":
        document["accessors"][0]["extensions"] = {"EXAMPLE_unsupported": {}}
    encoded = json.dumps(document, separators=(",", ":")).encode("utf-8")
    if defect == "duplicate":
        encoded = b'{"scene":0,' + encoded[1:]
    encoded += b" " * (-len(encoded) % 4)
    binary.extend(b"\0" * (-len(binary) % 4))
    chunks = struct.pack("<I4s", len(encoded), b"JSON") + encoded + struct.pack("<I4s", len(binary), b"BIN\0") + binary
    return struct.pack("<4sII", b"glTF", 2, 12 + len(chunks)) + chunks


def snapshot(path):
    return {file.name: file.read_bytes() for file in path.iterdir()}


def checked_manifest(path):
    manifest = json.loads((path / "manifest.json").read_bytes())
    assert manifest["version"] == 1
    for asset in manifest["assets"]:
        data = (path / asset["file"]).read_bytes()
        assert asset["bytes"] == len(data)
        assert asset["sha256"] == hashlib.sha256(data).hexdigest()
    return manifest


def run(executable, root, second_executable=None):
    def cook(parent, source, *, reject=False, previous=None, expected_reuse=None, texture_reuse=None):
        parent.mkdir()
        input_path = parent / "fixture.glb"
        input_path.write_bytes(source)
        output = parent / "cooked"
        command = [second_executable if parent.name == "second" and second_executable else executable, input_path, output, "original/static-cooker-fixture", "CC0-1.0"]
        if previous is not None:
            command.append(previous)
        process = subprocess.run(command, capture_output=True, text=True, check=False)
        if reject:
            assert process.returncode == 1, (parent.name, process.returncode, process.stderr)
            assert "Static GLB cook rejected" in process.stderr, process.stderr
            assert len(process.stderr.strip().splitlines()) == 1, process.stderr
            assert not output.exists()
            assert not list(parent.glob(".groundwork-glb-*"))
        elif process.returncode != 0:
            raise RuntimeError(f"{parent.name}: {process.stderr}")
        if expected_reuse is not None:
            meshes, attributes = expected_reuse
            assert f"Previous bundle reuse: {meshes} geometry, {attributes} vertex attributes." in process.stderr
        if texture_reuse is not None:
            assert f"Previous bundle reuse: {texture_reuse} textures." in process.stderr, process.stderr
        return output

    full = cook(root / "full-material", make_glb(full_material=True))
    full_manifest = checked_manifest(full)
    full_material = json.loads((full / full_manifest["materials"][0]["file"]).read_bytes())
    assert full_material["occlusionTextureStrength"] == 0.35
    assert full_material["ambientOcclusion"] == 1
    assert all(value is not None for value in full_material["textures"].values())
    attributes = (full / full_manifest["primitives"][0]["vertexAttributes"]["file"]).read_bytes()
    assert struct.unpack_from("<4sIII", attributes) == (b"GWVA", 1, 3, 7)
    assert struct.unpack_from("<4f", attributes, 16 + 3 * (12 + 8)) == (1, 0, 0, -1)
    for defect in ("parallel_tangent", "bad_tangent_handedness"):
        cook(root / defect, make_glb(defect=defect), reject=True)

    source = make_glb()
    first = cook(root / "first", source)
    second = cook(root / "second", source)
    assert snapshot(first) == snapshot(second)
    manifest = checked_manifest(first)
    assert manifest["parser"] == {"name": "SharpGLTF.Core", "version": "1.0.7"}
    assert manifest["dependencyGraphVersion"] == 1
    graph = {entry["file"]: entry["dependsOn"] for entry in manifest["dependencies"]}
    assert set(graph) == set(snapshot(first)) - {"manifest.json"}
    assert all(dependency in graph for edges in graph.values() for dependency in edges)
    primitive = manifest["primitives"][0]
    assert graph[primitive["geometry"]["file"]] == []
    assert len(graph[primitive["material"]["file"]]) == 2
    unchanged = cook(root / "unchanged", source, previous=first, expected_reuse=(1, 1), texture_reuse=2)
    assert snapshot(unchanged) == snapshot(first)
    assert manifest["source"]["sha256"] == hashlib.sha256(source).hexdigest()
    assert primitive["vertices"] == 3 and primitive["triangles"] == 1
    geometry = (first / primitive["geometry"]["file"]).read_bytes()
    assert struct.unpack("<4sIII", geometry[:16]) == (b"WORB", 1, 3, 3)
    assert struct.unpack("<3I", geometry[-12:]) == (0, 1, 2)
    attributes = (first / primitive["vertexAttributes"]["file"]).read_bytes()
    assert struct.unpack("<4sIII", attributes[:16]) == (b"GWVA", 1, 3, 3)
    material = json.loads((first / primitive["material"]["file"]).read_bytes())
    for name, pixel in (("baseColor", bytes((51, 37, 83, 255))), ("ambientOcclusion", bytes((51, 51, 51, 255)))):
        path = first / material["textures"][name]["asset"]["file"]
        cooked = path.read_bytes()
        assert cooked.startswith(b"GWTX") and cooked.endswith(pixel)

    changed_source = make_glb(red=155)
    rebuilt = cook(root / "texture-change-full", changed_source)
    reused = cook(root / "texture-change", changed_source, previous=first, expected_reuse=(1, 1), texture_reuse=0)
    assert snapshot(reused) == snapshot(rebuilt)
    changed = checked_manifest(reused)["primitives"][0]
    assert changed["geometry"] == primitive["geometry"]
    assert changed["vertexAttributes"] == primitive["vertexAttributes"]
    assert changed["material"] != primitive["material"]
    model_reused = cook(root / "model-reuse", make_glb(height=0.25), previous=first,
                        expected_reuse=(0, 1), texture_reuse=2)
    model_change = checked_manifest(cook(root / "second-mesh", make_glb(height=0.25)))["primitives"][0]
    assert snapshot(model_reused) == snapshot(root / "second-mesh" / "cooked")
    assert model_change["geometry"] != primitive["geometry"]
    assert model_change["material"] == primitive["material"]

    split_first = cook(root / "split-first", make_glb(split_images=True))
    split_changed = make_glb(red=155, split_images=True)
    split_reused = cook(root / "split-reuse", split_changed, previous=split_first,
                        expected_reuse=(1, 1), texture_reuse=1)
    split_full = cook(root / "split-full", split_changed)
    assert snapshot(split_reused) == snapshot(split_full)
    old_graph = {entry["file"]: entry["dependsOn"] for entry in checked_manifest(split_first)["dependencies"]}
    new_graph = {entry["file"]: entry["dependsOn"] for entry in checked_manifest(split_full)["dependencies"]}
    assert len(set(old_graph) - set(new_graph)) == 2  # one texture and its material

    # Stale recipes and damaged files are cache misses, not failed imports.
    for case in ("cache-corrupt-texture", "cache-old-recipe"):
        cache = root / case
        cache.mkdir()
        for name, content in snapshot(first).items():
            (cache / name).write_bytes(content)
        if case == "cache-corrupt-texture":
            for path in cache.glob("*.gwtx"):
                path.write_bytes(b"corrupt")
        else:
            cached_manifest = checked_manifest(cache)
            cached_manifest["textureRecipeVersion"] = 999
            (cache / "manifest.json").write_text(json.dumps(cached_manifest), encoding="utf-8")
        fallback = cook(root / (case + "-result"), source, previous=cache, texture_reuse=0)
        assert snapshot(fallback) == snapshot(first)

    # A supported texture envelope can still belong to a different cook recipe. These are
    # hash-consistent cache bundles with unchanged decoded source and identical opaque texels.
    # The current embedded importer requests null, so v2(+0/-0/.5) must miss while AO still reuses.
    def replace_asset(value, old_sha, new_sha, suffix, byte_count):
        if isinstance(value, dict):
            previous_sha = value.get("sha256")
            result = {key: replace_asset(item, old_sha, new_sha, suffix, byte_count)
                      for key, item in value.items()}
            if previous_sha == old_sha and "bytes" in result:
                result["bytes"] = byte_count
            return result
        if isinstance(value, list):
            return [replace_asset(item, old_sha, new_sha, suffix, byte_count) for item in value]
        if isinstance(value, str):
            return {old_sha: new_sha, old_sha + suffix: new_sha + suffix,
                    "sha256:" + old_sha: "sha256:" + new_sha}.get(value, value)
        return value

    for label, cutoff_bits in (("positive-zero", 0), ("negative-zero", 0x80000000), ("half", 0x3f000000)):
        cache = root / ("cache-alpha-" + label)
        cache.mkdir()
        for name, content in snapshot(first).items():
            (cache / name).write_bytes(content)
        cached_manifest = checked_manifest(cache)
        descriptor = cached_manifest["materials"][0]
        cached_material = json.loads((cache / descriptor["file"]).read_bytes())
        base = cached_material["textures"]["baseColor"]["asset"]
        original = (cache / base["file"]).read_bytes()
        assert struct.unpack_from("<I", original, 80)[0] == 1
        masked = bytearray(original[:116] + struct.pack("<I", cutoff_bits) + original[116:])
        struct.pack_into("<I", masked, 80, 2)
        masked_sha = hashlib.sha256(masked).hexdigest()
        (cache / (masked_sha + ".gwtx")).write_bytes(masked)
        cached_material = replace_asset(cached_material, base["sha256"], masked_sha, ".gwtx", len(masked))
        material_bytes = json.dumps(cached_material, separators=(",", ":")).encode("utf-8")
        material_sha = hashlib.sha256(material_bytes).hexdigest()
        (cache / (material_sha + ".gwmat")).write_bytes(material_bytes)
        cached_manifest = replace_asset(cached_manifest, base["sha256"], masked_sha, ".gwtx", len(masked))
        cached_manifest = replace_asset(cached_manifest, descriptor["sha256"], material_sha, ".gwmat", len(material_bytes))
        (cache / "manifest.json").write_text(json.dumps(cached_manifest), encoding="utf-8")
        checked_manifest(cache)
        fallback = cook(root / ("cache-alpha-result-" + label), source, previous=cache,
                        expected_reuse=(1, 1), texture_reuse=1)
        assert snapshot(fallback) == snapshot(first)

    # A valid digest over a different mesh is not sufficient to trust the former output.
    untrusted = root / "tampered-bundle"
    untrusted.mkdir()
    for name, content in snapshot(first).items():
        (untrusted / name).write_bytes(content)
    wrong_geometry = bytearray(geometry)
    struct.pack_into("<f", wrong_geometry, 16, 0.75)
    wrong_sha = hashlib.sha256(wrong_geometry).hexdigest()
    (untrusted / (wrong_sha + ".worb")).write_bytes(wrong_geometry)
    manifest["primitives"][0]["geometry"].update({"sha256": wrong_sha, "file": "../not-read.worb"})
    (untrusted / "manifest.json").write_text(json.dumps(manifest), encoding="utf-8")
    recovered = cook(root / "tamper-fallback", changed_source, previous=untrusted, expected_reuse=(0, 1))
    assert snapshot(recovered) == snapshot(rebuilt)
    missing = cook(root / "missing-cache", changed_source, previous=root / "absent", expected_reuse=(0, 0))
    assert snapshot(missing) == snapshot(rebuilt)

    for defect in ("uri", "external_buffer", "offset", "index", "png", "png_inflate", "transform", "oversize",
                   "duplicate", "control_in_attribute", "min_version", "accessor_extension",
                   "bounds", "unused_textures", "unused_sampler", "sparse", "normal"):
        cook(root / defect, make_glb(defect=defect), reject=True)
    cook(root / "truncated", source[:-1], reject=True)

    original_output = snapshot(first)
    process = subprocess.run(
        [executable, root / "first" / "fixture.glb", first, "original/static-cooker-fixture", "CC0-1.0"],
        capture_output=True, text=True, check=False,
    )
    assert process.returncode == 1 and snapshot(first) == original_output
    print("PASS: deterministic outputs, isolated dependency hashes, expected cooked bytes, and fail-closed inputs.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("executable", type=Path)
    parser.add_argument("--second-executable", type=Path)
    arguments = parser.parse_args()
    with TemporaryDirectory(prefix="groundwork-glb-test-") as directory:
        run(arguments.executable.resolve(strict=True), Path(directory),
            arguments.second_executable.resolve(strict=True) if arguments.second_executable else None)
