namespace Astra.Build;

internal static class TestFreeze
{
    internal const string Description = "Mutation tests for the 1.0 baseline. No shipping files or test reports are edited.";

    internal static void TestApiDoesNotFollowAnEditedSnapshot()
    {
        Value doc = (Root / "docs/PublicAPI.md").ReadText();
        Value expected = CheckFreeze.BASELINE["surface"]["publicApi"];
        Value original = CheckFreeze.Rc3Api(doc, BuildInfo.Version);
        CheckFreeze.Compare(expected, CheckFreeze.PublicApi(("New release notes\n" + original.Replace("\n", "\r\n"))));
        foreach (var (old, @new) in Seq(
            Seq("public int AssignmentWindow", "public long AssignmentWindow"),
            Seq("public bool Writable", "public bool WriteBack"), Seq("ModifyReceiver = 23", "ModifyReceiver = 22"),
            Seq("public const int CurrentSchema = 21", "public const int CurrentSchema = 22"),
            Seq("IntrinsicDisplace = 12", "IntrinsicDisplace = 11"),
            Seq("public bool StrictExpressions", "public int StrictExpressions"),
            Seq("UniqueEvent = 8", "UniqueEvent = 7")))
        {
            Throws("Astra.Mixin|reviewed API", () =>
            {
                CheckFreeze.Compare(expected, CheckFreeze.PublicApi(CheckFreeze.Rc3Api(doc.Replace(old, @new), BuildInfo.Version)));
            });
        }
    }

    internal static void TestNewMemberKindsAreCheckedBeforeRc3Comparison()
    {
        foreach (var name in Seq("plan", "audit"))
        {
            Value source = Root / $"docs/schemas/{name}.schema.json";
            Value schema = ParseJson(source.ReadBytes());
            Equal(CheckFreeze.Fingerprint(CheckFreeze.Rc3Schema(name, schema, BuildInfo.Version)),
                CheckFreeze.BASELINE["surface"]["schemas"][name]);
            schema["properties"]["Members"]["items"]["properties"]["Kind"]["enum"].ReverseItems();
            Throws("virtual member kinds", () =>
            {
                CheckFreeze.Rc3Schema(name, schema, BuildInfo.Version);
            });
        }
    }

    internal static void TestReviewedExtensionsAreRequired()
    {
        Value doc = (Root / "docs/PublicAPI.md").ReadText();
        foreach (var text in Seq("public string Pattern { get; }", "public ModifyExpressionValueAttribute(string method)"))
        {
            Throws("reviewed API", () =>
            {
                CheckFreeze.Rc3Api(doc.Replace(text, ""), BuildInfo.Version);
            });
        }
        Throws("ASA045", () =>
        {
            CheckFreeze.Rc3Diagnostics(Seq(), Map(("ASA045", Seq("AM340"))));
        });
    }

    internal static void TestOnlyTheHelpProseIsFreeToChange()
    {
        Value Command(Value option, Value prose)
        {
            Value HelpText(Value args)
            {
                if (args == Seq("--help"))
                {
                    return "  astra-mixin new plugin.id [options]";
                }
                return $"astra-mixin new plugin.id [options]\n  {option,-28} {prose}";
            }
            return CheckFreeze.CommandSurface(HelpText);
        }
        Value expected = Command("--at head|return|value|condition", "Template type");
        CheckFreeze.Compare(expected, Command("--at head|return|value|condition", "模板类型"));
        foreach (var option in Seq("--location head|return", "--at head|return", "--at"))
        {
            Throws("contract.new", () =>
            {
                CheckFreeze.Compare(expected, Command(option, "Template type"));
            });
        }
    }

    internal static void TestDiagnosticMappingAndEditorAction()
    {
        Value row = Map(("Code", "ASA043"), ("WeaverCodes", Seq("AM217", "AM218")), ("Advice", "Use ref"), ("EditorFix", "Add ref"));
        Value expected = CheckFreeze.Diagnostics(Seq(row));
        Equal(expected, CheckFreeze.Diagnostics(Seq(Merge(row, Map(("Advice", "改为 ref"), ("EditorFix", "补全 ref"))))));
        foreach (var change in Seq(Map(("Code", "ASA044")), Map(("WeaverCodes", Seq("AM217"))), Map(("EditorFix", Nil))))
        {
            NotEqual(expected, CheckFreeze.Diagnostics(Seq(Merge(row, change))));
        }
    }

    internal static void TestSchemaChecksContentNotKeyOrder()
    {
        Equal(CheckFreeze.Fingerprint(Map(("type", "object"), ("required", Seq("id")))),
            CheckFreeze.Fingerprint(Map(("required", Seq("id")), ("type", "object"))));
        NotEqual(CheckFreeze.Fingerprint(Map(("type", "object"), ("required", Seq("id")))),
            CheckFreeze.Fingerprint(Map(("type", "object"), ("required", Seq()))));
    }

    internal static void TestFieldRemovalAndVersionDrift()
    {
        Value current = CheckFreeze.BASELINE["surface"];
        foreach (var change in Seq(Map(("plan", 17)), Map(("contract", "1.0.0.0")), Map(("schemas", Map())), Map(("framework", "net10.0"))))
        {
            Throws("freeze", () =>
            {
                CheckFreeze.Compare(current, Merge(current, change));
            });
        }
    }

    internal static int Start(string[] argv)
    {
        TestApiDoesNotFollowAnEditedSnapshot();
        Log("PASS TestApiDoesNotFollowAnEditedSnapshot");
        TestNewMemberKindsAreCheckedBeforeRc3Comparison();
        Log("PASS TestNewMemberKindsAreCheckedBeforeRc3Comparison");
        TestReviewedExtensionsAreRequired();
        Log("PASS TestReviewedExtensionsAreRequired");
        TestOnlyTheHelpProseIsFreeToChange();
        Log("PASS TestOnlyTheHelpProseIsFreeToChange");
        TestDiagnosticMappingAndEditorAction();
        Log("PASS TestDiagnosticMappingAndEditorAction");
        TestSchemaChecksContentNotKeyOrder();
        Log("PASS TestSchemaChecksContentNotKeyOrder");
        TestFieldRemovalAndVersionDrift();
        Log("PASS TestFieldRemovalAndVersionDrift");
        return 0;
    }
}
