"""Negative tests for the release report combiner. All data are in-memory fixtures."""
import tempfile
import unittest
from pathlib import Path

from check_freeze import BASELINE
from check_portable import CHECKS, PLAN, RIDS, VERSION, combine, read_report


class NativeReports(unittest.TestCase):
    def setUp(self):
        self.rows = [dict(version=VERSION, archiveSha256="a" * 64, schema=PLAN,
                          rid=rid, runtime="11.0.1", checks=CHECKS, bindingsSha256="b" * 64) for rid in RIDS]

    def test_order_is_stable(self):
        self.assertEqual(combine(self.rows[::-1], "a" * 64)["platforms"], self.rows)

    def test_missing_platform(self):
        with self.assertRaisesRegex(RuntimeError, "Missing"):
            combine(self.rows[:1], "a" * 64)

    def test_duplicate_platform(self):
        with self.assertRaisesRegex(RuntimeError, "Duplicate"):
            combine([self.rows[0], *self.rows], "a" * 64)

    def test_mismatches(self):
        for field, value in (("rid", "unknown"), ("schema", PLAN - 1), ("version", "other"),
                             ("archiveSha256", "c" * 64), ("runtime", "10.0.1"), ("checks", CHECKS[:-1]),
                             ("bindingsSha256", "c" * 64), ("bindingsSha256", "")):
            with self.subTest(field=field), self.assertRaises(RuntimeError):
                combine([dict(self.rows[0], **{field: value}), *self.rows[1:]], "a" * 64)


    def test_unanimous_but_wrong_rc3_binding(self):
        digest = BASELINE["archiveSha256"]
        with self.assertRaisesRegex(RuntimeError, "frozen RC3"):
            combine([dict(row, archiveSha256=digest) for row in self.rows], digest)

    def test_incomplete_or_mistyped_record(self):
        for row in (None, {}, dict(self.rows[0], schema=float(PLAN)), dict(self.rows[0], runtime=11)):
            with self.subTest(row=row), self.assertRaisesRegex(RuntimeError, "Malformed"):
                combine([row, *self.rows[1:]], "a" * 64)

    def test_duplicate_json_property(self):
        with tempfile.TemporaryDirectory() as temp:
            file = Path(temp) / "report.json"
            file.write_text('{"rid":"linux-x64","rid":"win-x64"}', encoding="utf-8")
            with self.assertRaisesRegex(RuntimeError, "Repeated JSON"):
                read_report(file)


if __name__ == "__main__":
    unittest.main()
