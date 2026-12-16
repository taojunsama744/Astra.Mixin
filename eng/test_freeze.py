"""Mutation tests for the 1.0 baseline. No shipping files or test reports are edited."""
from pathlib import Path
import unittest

from check_freeze import BASELINE, command_surface, compare, diagnostics, fingerprint, public_api, rc3_api, rc3_diagnostics
from check_pulse import VERSION


class Freeze(unittest.TestCase):
    def test_api_does_not_follow_an_edited_snapshot(self):
        doc = (Path(__file__).resolve().parents[1] / "docs/PublicAPI.md").read_text(encoding="utf-8")
        expected = BASELINE["surface"]["publicApi"]
        original = rc3_api(doc, VERSION)
        compare(expected, public_api("New release notes\n" + original.replace("\n", "\r\n")))
        for old, new in (("public int AssignmentWindow", "public long AssignmentWindow"),
                         ("public bool Writable", "public bool WriteBack"),
                         ("ModifyReceiver = 23", "ModifyReceiver = 22"),
                         ("public const int CurrentSchema = 18", "public const int CurrentSchema = 19")):
            with self.subTest(member=old), self.assertRaisesRegex(RuntimeError, "Astra.Mixin"):
                compare(expected, public_api(rc3_api(doc.replace(old, new), VERSION)))

    def test_reviewed_extensions_are_required(self):
        doc = (Path(__file__).resolve().parents[1] / "docs/PublicAPI.md").read_text(encoding="utf-8")
        for text in ("public string Pattern { get; }", "public ModifyExpressionValueAttribute(string method)"):
            with self.subTest(text=text), self.assertRaisesRegex(RuntimeError, "reviewed API"):
                rc3_api(doc.replace(text, ""), VERSION)
        with self.assertRaisesRegex(RuntimeError, "ASA045"):
            rc3_diagnostics([], {"ASA045": ["AM340"]})

    def test_only_the_help_prose_is_free_to_change(self):
        def command(option, prose):
            def help_text(*args):
                if args == ("--help",):
                    return "  astra-mixin new plugin.id [options]"
                return f"astra-mixin new plugin.id [options]\n  {option:<28} {prose}"
            return command_surface(help_text)
        expected = command("--at head|return|value|condition", "Template type")
        compare(expected, command("--at head|return|value|condition", "模板类型"))
        for option in ("--location head|return", "--at head|return", "--at"):
            with self.subTest(option=option), self.assertRaisesRegex(RuntimeError, "contract.new"):
                compare(expected, command(option, "Template type"))

    def test_diagnostic_mapping_and_editor_action(self):
        row = dict(Code="ASA043", WeaverCodes=["AM217", "AM218"], Advice="Use ref", EditorFix="Add ref")
        expected = diagnostics([row])
        self.assertEqual(expected, diagnostics([dict(row, Advice="改为 ref", EditorFix="补全 ref")]))
        for change in (dict(Code="ASA044"), dict(WeaverCodes=["AM217"]), dict(EditorFix=None)):
            self.assertNotEqual(expected, diagnostics([dict(row, **change)]))

    def test_schema_checks_content_not_key_order(self):
        self.assertEqual(fingerprint(dict(type="object", required=["id"])),
                         fingerprint(dict(required=["id"], type="object")))
        self.assertNotEqual(fingerprint(dict(type="object", required=["id"])),
                            fingerprint(dict(type="object", required=[])))

    def test_field_removal_and_version_drift(self):
        current = BASELINE["surface"]
        for change in (dict(plan=17), dict(contract="1.0.0.0"), dict(schemas={}), dict(framework="net10.0")):
            with self.subTest(change=change), self.assertRaisesRegex(RuntimeError, "freeze"):
                compare(current, dict(current, **change))


if __name__ == "__main__":
    unittest.main()
