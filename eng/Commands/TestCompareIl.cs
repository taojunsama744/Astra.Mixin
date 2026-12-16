namespace Astra.Build;

internal static class TestCompareIl
{
    internal const string Description = "Unit checks for offline ILVerify report comparison.";

    internal static Value Bad(Value path, Value items)
    {
        return Val("\n").Join((Collect(items.Select(pair0 => $"[IL]: Error [Unverifiable]: [{path} : Demo::{pair0[0]}(int32)][offset {pair0[1]}] Bad IL.")) + Seq($"{items.Length} Error(s) Verifying {path}")));
    }

    internal static Value Good(Value path)
    {
        return $"All Classes and Methods in {path} Verified.";
    }

    internal static void TestMovedAndReordered()
    {
        Value old = ((Good("/a/Host.dll") + "\n") + Bad("/a/Lib.dll", Seq(Seq("M", "0x1"))));
        Value @new = ((Bad("C:\\测试 1\\Lib.dll", Seq(Seq("M", "0x1"))) + "\n") + Good("C:\\测试 1\\Host.dll"));
        Value result = CompareIl.Compare(old, (@new + "\nAM230: export stopped"));
        Equal(result["counts"], Map(("original", 1), ("staged", 1), ("added", 0), ("removed", 0), ("matched", 1)));
    }

    internal static void TestOffsetsAndMultiplicity()
    {
        Value old = Bad("a.dll", Seq(Seq("M", "0x1"), Seq("M", "0x1")));
        Value @new = Bad("a.dll", Seq(Seq("M", "0x1"), Seq("M", "0x2"), Seq("N", "0x1")));
        Equal(CompareIl.Compare(old, @new)["counts"], Map(("original", 2), ("staged", 3), ("added", 2), ("removed", 1), ("matched", 1)));
    }

    internal static void TestRuleChanges()
    {
        Value old = Bad("a.dll", Seq(Seq("A", "0x2")));
        Value @new = old.Replace("Unverifiable", "InitOnly");
        Equal(CompareIl.Compare(old, @new)["counts"]["matched"], 0);
    }

    internal static void TestCleanAndFixed()
    {
        Equal(CompareIl.Compare(Good("a.dll"), Good("a.dll"))["counts"]["staged"], 0);
        Equal(CompareIl.Compare(Bad("a.dll", Seq(Seq("M", "0x4"))), Good("a.dll"))["counts"]["removed"], 1);
    }

    internal static void TestDifferentInputs()
    {
        Throws("", () =>
        {
            CompareIl.Compare(Good("host.dll"), Good("other.dll"));
        });
    }

    internal static void TestIncompleteAndUnexpected()
    {
        Value single = Bad("a.dll", Seq(Seq("M", "0x1")));
        foreach (var log in Seq(
            "", single.Lines()[0], single.Lines()[1], (Good("a.dll") + "\nAM230: stopped"),
            (Good("a.dll") + "\ninvalid verifier output"), ((single + "\n") + Good("a.dll")),
            ((Good("a.dll") + "\n") + Good("elsewhere/a.dll")), ((Good("a.dll") + "\n") + single)))
        {
            Throws("", () =>
            {
                CompareIl.Parse(log);
            });
        }
    }

    internal static void TestWindowsLogEncodings()
    {
        using (var d = new Workspace())
        {
            Value path = FilePath(d) / "log";
            Value line = Good("C:\\原始\\Host.dll");
            foreach (var encoding in Seq("utf-16", "utf-8-sig", "utf-8"))
            {
                path.WriteBytes(line.Encode(encoding));
                Equal(CompareIl.ReadLog(path), line);
            }
        }
    }

    internal static void TestTruncatedStatistics()
    {
        Value stats = "\nTypes found: 1\nTypes verified: 1\nMethods found: 3\nMethods verified: 3";
        Value log = (Good("a.dll") + stats);
        Equal(CompareIl.Parse(log)[0], Map(("a.dll", 0)));
        foreach (var broken in Seq(
            log.Slice(Nil, -1), (log.Slice(Nil, -1) + "2"), ((log + "\n") + Good("b.dll")), (log + stats), (stats + log),
            log.Split("\nMethods verified")[0]))
        {
            Throws("", () =>
            {
                CompareIl.Parse(broken);
            });
        }
    }

    internal static void TestMetadataAndDetailChanges()
    {
        Value before = Bad("x.dll", Seq(Seq("Call", "0x3")));
        foreach (var after in Seq(
            before.Replace("[IL]", "[MD]"), before.Replace("int32", "int64"),
            before.Replace("Bad IL.", "Different issue.")))
        {
            Equal(CompareIl.Compare(before, after)["counts"]["matched"], 0);
        }
    }

    internal static void TestCliDoesNotApproveMatchingErrors()
    {
        using (var temp = new Workspace())
        {
            var (old, @new) = Seq(FilePath(temp) / "old.log", FilePath(temp) / "new.log");
            Value issue = Bad("Lib.dll", Seq(Seq("Calc", "0x5")));
            old.WriteText(issue);
            foreach (var (value, code) in Seq(Seq(issue, 2), Seq(Good("Lib.dll"), 0), Seq("", 1)))
            {
                @new.WriteText(value);
                Value p = Execute(Seq("dotnet", ToolAssembly, "compare-il", old, @new, "--json"), timeout: 15);
                Equal(p["returncode"], code, p["stderr"]);
                if (code != 1)
                {
                    Equal(ParseJson(p["stdout"])["counts"]["staged"], Number(code == 2));
                }
                else
                {
                    Require(p["stderr"].Has("Cannot compare"), "Cannot compare");
                }
            }
        }
    }

    internal static int Start(string[] argv)
    {
        TestMovedAndReordered();
        Log("PASS TestMovedAndReordered");
        TestOffsetsAndMultiplicity();
        Log("PASS TestOffsetsAndMultiplicity");
        TestRuleChanges();
        Log("PASS TestRuleChanges");
        TestCleanAndFixed();
        Log("PASS TestCleanAndFixed");
        TestDifferentInputs();
        Log("PASS TestDifferentInputs");
        TestIncompleteAndUnexpected();
        Log("PASS TestIncompleteAndUnexpected");
        TestWindowsLogEncodings();
        Log("PASS TestWindowsLogEncodings");
        TestTruncatedStatistics();
        Log("PASS TestTruncatedStatistics");
        TestMetadataAndDetailChanges();
        Log("PASS TestMetadataAndDetailChanges");
        TestCliDoesNotApproveMatchingErrors();
        Log("PASS TestCliDoesNotApproveMatchingErrors");
        return 0;
    }
}
