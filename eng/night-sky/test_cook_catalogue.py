"""Selected-source validation must precede any generated output writes."""
import contextlib
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest import mock

import cook_catalogue


class CatalogueSourceIdTests(unittest.TestCase):
    def reject_without_writes(self, ids):
        for existing_output in (False, True):
            with self.subTest(ids=ids, existing_output=existing_output), tempfile.TemporaryDirectory() as directory:
                root = Path(directory)
                selected, output, manifest = root / "selected.csv", root / "sky.hlsli", root / "manifest.json"
                selected.write_text("id,proper,ra,dec,mag,ci\n" +
                                    "".join(f"{source_id},Fixture,0,0,0,0.65\n" for source_id in ids), encoding="utf-8")
                if existing_output:
                    output.write_bytes(b"existing shader")
                    manifest.write_bytes(b"existing manifest")
                with mock.patch.multiple(cook_catalogue, SELECTED=selected, OUTPUT=output, HERE=root):
                    with self.assertRaises(ValueError):
                        cook_catalogue.cook()
                if existing_output:
                    self.assertEqual(b"existing shader", output.read_bytes())
                    self.assertEqual(b"existing manifest", manifest.read_bytes())
                else:
                    self.assertFalse(output.exists())
                    self.assertFalse(manifest.exists())

    def test_numeric_duplicate_spellings_are_rejected(self):
        for alias in ("1", "01", "+1", " 1"):
            self.reject_without_writes(("1", alias))

    def test_ids_outside_uint_range_are_rejected(self):
        for source_id in ("0", "-1", "4294967296", "999999999999999999999", "not-an-id"):
            self.reject_without_writes((source_id,))

    def test_uint_boundary_ids_are_accepted(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            selected, output = root / "selected.csv", root / "sky.hlsli"
            selected.write_text("id,proper,ra,dec,mag,ci\n1,First,0,0,0,0.65\n"
                                "4294967295,Last,12,0,0,0.65\n", encoding="utf-8")
            with mock.patch.multiple(cook_catalogue, SELECTED=selected, OUTPUT=output, HERE=root):
                with contextlib.redirect_stdout(io.StringIO()):
                    cook_catalogue.cook()
            self.assertTrue(output.exists())
            self.assertEqual(2, json.loads((root / "manifest.json").read_text(encoding="utf-8"))["starCount"])


if __name__ == "__main__":
    unittest.main()
