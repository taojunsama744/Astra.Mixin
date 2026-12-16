namespace Astra.Build;

internal static partial class CheckOpenraClient
{
    internal const string Description = "Run a trusted Windows OpenRA kit in real, visible, self-closing single-player windows.";

    internal static Value Digest(Value @file)
    {
        return Hash(@file.ReadBytes());
    }

    internal static Value InspectRun(Value log, Value image, Value price)
    {
        Value lines = log.Lines();
        Value renderer = lines.FirstOrDefault(line => line.StartsWith("OpenGL renderer: "));
        Require((renderer.HasValue && log.Has("Game started.") && lines.Has("ASTRA_CLIENT_OK") &&
                !log.Has("ASTRA_CLIENT_FAILED")),
            log.Slice(-1500, Nil));
        Value rows = Collect(lines.Where(line => line.StartsWith("ASTRA_CLIENT ")).Select(line => ParseJson(line.RemovePrefix("ASTRA_CLIENT "))));
        Require(Collect(rows.Select(r => r["tick"])) == Seq(1, 65, 150, 260, 375, 400), rows);
        Require(
            rows.All(r => (r["uid"] == "7e767f4aef4530b9a79842a240db60a6bd8d9e6c" && !r["ended"].HasValue &&
                    r["player"] == rows[0]["player"] &&
                    (r["cash"] + r["spent"]) == 5000)),
            rows);
        Require(Pairs(rows, rows.Slice(1, Nil)).All(pair0 => pair0[0]["frame"] < pair0[1]["frame"]), "Renderer did not advance");
        Require((rows[0]["cash"] == 5000 && rows[0]["actors"].Has("mcv") && rows[1]["actors"].Has("fact") &&
                rows[1]["spent"] == 0),
            rows);

        // Price affects build time. Observe settlement instead of assuming tick 260.
        Value payments = Collect(lines.Where(line => line.StartsWith("ASTRA_RECEIPT ")).Select(line => ParseJson(line.RemovePrefix("ASTRA_RECEIPT "))));
        Require((payments.Length == 1 && 65 < payments[0]["tick"] && payments[0]["tick"] <= 375), payments);
        var (receipt, end) = Seq(payments[0], rows[-1]);
        Require((AllEqual(receipt["spent"], receipt["plantPaid"], end["plantPaid"], price) &&
                receipt["cash"] == (5000 - price) &&
                end["spent"] >= price),
            rows);
        Require(rows.Slice(-2, Nil).All(r => Distinct(Seq("fact", "powr")) <= Distinct(r["actors"])), "Placement failed");
        Value png = image.ReadBytes();
        Value visible = MapPixels(png);
        return Map(
            ("renderer", renderer), ("snapshots", rows), ("firstCost", price), ("receiptTick", receipt["tick"]),
            ("afterPayment", receipt["cash"]), ("laterSpending", (end["spent"] - price)), ("imageSha256", Digest(image)),
            ("resolution", Dimensions(png)), ("litMapPixels", visible));
    }

    internal static Value Check(Value kit, Value customPrice, Value prices = default)
    {
        if (prices.IsNull) prices = false;
        Value profile = kit / "ClientSupport";
        Value game = kit / "Game";
        Require((OsName == "nt" && (kit / "Client.cmd").IsFile() && (game / "RedAlert.dll").IsFile() &&
                (profile / "Content/ra/v2/conquer.mix").IsFile()),
            "Use a prepared Windows kit with Game and ClientSupport.");
        if (!customPrice.IsNull)
        {
            Require((kit / "MyPlant/Mod.csproj").IsFile(), "Generate and edit MyPlant first.");
        }
        Value inputs = FromPairs(game.Recursive("*").Where(p => p.IsFile()).Select(p => Seq(p, Digest(p))));
        Value modes = Seq(Seq("original", Seq("--original"), 300), Seq("half", Seq(), 150));
        Value steps = Map(
            ("original", Seq(300, 300, 300, 300)), ("half", Seq(300, 300, 150, 150)), ("fee", Seq(300, 300, 300, 360)),
            ("stack", Seq(300, 300, 150, 210)), ("feeFirst", Seq(300, 360, 180, 180)),
            ("restored", Seq(300, 300, 300, 300)));
        if (prices.HasValue)
        {
            modes.Extend(Seq(Seq("fee", Seq("--fee"), 360), Seq("stack", Seq("--stack"), 210), Seq("feeFirst", Seq("--fee-first"), 180)));
        }
        if (!customPrice.IsNull)
        {
            modes.Add(Seq("custom", Seq("--custom"), customPrice));
        }
        modes.Add(Seq("restored", Seq("--original"), 300));
        Value cases = Map();
        foreach (var (@case, flags, expected) in modes)
        {
            Log($"Starting {@case}. Let the window finish automatically.");
            Value logs = Distinct(profile.Glob("client-*.log"));
            Value captures = Distinct((profile / "Screenshots").Recursive("*.png"));
            Value result = Execute(
                Seq([Variables()["COMSPEC"], "/d", "/c", "Client.cmd", .. flags, "--no-pause"]), cwd: kit,
                env: Merge(Variables(), Map(("OPENRA_DIR", AsText(game)))));
            Require(result["returncode"] == 0, (result["stdout"].Slice(-1600, Nil) + result["stderr"].Slice(-600, Nil)));
            Value newLogs = (Distinct(profile.Glob("client-*.log")) - logs);
            Value images = (Distinct((profile / "Screenshots").Recursive("*.png")) - captures);
            Require(AllEqual(newLogs.Length, images.Length, 1), "Expected one new game log and screenshot");
            var (log, image) = Seq(newLogs.Pop(), images.Pop());
            Value text = log.ReadText();
            Value run = InspectRun(text, image, expected);
            if ((prices.HasValue && steps.Has(@case)))
            {
                Value traces = Collect(text.Lines().Where(line => line.StartsWith("ASTRA_PRICE ")).Select(line => ParseJson(line.RemovePrefix("ASTRA_PRICE "))));
                Require(traces.HasValue, "Missing the production order price trace");
                Value fields = Seq("original", "afterEarly", "afterDiscount", "final");
                Require(traces.All(trace => Collect(fields.Select(f => trace[f])) == steps[@case]), traces);
                run.Set("orderPriceTrace", traces[0]);
                run.Set("priceQueries", traces.Length);
                Require(run["firstCost"] == traces[0]["final"], "Order and payment disagree");
            }
            Require((profile / "Logs/server.log").ReadText().Has("127.0.0.1"), "Missing loopback session");
            run.Update(Map(
                    ("screenshot", image.RelativeTo(kit).Posix()), ("log", log.RelativeTo(kit).Posix()),
                    ("logSha256", Digest(log)), ("loopback", true), ("exitCode", result["returncode"])));
            cases.Set(@case, run);
            Log($"PASS {@case} cost {expected}, balance {run["afterPayment"]}, later spending {run["laterSpending"]}");
        }
        Require(inputs.Items().All(pair0 => Digest(pair0[0]) == pair0[1]), "Original game file changed");
        return Map(("originalFilesChecked", inputs.Length), ("cases", cases));
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--kit", required: true);
        parser.Add("--custom-price", help: "also run MyPlant and expect this completed order cost", integer: true);
        parser.Add("--prices", help: "check surcharge, both orders, live price trace and payment", flag: true);
        parser.Add("--report", required: true);
        Value opts = parser.Parse(argv);
        if (opts["report"].Exists())
        {
            throw new ArgumentException("Choose a new report path.");
        }
        Value data = Check(opts["kit"].Resolve(), opts["custom_price"], opts["prices"]);
        using (var stream = new NewFile(opts["report"]))
        {
            stream.Write((Json(data, pretty: true, unicode: true) + "\n"));
        }
        return 0;
    }
}
