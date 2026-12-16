namespace Astra.Build;

internal static class CheckFreeze
{
    internal const string Description = "Compare the 1.0 contract against its reviewed RC3 baseline. Never rewrite the baseline.";

    internal static readonly Value BASELINE = LoadBaseline();

    private static Value LoadBaseline()
    {
        using var stream = typeof(CheckFreeze).Assembly.GetManifestResourceStream("frozen-1.0.json");
        using var reader = new StreamReader(stream ?? throw Failure("Missing frozen RC3 contract"));
        return ParseJson(reader.ReadToEnd());
    }
    internal static readonly Value SCHEMAS = Seq("profile", "manifest", "mapping", "refmap", "resolve", "plan", "audit");
    internal static readonly Value CONTRACTS = Map(("1.0.0", BASELINE["surface"]["contract"]),
        ("1.1.0", "1.1.0.0"), ("1.2.0", "1.2.0.0"), ("1.3.0", "1.3.0.0"), ("1.4.0", "1.4.0.0"), ("1.5.0", "1.5.0.0"), ("1.6.0", "1.6.0.0"), ("1.7.0", "1.7.0.0"));
    internal static readonly Value PlanSchema = 21;
    private static Value SchemaFor(Value line) => line >= "1.7.0" ? PlanSchema : line >= "1.5.0" ? 20 : line >= "1.2.0" ? 19 : 18;
    internal static readonly Value OPTIONS = Map(("targets", "--expressions Type::Method"), ("new", "--expression PATTERN"));
    internal static readonly Value EXPRESSION_DIAGNOSTICS = Map(("ASA045", Seq("AM340")));
    private static readonly Value MemberDiagnostics = Merge(EXPRESSION_DIAGNOSTICS, Map(("ASA046", Seq("AM341")), ("ASA047", Seq("AM342"))));
    internal static readonly Value COMPILER_ADDITIONS = Merge(MemberDiagnostics,
        Map(("ASA048", Seq("AM343")), ("ASA049", Seq("AM344")), ("ASA050", Seq("AM345"))));
    private static Value WeaverCodes(Value compiler, Value line)
    {
        var codes = FromPairs(compiler.Values().SelectMany(row => row.Select(code => Seq(code, Seq()))));
        return line >= "1.5.0" ? Merge(codes, Map(("AM188", Seq()))) : codes;
    }
    internal static readonly Value WEAVER_ADDITIONS = WeaverCodes(COMPILER_ADDITIONS, "1.7.0");

    internal static Value ReleaseLine(Value version)
    {
        Value line = version.Split("-")[0];
        if ((!CONTRACTS.Has(line) || !Truthy(FullMatch("\\d+\\.\\d+\\.\\d+(?:-[\\w.-]+)?", version))))
        {
            throw Failure($"Unreviewed release line: {version}");
        }
        return line;
    }

    internal static Value Rc3Api(Value document, Value version)
    {
        Value line = ReleaseLine(version);
        if (line == "1.0.0")
        {
            return document;
        }
        if (line >= "1.7.0")
        {
            document = Reviewed(document, "    public const int CurrentSchema = 21\n", "    public const int CurrentSchema = 20\n");
            foreach (var addition in Seq(
                """
                [AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
                public sealed class Astra.Mixin.IntrinsicAttribute : System.Attribute
                    public IntrinsicAttribute(string? name = null)
                    public bool Displace { get; init; }
                    public string? Name { get; }


                """,
                """
                [AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
                public sealed class Astra.Mixin.VirtualOverrideAttribute : System.Attribute
                    public VirtualOverrideAttribute(string? name = null)
                    public string? Name { get; }


                """,
                "    NestedType = 9\n", "    VirtualOverride = 10\n",
                "    Intrinsic = 11\n", "    IntrinsicDisplace = 12\n"))
                document = Reviewed(document, addition);
        }
        if (line >= "1.6.0")
        {
            foreach (var anchor in Seq("    public System.Type[] Targets { get; }\n",
                "    public OptionalMixinAttribute(string assembly, string typeName)\n"))
                document = Reviewed(document, anchor + "    public bool AutoMerge { get; init; }\n", anchor);
        }
        if (line >= "1.5.0")
        {
            document = Reviewed(document, "    public const int CurrentSchema = 20\n", "    public const int CurrentSchema = 19\n");
            document = Reviewed(document, "    public bool StrictExpressions { get; init; }\n");
            document = Reviewed(document, """
                public sealed class Astra.Mixin.WrapOperationAttribute : Astra.Mixin.CallSiteAttribute
                    public Astra.Mixin.ArrayAccess? ArrayAccess { get; }
                    public Astra.Mixin.FieldAccess? FieldAccess { get; }
                    public WrapOperationAttribute(string method)
                    public WrapOperationAttribute(string method, System.Type arrayType, Astra.Mixin.ArrayAccess access)
                    public WrapOperationAttribute(string method, System.Type owner, string callee)
                    public WrapOperationAttribute(string method, System.Type owner, string field, Astra.Mixin.FieldAccess access)
                """, """
                public sealed class Astra.Mixin.WrapOperationAttribute : Astra.Mixin.CallSiteAttribute
                    public WrapOperationAttribute(string method, System.Type owner, string callee)
                """);
        }
        if (line >= "1.3.0")
        {
            document = Reviewed(document, """
                [AttributeUsage(Method, AllowMultiple=True, Inherited=False)]
                public sealed class Astra.Mixin.DefinitionAttribute : System.Attribute
                    public DefinitionAttribute(string id)
                    public System.Type? Type { get; init; }
                    public System.Type[]? ParameterTypes { get; init; }
                    public int Argument { get; init; }
                    public int Local { get; init; }
                    public string Id { get; }
                    public string? Field { get; init; }
                    public string? Method { get; init; }


                """);
        }
        if (line >= "1.2.0")
        {
            Value replacements = Seq(
                Seq(
                """
                [AttributeUsage(Method, Property, Field, Event, AllowMultiple=False, Inherited=False)]
                public sealed class Astra.Mixin.UniqueAttribute
                """,
                """
                [AttributeUsage(Method, Field, AllowMultiple=False, Inherited=False)]
                public sealed class Astra.Mixin.UniqueAttribute
                """),
                Seq("    UniqueProperty = 7\n", ""), Seq("    UniqueEvent = 8\n", ""),
                Seq("    public const int CurrentSchema = 19\n", "    public const int CurrentSchema = 18\n"));
            foreach (var (addition, original) in replacements)
            {
                document = Reviewed(document, addition, original);
            }
        }
        foreach (var addition in Seq(
            """
            [AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
            public sealed class Astra.Mixin.ExpressionAttribute : System.Attribute
                public ExpressionAttribute(string pattern)
                public string Pattern { get; }


            """,
            "    public ModifyExpressionValueAttribute(string method)\n"))
        {
            document = Reviewed(document, addition);
        }
        return document;
    }

    private static Value Reviewed(Value document, Value addition, Value original = default)
    {
        if (document.Occurrences(addition) != 1)
            throw Failure($"Missing or repeated reviewed API: {addition.Trim()}");
        return document.Replace(addition, original.IsNull ? "" : original);
    }

    internal static Value Rc3Schema(Value name, Value schema, Value version)
    {
        if ((ReleaseLine(version) < "1.2.0" || !Seq("plan", "audit").Has(name)))
        {
            return schema;
        }
        Value original = Clone(schema);
        Value properties = original["properties"];
        Value kinds = properties["Members"]["items"]["properties"]["Kind"]["enum"];
        if (ReleaseLine(version) >= "1.7.0")
        {
            if (kinds.Slice(-4, Nil) != Seq("NestedType", "VirtualOverride", "Intrinsic", "IntrinsicDisplace"))
                throw Failure("Expected the reviewed nested and virtual member kinds");
            kinds.RemoveLast(4);
        }
        if (kinds.Slice(-2, Nil) != Seq("UniqueProperty", "UniqueEvent"))
        {
            throw Failure("Expected the reviewed property and event kinds");
        }
        kinds.RemoveLast(2);
        if (name == "plan")
        {
            if (properties["SchemaVersion"]["const"] != SchemaFor(ReleaseLine(version)))
            {
                throw Failure("Unexpected schema version for member plans");
            }
            properties["SchemaVersion"].Set("const", 18);
        }
        return original;
    }

    internal static Value Rc3Diagnostics(Value rows, Value additions)
    {
        foreach (var (code, expected) in additions.Items())
        {
            Value found = Collect(rows.Where(r => r["Code"] == code));
            if ((found.Length != 1 || found[0]["WeaverCodes"] != expected || Truthy(found[0]["EditorFix"])))
            {
                throw Failure($"Changed additional diagnostic: {code}");
            }
        }
        return Collect(rows.Where(r => !additions.Has(r["Code"])));
    }

    internal static Value Fingerprint(Value value)
    {
        return Hash(Json(value, sorted: true, compact: true).Encode());
    }

    internal static Value PublicApi(Value document)
    {
        // Ignore the prose, release label and platform line endings. Preserve each signature verbatim.
        Value sections = Matches(
            "^## (Astra\\.Mixin\\S*)\\n\\n```text\\n(.*?)^```$", document.Replace("\r\n", "\n"),
            flags: RegexOptions.Multiline | RegexOptions.Singleline);
        if ((sections.Length != 3 || Merge(sections).Length != 3))
        {
            throw Failure("Expected three distinct PublicAPI.md sections");
        }
        return FromPairs(sections.Select(pair0 => Seq(pair0[0], Fingerprint(pair0[1].TrimEnd()))));
    }

    internal static Value Diagnostics(Value rows)
    {
        // Prose can improve between releases. Codes, reverse lookups and available fixes are public.
        return Fingerprint(Ordered(Collect(rows.Select(r => Seq(r["Code"], Ordered(r["WeaverCodes"]), r["EditorFix"].HasValue)))));
    }

    internal static Value CommandSurface(Func<Value, Value> call, Value additions = default)
    {
        Value names = Matches("^  astra-mixin (\\S+)", call(Seq("--help")), flags: RegexOptions.Multiline);
        Value result = Map();
        foreach (var name in names)
        {
            Value helpText = call(Seq(name, "--help"));
            Value usage = Collect(helpText.Lines().Where(line => line.StartsWith("astra-mixin ")));

            // Option labels use a single space before a value and padding before the description.
            Value options = Matches("^  (--[\\w-]+(?: \\S+)?)", helpText, flags: RegexOptions.Multiline);
            if ((additions.HasValue && additions.Has(name)))
            {
                Value extra = additions[name];
                if (options.Occurrences(extra) != 1)
                {
                    throw Failure($"Missing or repeated option: {name} {extra}");
                }
                options.Remove(extra);
            }
            result.Set(name, Fingerprint(Seq(usage, Ordered(options))));
        }
        return result;
    }

    internal static Value Measure(Value root, Value cli, Value env = default)
    {
        Value Call(Value args)
        {
            return Execute(Seq(["dotnet", cli, .. args]), cwd: root, env: env, timeout: 120, check: true)["stdout"].Trim();
        }

        Value info = ParseJson(Call(Seq("--version", "--json")));
        Value props = ReadXml(root / "Directory.Build.props");
        Value line = ReleaseLine(info["Version"]);
        if (info["Version"] != props.FindText("PropertyGroup/Version"))
        {
            throw Failure("CLI version differs from build metadata");
        }
        if ((info["ContractVersion"] != props.FindText("PropertyGroup/AstraContractVersion") ||
            info["ContractVersion"] != CONTRACTS[line]))
        {
            throw Failure("ContractVersion differs from the selected package");
        }
        Value schemas = Map();
        foreach (var name in SCHEMAS)
        {
            Value schema = ParseJson(Call(Seq("schema", name)));
            if (schema != ParseJson((root / "docs/schemas" / (name + ".schema.json")).ReadBytes()))
            {
                throw Failure($"CLI and documented {name} schema disagree");
            }
            schemas.Set(name, Fingerprint(Rc3Schema(name, schema, line)));
        }
        Value compiler = ParseJson(Call(Seq("explain", "--json")));
        Value weaver = ParseJson(Call(Seq("explain", "--weaver", "--json")));
        if (line != "1.0.0")
        {
            var additions = line == "1.1.0" ? EXPRESSION_DIAGNOSTICS : line < "1.7.0" ? MemberDiagnostics : COMPILER_ADDITIONS;
            compiler = Rc3Diagnostics(compiler, additions);
            weaver = Rc3Diagnostics(weaver, WeaverCodes(additions, line));
        }
        Value options = line == "1.0.0" ? Nil : OPTIONS;
        if (line >= "1.5.0")
            options = Merge(options, FromPairs(Seq("plan", "run", "audit", "weave").Select(command => Seq(command, "--strict-expressions"))));
        return Map(
            ("framework", props.FindText("PropertyGroup/TargetFramework")), ("contract", info["ContractVersion"]),
            ("plan", info["PlanSchema"]),
            ("publicApi", PublicApi(Rc3Api((root / "docs/PublicAPI.md").ReadText(), line))), ("schemas", schemas),
            ("commands", CommandSurface(Call, options)),
            ("buildDiagnostics", Diagnostics(compiler)), ("weaverDiagnostics", Diagnostics(weaver)));
    }

    internal static Value Verify(Value root, Value cli, Value env = default)
    {
        Value line = ReleaseLine(ReadXml(root / "Directory.Build.props").FindText("PropertyGroup/Version"));
        Value expected = Merge(BASELINE["surface"], Map(("contract", CONTRACTS[line]), ("plan", SchemaFor(line))));
        Value current = Measure(root, cli, env);
        Compare(expected, current);
        Log($"PASS 1.0 freeze + reviewed {line} surface: 3 API snapshots, 7 JSON schemas, CLI commands and diagnostic mappings");
        return Fingerprint(current);
    }

    internal static void Compare(Value expected, Value actual, Value path = default)
    {
        if (path.IsNull) path = "contract";
        if ((expected.IsMap && actual.IsMap))
        {
            if (expected.Keys() != actual.Keys())
            {
                throw Failure($"1.0 freeze: keys changed under {path}: {Ordered((expected.Keys() ^ actual.Keys()))}");
            }
            foreach (var (key, value) in expected.Items())
            {
                Compare(value, actual[key], $"{path}.{key}");
            }
        }
        else
        {
            if (expected != actual)
            {
                throw Failure($"1.0 freeze: {path} changed. Compare with RC3 before accepting a new contract.");
            }
        }
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", help: "use the CLI from an extracted distribution", flag: true);
        Value args = parser.Parse(argv);
        Value @base = Root;
        Value tool = @base / (args["bundle"].HasValue ? "cli" : "src/Astra.Mixin.Cli/bin/Release/net11.0");
        Verify(@base, tool / "Astra.Mixin.Cli.dll");
        return 0;
    }
}
