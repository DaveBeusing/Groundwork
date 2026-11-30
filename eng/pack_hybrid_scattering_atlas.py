"""Produce the losslessly indexed z0-z10 atlas and preserve dense z11 filtering."""

import argparse
import hashlib
import json
from pathlib import Path
from struct import Struct

WIDTH, HEIGHT, DEPTH = 512, 28, 12
TEXELS = WIDTH * HEIGHT * DEPTH
LANES = 32
DEFAULT = (0, 0, 0xffff)
DWORD = Struct("<I")
HALF = Struct("<H")
HEADER = COLOR_PAIR = Struct("<II")
INPUTS = (
    ("rayleigh.rgb9e5", DWORD, "7b4e99b4ed57bc93cb2eacd27af50081613daf10d76d312f7e92ae286cda02fa"),
    ("aerosol.rgb9e5", DWORD, "72cf76235e1c7346caf30327f308f0fa6a26eeef41024d4758b674518be07d9a"),
    ("haze.rg8", HALF, "abf26ff1d7234c3eb5f57f5d9d17ee4af8be416dfeba604394684aa6acdfd6e1"),
)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def load_inputs(directory):
    fields = []
    for name, word, digest in INPUTS:
        data = (directory / name).read_bytes()
        if len(data) != TEXELS * word.size or sha(data) != digest:
            raise ValueError(f"Unexpected baked atlas bytes for {name}")
        fields.append(data)
    return fields


DENSE_TEXELS = WIDTH * HEIGHT
SPARSE_TEXELS = TEXELS - DENSE_TEXELS
BLOCKS = SPARSE_TEXELS // LANES
OCCUPIED = 86578
PALETTE_COUNT = 60131
INDICES_OFFSET = BLOCKS * HEADER.size
INDICES_END = INDICES_OFFSET + 4 * ((OCCUPIED + 1) // 2)
COLORS_OFFSET = (INDICES_END + 7) & ~7
HAZE_OFFSET = COLORS_OFFSET + PALETTE_COUNT * COLOR_PAIR.size
PAYLOAD_BYTES = HAZE_OFFSET + 4 * ((PALETTE_COUNT + 1) // 2)


def pack_halfwords(values):
    array = bytearray()
    for value in values:
        array.extend(HALF.pack(value))
    if len(array) % DWORD.size:
        array.extend(b"\0\0")
    return array


def build(fields):
    headers = bytearray()
    indices = []
    palette = {}
    values = zip(*(word.iter_unpack(data) for (_, word, _), data in zip(INPUTS, fields)))
    for _ in range(BLOCKS):
        base = len(indices)
        mask = 0
        for lane in range(LANES):
            (rayleigh,), (aerosol,), (haze,) = next(values)
            record = rayleigh, aerosol, haze
            if record == DEFAULT:
                continue
            mask |= 1 << lane
            index = palette.get(record)
            if index is None:
                index = len(palette)
                palette[record] = index
            indices.append(index)
        headers.extend(HEADER.pack(mask, base))
    if len(indices) != OCCUPIED or len(palette) != PALETTE_COUNT:
        raise ValueError("Unexpected occupied or deduplicated palette size")
    if max(indices) >= 2**16:
        raise ValueError("The palette no longer fits a uint16 index")
    colors = bytearray()
    for rayleigh, aerosol, _ in palette:
        colors.extend(COLOR_PAIR.pack(rayleigh, aerosol))
    haze = pack_halfwords(word for _, _, word in palette)
    payload = (headers + pack_halfwords(indices) + bytearray(COLORS_OFFSET - INDICES_END) +
               colors + haze)
    dense_color = fields[0][SPARSE_TEXELS * DWORD.size:] + fields[1][SPARSE_TEXELS * DWORD.size:]
    dense_haze = fields[2][SPARSE_TEXELS * HALF.size:]
    return bytes(payload), dense_color, dense_haze


def read_halfword(payload, offset, index):
    word, = DWORD.unpack_from(payload, offset + DWORD.size * (index >> 1))
    return (word >> ((index & 1) * 16)) & 0xffff


def read_texel(payload, dense_color, dense_haze, index):
    if index >= SPARSE_TEXELS:
        terminal_index = index - SPARSE_TEXELS
        rayleigh, = DWORD.unpack_from(dense_color, terminal_index * DWORD.size)
        aerosol, = DWORD.unpack_from(dense_color, (terminal_index + DENSE_TEXELS) * DWORD.size)
        haze, = HALF.unpack_from(dense_haze, terminal_index * HALF.size)
        return rayleigh, aerosol, haze
    block, lane = divmod(index, LANES)
    mask, base = HEADER.unpack_from(payload, block * HEADER.size)
    flag = 1 << lane
    if not mask & flag:
        return DEFAULT
    rank = base + (mask & (flag - 1)).bit_count()
    palette_index = read_halfword(payload, INDICES_OFFSET, rank)
    if palette_index >= PALETTE_COUNT:
        raise ValueError("Palette lookup exceeds the baked payload")
    rayleigh, aerosol = COLOR_PAIR.unpack_from(payload, COLORS_OFFSET + palette_index * COLOR_PAIR.size)
    return rayleigh, aerosol, read_halfword(payload, HAZE_OFFSET, palette_index)


def validate(result, fields):
    payload, dense_color, dense_haze = result
    if (len(payload), len(dense_color), len(dense_haze)) != (PAYLOAD_BYTES, DENSE_TEXELS * 8, DENSE_TEXELS * 2):
        raise ValueError("Unexpected section length")
    if any(payload[INDICES_END:COLORS_OFFSET]) or payload[-2:] != b"\0\0":
        raise ValueError("Bad padding in the index alignment or the odd final palette haze word")
    expected_base = 0
    for block in range(BLOCKS):
        mask, base = HEADER.unpack_from(payload, block * HEADER.size)
        if base != expected_base:
            raise ValueError("The occupancy table does not account for every earlier lane")
        expected_base += mask.bit_count()
    if expected_base != OCCUPIED:
        raise ValueError("Unexpected final occupancy rank")
    reconstructed = [bytearray(len(data)) for data in fields]
    for index in range(TEXELS - 1, -1, -1):
        values = read_texel(payload, dense_color, dense_haze, index)
        for (_, word, _), target, value in zip(INPUTS, reconstructed, values):
            word.pack_into(target, word.size * index, value)
    if reconstructed != fields:
        raise ValueError("Reconstruction did not match the exact baked atlas")


def texture_metadata(name, data, height, stride, format_name):
    return {
        "name": name,
        "bytes": len(data),
        "sha256": sha(data),
        "resource": {
            "dimension": "TEXTURE2D", "alignment": 0, "width": WIDTH, "height": height,
            "depth_or_array_size": 1, "mip_levels": 1, "format": format_name,
            "sample_count": 1, "sample_quality": 0, "layout": "UNKNOWN", "flags": "NONE",
        },
        "source_row_bytes": WIDTH * stride,
        "source_rows": height,
        "shader_resource_view": {
            "dimension": "TEXTURE2D", "format": format_name, "mip_levels": 1,
            "most_detailed_mip": 0, "plane_slice": 0, "shader4_component_mapping": 5768,
        },
    }


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("atlas", type=Path, help="Directory containing the original dense atlas fields")
    cli.add_argument("output", type=Path, help="Directory for the three packed resources and their layout")
    options = cli.parse_args()
    fields = load_inputs(options.atlas)
    result = build(fields)
    if result != build(fields):
        raise ValueError("Second build was not byte-identical")
    validate(result, fields)
    payload, dense_color, dense_haze = result
    metadata = {
        "format": "groundwork-hybrid-scattering-atlas-v1",
        "dimensions_xyz": [WIDTH, HEIGHT, DEPTH],
        "texel_order": "index = x + 512 * (y + 28 * z)",
        "verified_texels": TEXELS,
        "verified_terminal_texels": DENSE_TEXELS,
        "sources": {name: sha(data) for (name, _, _), data in zip(INPUTS, fields)},
        "sparse": {
            "name": "scattering-atlas-hybrid-sparse.bin",
            "bytes": len(payload), "sha256": sha(payload),
            "layers_z": [0, DEPTH - 2],
            "texels": SPARSE_TEXELS, "occupied_texels": OCCUPIED,
            "palette_count": PALETTE_COUNT, "default_rgb9e5_rgb9e5_rg8": DEFAULT,
            "occupancy": {
                "offset": 0, "blocks": BLOCKS, "stride": HEADER.size,
                "words": ["uint32 lane_mask", "uint32 preceding_occupied_rank"],
            },
            "indices": {
                "offset": INDICES_OFFSET, "end": INDICES_END, "uint32_count": (OCCUPIED + 1) // 2,
                "format": "two uint16 indices per uint32, even rank in the low half",
            },
            "colors": {
                "offset": COLORS_OFFSET, "stride": COLOR_PAIR.size,
                "format": "uint2 of Rayleigh then Aerosol RGB9E5",
            },
            "haze": {
                "offset": HAZE_OFFSET, "uint32_count": (PALETTE_COUNT + 1) // 2,
                "format": "two RG8 uint16 values per uint32, even palette index in the low half",
                "final_word_high_half": 0,
            },
            "resource": {
                "dimension": "BUFFER", "alignment": 0, "width_bytes": len(payload),
                "height": 1, "depth_or_array_size": 1, "mip_levels": 1, "format": "UNKNOWN",
                "sample_count": 1, "sample_quality": 0, "layout": "ROW_MAJOR", "flags": "NONE",
            },
            "shader_resource_view": {
                "dimension": "BUFFER", "format": "R32_TYPELESS", "first_element": 0,
                "num_elements": len(payload) // DWORD.size,
                "structure_byte_stride": 0, "flags": "RAW", "shader4_component_mapping": 5768,
            },
        },
        "terminal_z11": {
            "colors": texture_metadata("scattering-atlas-hybrid-terminal.rgb9e5", dense_color, HEIGHT * 2, 4, "R9G9B9E5_SHAREDEXP"),
            "colors_planes": {"rayleigh_y_start": 0, "aerosol_y_start": HEIGHT},
            "haze": texture_metadata("scattering-atlas-hybrid-terminal.rg8", dense_haze, HEIGHT, 2, "R8G8_UNORM"),
        },
        "estimated_bytes_if_64k_allocation_each": sum((len(data) + 65535) // 65536 * 65536 for data in result),
    }
    options.output.mkdir(parents=True, exist_ok=True)
    names = metadata["sparse"]["name"], metadata["terminal_z11"]["colors"]["name"], metadata["terminal_z11"]["haze"]["name"]
    for name, data in zip(names, result):
        with (options.output / name).open("xb") as file:
            file.write(data)
    with (options.output / "hybrid-layout.json").open("x", encoding="utf-8", newline="\n") as file:
        json.dump(metadata, file, indent=2)
        file.write("\n")
    print(json.dumps(metadata, indent=2))


if __name__ == "__main__":
    main()
