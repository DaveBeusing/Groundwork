"""Nebula row validation must reject malformed shader constants before writing output."""
import contextlib
import io
import math
from pathlib import Path
import re
import struct
import tempfile
import unittest
from unittest import mock

import cook_nebulae


class NebulaRingTests(unittest.TestCase):
    @staticmethod
    def write_source(path, kind, ring, width):
        path.write_text("name,ra,dec,major,minor,angle,kind,brightness,red,green,blue,ring,width,side\n"
                        "Valid cloud,0,0,2,1,0,cloud,1,1,1,1,0,0,\n"
                        f"Fixture,12,0,2,1,0,{kind},1,1,1,1,{ring},{width},\n", encoding="utf-8")

    def reject_without_writes(self, kind, ring, width):
        for existing_output in (False, True):
            with self.subTest(kind=kind, ring=ring, width=width, existing_output=existing_output):
                with tempfile.TemporaryDirectory() as directory:
                    root = Path(directory)
                    source, output = root / "nebulae.csv", root / "nebulae.hlsli"
                    self.write_source(source, kind, ring, width)
                    if existing_output:
                        output.write_bytes(b"existing shader")
                    with mock.patch.multiple(cook_nebulae, SOURCE=source, OUTPUT=output):
                        with self.assertRaises(ValueError):
                            cook_nebulae.cook()
                    if existing_output:
                        self.assertEqual(b"existing shader", output.read_bytes())
                    else:
                        self.assertFalse(output.exists())

    def test_negative_radius_or_width_cannot_cancel_in_the_sum(self):
        self.reject_without_writes("ring", -.1, .2)
        self.reject_without_writes("cloud", .2, -.1)

    def test_inverse_width_must_fit_finite_shader_float(self):
        for width in (1e-40, 1e-320, math.ulp(0.0)):
            self.reject_without_writes("ring", .2, width)

    def test_existing_kind_and_outer_radius_limits_remain(self):
        self.reject_without_writes("ring", .2, 0)
        self.reject_without_writes("cloud", .2, .1)
        self.reject_without_writes("ring", .9, .2)

    def test_zero_width_cloud_and_finite_ring_widths_are_supported(self):
        maximum_float = float.fromhex("0x1.fffffep+127")
        for kind, ring, width in (("cloud", 0, 0), ("ring", .7, .1), ("ring", .2, 1.3 / maximum_float)):
            with self.subTest(kind=kind, width=width), tempfile.TemporaryDirectory() as directory:
                root = Path(directory)
                source, output = root / "nebulae.csv", root / "nebulae.hlsli"
                self.write_source(source, kind, ring, width)
                with mock.patch.multiple(cook_nebulae, SOURCE=source, OUTPUT=output):
                    with contextlib.redirect_stdout(io.StringIO()):
                        cook_nebulae.cook()
                constants = re.findall(r"float4\(([^)]+)\)", output.read_text(encoding="utf-8"))
                self.assertEqual(8, len(constants))
                for vector in constants:
                    for literal in vector.split(","):
                        value = struct.unpack("<f", struct.pack("<f", float(literal)))[0]
                        self.assertTrue(math.isfinite(value))


if __name__ == "__main__":
    unittest.main()
