"""Unit checks for offline ILVerify report comparison."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from compare_il import compare, parse, read_log


def bad(path, *items):
    return "\n".join([f"[IL]: Error [Unverifiable]: [{path} : Demo::{name}(int32)][offset {offset}] Bad IL."
                     for name, offset in items]+[f"{len(items)} Error(s) Verifying {path}"])


def good(path):
    return f"All Classes and Methods in {path} Verified."


class ComparisonTests(unittest.TestCase):
    def test_moved_and_reordered(self):
        old = good("/a/Host.dll")+"\n"+bad("/a/Lib.dll",("M","0x1"))
        new = bad(r"C:\测试 1\Lib.dll",("M","0x1"))+"\n"+good(r"C:\测试 1\Host.dll")
        result = compare(old, new+"\nAM230: export stopped")
        self.assertEqual(result["counts"],dict(original=1,staged=1,added=0,removed=0,matched=1))

    def test_offsets_and_multiplicity(self):
        old = bad("a.dll",("M","0x1"),("M","0x1"))
        new = bad("a.dll",("M","0x1"),("M","0x2"),("N","0x1"))
        self.assertEqual(compare(old,new)["counts"],dict(original=2,staged=3,added=2,removed=1,matched=1))

    def test_rule_changes(self):
        old = bad("a.dll",("A","0x2"))
        new = old.replace("Unverifiable", "InitOnly")
        self.assertEqual(compare(old,new)["counts"]["matched"],0)

    def test_clean_and_fixed(self):
        self.assertEqual(compare(good("a.dll"),good("a.dll"))["counts"]["staged"],0)
        self.assertEqual(compare(bad("a.dll",("M","0x4")),good("a.dll"))["counts"]["removed"],1)

    def test_different_inputs(self):
        with self.assertRaises(ValueError):
            compare(good("host.dll"),good("other.dll"))

    def test_incomplete_and_unexpected(self):
        single = bad("a.dll",("M","0x1"))
        for log in ("",single.splitlines()[0],single.splitlines()[1],good("a.dll")+"\nAM230: stopped",
                    good("a.dll")+"\ninvalid verifier output",single+"\n"+good("a.dll"),
                    good("a.dll")+"\n"+good("elsewhere/a.dll"),good("a.dll")+"\n"+single):
            with self.subTest(log=log), self.assertRaises(ValueError):
                parse(log)

    def test_windows_log_encodings(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d)/"log"
            line = good(r"C:\原始\Host.dll")
            for encoding in ("utf-16","utf-8-sig","utf-8"):
                path.write_bytes(line.encode(encoding))
                self.assertEqual(read_log(path),line)

    def test_truncated_statistics(self):
        stats = "\nTypes found: 1\nTypes verified: 1\nMethods found: 3\nMethods verified: 3"
        log = good("a.dll") + stats
        self.assertEqual(parse(log)[0], {"a.dll": 0})
        for broken in (log[:-1], log[:-1]+"2", log+"\n"+good("b.dll"), log+stats, stats+log,
                       log.split("\nMethods verified")[0]):
            with self.subTest(broken=broken), self.assertRaises(ValueError):
                parse(broken)

    def test_metadata_and_detail_changes(self):
        before = bad("x.dll", ("Call","0x3"))
        for after in (before.replace("[IL]","[MD]"), before.replace("int32","int64"),
                      before.replace("Bad IL.", "Different issue.")):
            with self.subTest(after=after):
                self.assertEqual(compare(before, after)["counts"]["matched"], 0)

    def test_cli_does_not_approve_matching_errors(self):
        with tempfile.TemporaryDirectory() as temp:
            old, new = Path(temp)/"old.log", Path(temp)/"new.log"
            issue = bad("Lib.dll", ("Calc", "0x5"))
            old.write_text(issue, encoding="utf-8")
            for value, code in [(issue, 2), (good("Lib.dll"), 0), ("", 1)]:
                new.write_text(value, encoding="utf-8")
                p = subprocess.run([sys.executable, str(Path(__file__).with_name("compare_il.py")),
                                    old, new, "--json"], capture_output=True, text=True, timeout=15)
                self.assertEqual(p.returncode, code, p.stderr)
                if code != 1:
                    self.assertEqual(json.loads(p.stdout)["counts"]["staged"], int(code == 2))
                else:
                    self.assertIn("Cannot compare", p.stderr)


if __name__ == "__main__":
    unittest.main()
