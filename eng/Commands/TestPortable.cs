namespace Astra.Build;

internal static class TestPortable
{
    internal const string Description = "Check release manifests, report integrity and cross-platform aggregation.";

    private static Value rows;

    internal static void SetUp()
    {
        rows = Collect(CheckPlatforms.RIDS.Select(rid => Map(
                    ("version", BuildInfo.Version), ("archiveSha256", Repeat("a", 64)),
                    ("schema", CheckFreeze.PlanSchema), ("rid", rid), ("runtime", "11.0.1"),
                    ("checks", CheckPortable.CHECKS), ("bindingsSha256", Repeat("b", 64)))));
    }

    internal static void TestOrderIsStable()
    {
        Equal(CheckPortable.Combine(rows.Slice(Nil, Nil, -1), Repeat("a", 64))["platforms"], rows);
    }

    internal static void TestMissingPlatform()
    {
        Throws("Missing", () =>
        {
            CheckPortable.Combine(rows.Slice(Nil, 1), Repeat("a", 64));
        });
    }

    internal static void TestDuplicatePlatform()
    {
        Throws("Duplicate", () =>
        {
            CheckPortable.Combine(Seq([rows[0], .. rows]), Repeat("a", 64));
        });
    }

    internal static void TestMismatches()
    {
        foreach (var (field, value) in Seq(
            Seq("rid", "unknown"), Seq("schema", (CheckFreeze.PlanSchema - 1)), Seq("version", "other"),
            Seq("archiveSha256", Repeat("c", 64)), Seq("runtime", "10.0.1"),
            Seq("checks", CheckPortable.CHECKS.Slice(Nil, -1)), Seq("bindingsSha256", Repeat("c", 64)),
            Seq("bindingsSha256", "")))
        {
            Throws("", () =>
            {
                CheckPortable.Combine(Seq([Merge(rows[0], Map((field, value))), .. rows.Slice(1, Nil)]), Repeat("a", 64));
            });
        }
    }

    internal static void TestUnanimousButWrongRc3Binding()
    {
        Value digest = CheckFreeze.BASELINE["archiveSha256"];
        Throws("frozen RC3", () =>
        {
            CheckPortable.Combine(Collect(rows.Select(row => Merge(row, Map(("archiveSha256", digest))))), digest);
        });
    }

    internal static void TestIncompleteOrMistypedRecord()
    {
        foreach (var row in Seq(
            Nil, Map(), Merge(rows[0], Map(("schema", Real(CheckFreeze.PlanSchema)))),
            Merge(rows[0], Map(("runtime", 11)))))
        {
            Throws("Malformed", () =>
            {
                CheckPortable.Combine(Seq([row, .. rows.Slice(1, Nil)]), Repeat("a", 64));
            });
        }
    }

    internal static void TestDuplicateJsonProperty()
    {
        using (var temp = new Workspace())
        {
            Value @file = FilePath(temp) / "report.json";
            @file.WriteText("{\"rid\":\"linux-x64\",\"rid\":\"win-x64\"}");
            Throws("Repeated JSON", () =>
            {
                CheckPortable.ReadReport(@file);
            });
        }
    }

    private static void TestReleaseManifest()
    {
        using var temp = new Workspace();
        Value work = temp;
        var release = CheckPortable.Current;
        Value path = work / (release.Prefix + ".zip");
        const string name = "samples/OpenRA/Play.cmd";
        const string text = "echo test\r\n";
        Value hash = Hash(text);
        void Create(string member, Value checksum, bool duplicate = false)
        {
            using var zip = new Archive(path, create: true);
            zip.WriteEntry($"{release.Prefix}/SHA256SUMS", $"{checksum}  {member}\n");
            zip.WriteEntry($"{release.Prefix}/{member}", text);
            if (duplicate) zip.WriteEntry($"{release.Prefix}/{member}", text);
        }

        Create(name, hash);
        Value target = CheckPortable.Extract(path, work / "valid", release);
        Equal((target / name).ReadBytes(), Val(text).Encode());
        path.Delete();

        Value rejected = work / "invalid";
        foreach (var member in new[] { "samples/./file", "../file", "/absolute", "a\\b", "a//b", "C:/file" })
        {
            Create(member, hash);
            Throws("Invalid manifest path", () => CheckPortable.Extract(path, rejected, release));
            path.Delete();
        }
        Create(name, Repeat("0", 64));
        Throws("Checksum mismatch", () => CheckPortable.Extract(path, rejected, release));
        path.Delete();
        Create(name, hash, duplicate: true);
        Throws("repeated file", () => CheckPortable.Extract(path, rejected, release));
        Require(!rejected.Exists(), "Invalid archive left output");
    }

    internal static int Start(string[] argv)
    {
        SetUp();
        TestReleaseManifest();
        Log("PASS TestReleaseManifest");
        TestOrderIsStable();
        Log("PASS TestOrderIsStable");
        SetUp();
        TestMissingPlatform();
        Log("PASS TestMissingPlatform");
        SetUp();
        TestDuplicatePlatform();
        Log("PASS TestDuplicatePlatform");
        SetUp();
        TestMismatches();
        Log("PASS TestMismatches");
        SetUp();
        TestUnanimousButWrongRc3Binding();
        Log("PASS TestUnanimousButWrongRc3Binding");
        SetUp();
        TestIncompleteOrMistypedRecord();
        Log("PASS TestIncompleteOrMistypedRecord");
        SetUp();
        TestDuplicateJsonProperty();
        Log("PASS TestDuplicateJsonProperty");
        return 0;
    }
}
