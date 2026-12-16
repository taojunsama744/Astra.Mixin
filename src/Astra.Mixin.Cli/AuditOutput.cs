using System.Net;
using System.Text;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Cli;

internal static class AuditOutput
{
    internal static void WriteSharedWrites(AuditFinding[] findings, TextWriter output)
    {
        // Equivalent ret instructions are alternative exits, not multiple applications.
        foreach (var group in findings.GroupBy(f => (f.Assembly, f.Target, f.Code)))
        {
            var first = group.First();
            if (first.Code == "AM187" && group.All(f => f.Participants.SequenceEqual(first.Participants)))
            {
                output.WriteLine($"[AM187] {SharedReturns.Describe(first)}");
                if (group.Count() > 1)
                    output.WriteLine("  相同顺序的其他返回点（分支择一） " +
                        string.Join(", ", group.Skip(1).Select(f => $"IL_{f.Offset:X4}")));
            }
            else foreach (var issue in group)
                output.WriteLine($"[{issue.Code}] {SharedReturns.Describe(issue)}");
        }
    }

    public static int Write(AuditReport report, bool json, string? html, TextWriter? output = null)
    {
        if (html != null)
        {
            var page = Render(report);
            using var file = new FileStream(html, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(file, new UTF8Encoding(false));
            writer.Write(page);
        }
        output ??= Console.Out;
        if (json) output.WriteLine(report.ToJson());
        else
        {
            string scope = report.ComparedToBaseline ? "baseline compared" : "no baseline comparison";
            output.WriteLine($"{report.Status} / {report.Host} / {report.HookCount} hooks / {report.Sites.Length} sites / {scope}");
            foreach (var f in report.Findings)
            {
                output.WriteLine($"[{f.Severity}] {Message(f)}");
                if (Location(f) is { Length: > 0 } where) output.WriteLine($"  {where}");
                foreach (var claim in f.Participants)
                    output.WriteLine($"  [{claim.Role}] {Describe(claim)}");
                if (f.Resolution != null) output.WriteLine($"  Fix: {f.Resolution}");
                if (f.Before != null) output.WriteLine($"  - {f.Before}");
                if (f.After != null) output.WriteLine($"  + {f.After}");
            }
            foreach (var impact in ConflictImpact.From(report))
            {
                output.WriteLine($"[Conflict owner] {impact.Owner.Id} {impact.Owner.Version} / {impact.Owner.Assembly}");
                foreach (var rule in impact.Rules) output.WriteLine($"  {ConflictImpact.Rule(rule)}");
                if (impact.Consumers.Length > 0)
                    output.WriteLine($"  Required by (direct or transitive): {impact.Summary}");
            }
            WriteEnvironment(report.Environment, output);
            WriteProfile(report.Profile, output);
            WriteRefmaps(report.Refmaps, output);
            WriteMembers(report.Members, report.Interfaces, output);
            WriteConstructors(report.Constructors, output);
            WriteMixinTargets(report.MixinTargets, output);
            WriteSelections(report.Selections, report.Groups, output);
            foreach (var site in report.Sites.Where(s => s.Chain.Length > 1))
            {
                output.WriteLine($"[{(site.Conflict ? "CONFLICT" : "shared")}] {site.Assembly} / {site.Target} IL_{site.Offset:X4}");
                foreach (var link in site.Chain)
                    output.WriteLine($"  {Label(link)} P={link.Priority} O={link.Order} {link.Mod} / {link.Id} / {link.Handler}");
            }
        }
        return report.Status switch { AuditStatus.Ready => 0, AuditStatus.Review => 3, _ => 2 };
    }

    private static IEnumerable<string> Requirements(PluginReport p)
    {
        foreach (var dep in p.Dependencies)
            yield return $"{(dep.Optional ? "optional" : "requires")} {dep.Id} [{dep.Min ?? "0.0.0"}, {dep.MaxExclusive ?? "∞"})";
        foreach (var id in p.Before) yield return "before " + id;
        foreach (var id in p.After) yield return "after " + id;
    }

    private static IEnumerable<string> Extensions(EnvironmentReport env)
    {
        static string Line(string role, ExtensionReport entry) =>
            $"[{role}] {entry.Id} · {entry.Provider} · revision={entry.Revision} · {entry.ModuleVersionId}" +
            (entry.Service == null ? "" : $" · service={entry.Service}");
        foreach (var item in env.Services) yield return Line("Service", item);
        foreach (var item in env.ConfigPlugins) yield return Line("Config", item);
        foreach (var item in env.ServicePoints) yield return Line("Point", item);
    }

    private static string Decision(TargetDecision row) =>
        $"{row.Candidate.Mod} / {row.Candidate.Id} → [{row.Candidate.TargetAssembly}]{row.Candidate.TargetType}" +
        $" · side={row.RequiredSide}" +
        (row.Votes.Length == 0 && !row.Apply ? " · side mismatch" : "");

    internal static void WriteEnvironment(EnvironmentReport env, TextWriter output)
    {
        output.WriteLine($"[Environment] side={env.Side} flags=[{string.Join(", ", env.Flags)}]");
        foreach (var line in Extensions(env)) output.WriteLine(line);
        foreach (var row in env.Decisions.Where(d => d.Votes.Length != 0 || d.RequiredSide != MixinSide.Any))
        {
            output.WriteLine($"[{(row.Apply ? "Apply" : "Skip")}] {Decision(row)}");
            foreach (var vote in row.Votes)
                output.WriteLine($"  {vote.Plugin} · {(vote.Apply ? "allow" : "skip")} · {vote.Reason}");
        }
    }

    internal static void WriteRefmaps(IEnumerable<RefmapReport> maps, TextWriter output)
    {
        foreach (var map in maps)
        {
            output.WriteLine($"[Refmap] {map.Mod} / {map.Environment} / SHA256={map.MappingSha256}");
            foreach (var e in map.Entries) output.WriteLine($"  {e.Kind} {e.Source} -> {e.Target}");
        }
    }

    internal static void WriteProfile(PluginProfile? profile, TextWriter output)
    {
        if (profile == null) return;
        output.WriteLine($"Features [{string.Join(", ", profile.Features)}]");
        output.WriteLine($"Load order [{string.Join(" -> ", profile.LoadOrder)}]");
        foreach (var p in profile.Plugins)
        {
            output.WriteLine($"  {p.Id} {p.Version} ({p.Assembly}.dll) {p.Name}");
            foreach (var constraint in Requirements(p)) output.WriteLine("    " + constraint);
            foreach (var m in p.Mixins)
                output.WriteLine($"    [{m.Status}] {m.Id}" + (m.Feature == null ? "" : $" feature={m.Feature}") +
                    (m.WhenPlugin == null ? "" : $" whenPlugin={m.WhenPlugin}"));
        }
    }

    private static string MemberDetails(MemberReport member)
    {
        if (member.Shadow is { } s)
            return $" · {s.Visibility} [{s.DeclaringAssembly}]{s.DeclaringType} · {s.Search} depth={s.Depth}" +
                (s.IsVirtual ? " · virtual" : "") + (s.Prefix == null ? "" : $" · prefix={s.Prefix}") +
                (s.Aliases.Length == 0 ? "" : $" · {s.PrimaryName} → [{string.Join(", ", s.Aliases)}]" +
                    (member.Name == s.PrimaryName ? "" : $" · alias={member.Name}"));
        if (member.Unique is { } u)
            return $" · Unique.{u.Conflict}" + (u.HostConflict ? " · host collision" : "") +
                (u.MixinConflict ? " · mixin collision" : "") + (u.Suffix == 0 ? "" : $" · suffix={u.Suffix}");
        return "";
    }

    internal static void WriteMembers(IEnumerable<MemberReport> members, IEnumerable<InterfaceReport> contracts, TextWriter output)
    {
        foreach (var c in contracts)
        {
            output.WriteLine($"[MixinInterface] {c.Id} / {c.TargetAssembly} / {c.TargetType} -> [{c.ContractAssembly}]{c.Contract}" +
                (c.Prefix == null ? "" : $" prefix={c.Prefix}"));
            foreach (var slot in c.Slots)
                output.WriteLine($"  {slot.Method} -> {slot.Implementation}");
        }
        foreach (var m in members)
            output.WriteLine($"[{m.Kind}] {m.Id} / {m.Source} -> {m.Shadow?.DeclaringAssembly ?? m.TargetAssembly} / {m.TargetMethod ?? (m.Shadow?.DeclaringType ?? m.TargetType) + "::" + m.Name}" +
                (m.IsStatic ? " static" : "") + (m.IsReadOnly ? " readonly" : "") + MemberDetails(m));
    }

    internal static void WriteConstructors(IEnumerable<ConstructorReport> constructors, TextWriter output)
    {
        foreach (var c in constructors)
        {
            output.WriteLine($"[{c.Kind}] {c.TargetAssembly} / {c.Method}" +
                (c.Calls == null ? "" : $" -> {c.Calls}") + (c.Synthesized ? " synthesized" : "") +
                (c.BeforeFieldInit ? " clears BeforeFieldInit" : ""));
            foreach (var item in c.Initializers)
                output.WriteLine($"  [Initializer] P={item.Priority} {item.Mod} / {item.Id} / {item.Field}");
        }
    }

    private static string Limit(int value) => value == int.MaxValue ? "*" : value.ToString();

    private static string DescribePoint(InjectionPointReport p) =>
        $"{p.Id} · {p.Provider} · rev {p.Revision} · {p.ModuleVersionId:N}" +
        (p.Argument == null ? "" : $" · arg={p.Argument}");

    internal static void WriteMixinTargets(IEnumerable<MixinTargetReport> targets, TextWriter output)
    {
        foreach (var m in targets)
            output.WriteLine($"[Mixin] {m.Mod} / {m.Id} / {m.MixinType} -> [{m.TargetAssembly}]{m.TargetType}");
    }

    internal static void WriteSelections(IEnumerable<SelectionReport> selections, IEnumerable<GroupReport> groups, TextWriter output)
    {
        foreach (var g in groups)
            output.WriteLine($"[Group] {g.Mod} / {g.Id} / {g.Name} {g.Matched}/{g.Total} bounds={g.Min}..{Limit(g.Max)} on [{g.TargetAssembly}]{g.TargetType}");
        foreach (var s in selections)
        {
            output.WriteLine($"[{(s.Selected == 0 ? "skipped" : "bound")}] {s.Id} / {s.Handler} -> {s.Selector} " +
                $"candidates={s.Candidates} selected={s.Selected} bounds={s.Require}..{Limit(s.Allow)}" +
                (s.Group == null ? "" : $" group={s.Group}") + (s.Ordinal < 0 ? "" : $" ordinal={s.Ordinal}") +
                (s.Expect < 0 ? "" : $" expect={s.Expect}") + (s.ExpectationMissed ? " [AM197]" : "") +
                (s.PointSpec == null ? "" : $" points={s.PointSpec}") +
                (s.PrimaryHandler == null ? "" : $" [Surrogate] primary={s.PrimaryHandler}") +
                (s.CustomPoint == null ? "" : $" point={DescribePoint(s.CustomPoint)}"));
            foreach (var slice in s.Slices) output.WriteLine($"  {slice}");
        }
    }

    private static string Label(SiteParticipant link) => link.Point +
        (link.GenericBinding is { } binding ? $" · Closed {binding.Definition} → {binding.Helper}" : "") +
        (link.CallbackId == null ? "" : $" id={link.CallbackId}" + (link.CancelOnSet ? " CancelOnSet" : "")) +
        (link.Assignment is { } call ? $" · call IL_{call.CallOffset:X4}" +
            (call.Through == null ? "" : $" → {call.Through}") +
            (call.LocalIndex is int assigned ? $" → V_{assigned}" : " · after call") : "") +
        (link.CustomPoint == null ? "" : $" · {link.CustomPoint.Id}") +
        (link.Operation == At.NewObject && link.Point != HookKind.NewObject ? " · NewObject" : "") +
        (link.Operation == At.Field ? $" · Field {link.Access}" : "") +
        (link.ArrayType == null ? "" : (link.Point is HookKind.ModifyArray or HookKind.Redirect ? $" · {link.Operation}" : "") +
            $" {link.ArrayType}" + (link.ArrayContext ? " (array, index, value)" : "")) +
        (link.Shift != null ? $" · {link.Shift}" : "") +
        (link.ArgumentIndex is int arg ? $" · arg {arg}" : "") +
        (link.LocalIndex is int slot ? $" · {link.LocalAccess} V_{slot}" + Rank(link.LocalTypeOrdinal) + Scope(link.LocalSymbol) : "") +
        (link.CaptureReceiver ? " · receiver" : "") + Bindings(link.CapturedLocals, link.ModifiedArguments, link.Shares);

    internal static string Scope(LocalName? symbol) => symbol == null ? "" :
        $" · {symbol.Name} [IL_{symbol.StartOffset:X4},IL_{symbol.EndOffset:X4})";

    internal static string Rank(int? rank) => rank switch
    {
        null => "",
        -1 => " · unique by type",
        _ => $" · TypeOrdinal={rank}"
    };

    internal static string Bindings(CapturedLocal[] captures, string[] arguments, SharedValue[]? shares) =>
        (arguments.Length == 0 ? "" : " · " + string.Join(", ", arguments.Select((type, i) => $"ref arg {i} {type}"))) +
        (captures.Length == 0 ? "" : " · " + string.Join(", ", captures.Select(c =>
            $"LocalCapture V_{c.Index} {(c.Writable ? "ref " : "")}{c.Type}" + Rank(c.TypeOrdinal) + Scope(c.Symbol)))) +
        (shares == null ? "" : " · " + string.Join(", ", shares.Select(s =>
            $"Share {s.Id} ({s.Namespace ?? "private"}) {s.Type}")));

    private static string Describe(ConflictParticipant p) =>
        p.Assembly + (p.Id == null ? "" : $" / {p.Id}") + $" / {p.Member}" +
        (p.Priority is int priority ? $" P={priority}" : "") + (p.Order is int order ? $" O={order}" : "");

    private static string Message(AuditFinding f) =>
        f.Message.StartsWith(f.Code + ":", StringComparison.Ordinal) ? f.Message : $"{f.Code} · {f.Message}";

    private static string Location(AuditFinding f) => string.Join(" / ",
        new[] { f.Assembly, f.Target, f.Offset is int offset ? $"IL_{offset:X4}" : null, f.Mod, f.Id, f.Handler }
            .Where(x => !string.IsNullOrEmpty(x)));

    private static string Title(AuditFinding f) => f.Code switch
    {
        "AM111" => "检查重复或空白的 Mixin ID",
        "AM120" => "核对宿主方法与重载签名",
        "AM131" => "注入点数量或序号不符合声明",
        "AM134" => "同一位置有多个 Redirect，请保留一个，其余改用 WrapOperation",
        "AM139" => "核对局部槽位或表达式的实际类型",
        "AM150" => "检查引用方的依赖目录，必要时用 --lib 指定路径",
        "AM151" => "核对所需 DLL 的实际程序集版本、区域性及公钥标记",
        "AM152" => "核对宿主与插件目录中的同名 DLL 及入口引用关系",
        "AM153" => "核对 DLL 文件名与内部程序集名",
        "AM160" => "无法读取基线计划",
        "AM161" => "基线与当前宿主名称不一致",
        "AM162" => "插件集合或文件内容变化",
        "AM163" => "处理器声明或目标变化",
        "AM164" => "注入位置或切片边界移动",
        "AM165" => "局部变量布局、读写或捕获所在方法变化",
        "AM166" => "注入点附近的指令变化",
        "AM167" => "目标方法体变化，请检查控制流与业务含义",
        "AM169" => "输入程序集变化",
        "AM170" => "检查成员声明、构造函数及宿主布局",
        "AM171" => "Shadow 没有精确匹配宿主成员",
        "AM172" => "只读字段禁止写入或取地址",
        "AM173" => "合并方法中存在无法迁移的引用或指令",
        "AM174" => "生成的私有成员名冲突",
        "AM175" => "实例处理器需要宿主实例",
        "AM176" => "成员映射或原始方法实现变化",
        "AM180" => "检查接口声明和宿主类型",
        "AM181" => "接口方法或属性访问器的实现不匹配",
        "AM182" => "接口已由宿主、基类或其他插件实现",
        "AM183" => "Overwrite 找不到签名匹配的普通方法",
        "AM184" => "同一方法只能有一个 Overwrite，不能同时注入回调",
        "AM185" => "宿主接口或分派方法变化",
        "AM186" => "替换方法通过别名再次调用自身，Shadow 无法保留原方法体",
        "AM187" => f.Severity == FindingSeverity.Error ? "严格模式禁止跨 Mod 改写同一返回值" : "共享返回值，按以下顺序传递",
        "AM188" => f.Severity == FindingSeverity.Error ? "严格模式禁止跨 Mod 修改同一表达式" : "多个 Mod 作用于同一表达式，请核对顺序",
        "AM190" => "构造器只允许不可取消的 Return 回调",
        "AM191" => "字段初始化表达式无法直接迁移，可提取为静态 Unique 工厂",
        "AM192" => "无法确定构造链或静态构造器",
        "AM193" => "构造链、原始构造方法或字段初始化发生变化",
        "AM194" => "检查 Require、Allow、Expect 和 Ordinal 的取值",
        "AM195" => "注入组名称为空、范围无效或同组声明不一致",
        "AM196" => "注入组的成功绑定数超出范围",
        "AM197" => "候选数量与 Expect 不同，仍符合硬性约束",
        "AM198" => "目标选择、候选数量或注入组发生变化",
        "AM199" => "请检查空白、重复或重叠的方法选择器",
        "AM210" => "检查 LocalCapture 的参数位置、传值方式与槽位编号",
        "AM211" => "当前构建中没有这个局部槽位",
        "AM212" => "局部变量的实际类型无法按声明捕获",
        "AM213" => "无法证明所有路径都在捕获前写入了该槽位",
        "AM214" => "请按原调用的参数顺序逐个声明 ref 参数",
        "AM215" => "仅可跳过 void 调用或字段写入。返回 bool，按原顺序声明接收者和全部操作参数",
        "AM216" => "选择实例调用或字段，首个输入和返回值均须与接收者类型一致",
        "AM217" => "Share 应为连续的 ref 参数，放在普通参数及局部捕获之后、回调之前",
        "AM218" => "同一目标方法内，共用同一 Share 标识的处理器需要完全相同的类型",
        "AM219" => "请检查同名的主处理器及 Surrogate 备用重载。主签名失配时只能有一个备用签名匹配",
        "AM283" => "需要与宿主 DLL 匹配的 Portable PDB 和唯一的变量作用域。可用 locals 核对名称或改用槽号",
        "AM220" => "整方法包装需要匹配的接收者、实参和末尾委托",
        "AM221" => "对象创建仅支持具体的非泛型引用类，没有现成的接收者",
        "AM222" => "请核对一维数组类型、读写方向和元素变换签名",
        "AM223" => "无法确认数组的静态类型，请检查来源或收窄切片",
        "AM240" => "检查配置格式、文件路径与清单版本",
        "AM241" => "检查插件标识、程序集名称与排序约束",
        "AM242" => "必需的插件未启用",
        "AM243" => "检查插件版本和依赖区间",
        "AM244" => "插件顺序出现循环，请检查依赖和先后约束",
        "AM245" => "程序集或 Mixin 声明与清单不符",
        "AM246" => "仍有程序集引用未启用的插件",
        "AM247" => "核对配置选项、功能开关和启用条件",
        "AM248" => "插件清单、启用条件或加载顺序变化",
        "AM250" => "检查注入点名称、重复注册和选择条件",
        "AM251" => "未注册所需的注入点",
        "AM252" => "注入点扩展在规划时出错",
        "AM253" => "注入点返回了重复或无效的位置",
        "AM254" => "注入点的实现、版本或参数变化",
        "AM255" => "无法加载指定的注入点扩展",
        "AM290" => "无法读取映射文件或格式无效",
        "AM291" => "映射环境或插件身份不匹配",
        "AM292" => "找不到映射目标类",
        "AM293" => "部署成员的名称、类型、签名或静态性已变化",
        "AM294" => "请指定完整的重载签名",
        "AM295" => "插件中的直接引用与映射不符",
        "AM296" => "名称映射发生变化，请复核",
        "AM320" => "宿主端或环境标记无效",
        "AM321" => "扩展标识或注册方式无效",
        "AM322" => "服务初始化失败",
        "AM323" => "配置插件执行失败",
        "AM324" => "无法加载指定扩展",
        "AM325" => "扩展释放资源失败",
        "AM326" => "环境参数或扩展清单有变，请复核",
        "AM327" => "目标选择或插件判断依据有变，请复核",
        _ => "预检诊断"
    };

    private static string E(string? value) => WebUtility.HtmlEncode(value ?? "");
    private static string Render(AuditReport report)
    {
        var b = new StringBuilder();
        int conflicts = report.Findings.Count(f => f.Severity == FindingSeverity.Error && f.Participants.Length > 1);
        int shared = report.Sites.Count(s => s.Chain.Length > 1);
        var status = report.Status switch
        {
            AuditStatus.Ready => "通过预检",
            AuditStatus.Review => "需要复核",
            _ => "已阻止"
        };
        b.Append($$"""
            <!doctype html>
            <html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <title>{{E(report.Host)}} · Astra Mixin 注入检查</title>
            <style>
            *{box-sizing:border-box}body{margin:0;background:#f3f6f8;color:#172a40;font:15px/1.6 system-ui,sans-serif}
            main,header>div{max-width:1060px;margin:auto;padding:26px 5%}header{background:#12293e;color:white}
            header small{color:#75ddd0;letter-spacing:2px}h1{font-size:clamp(24px,4vw,38px);margin:10px 0;overflow-wrap:anywhere}
            b{font-weight:650}h2{font-size:18px;margin:18px 0 8px}p{margin:5px 0;overflow-wrap:anywhere}
            .stats{display:flex;flex-wrap:wrap;gap:12px 28px;margin-top:15px;color:#c7dcea}.stats b{color:white;font-size:20px}
            article,details{background:white;border:1px solid #d9e2e9;border-radius:10px;margin:10px 0;overflow-wrap:anywhere}
            article{padding:14px 18px;border-left:4px solid #537d9b}summary{padding:14px;cursor:pointer}
            .tag,em{display:inline-block;padding:3px 9px;border-radius:5px;font-style:normal;font-size:13px;background:#def5ef;color:#076354}
            .Review{border-left-color:#c4820e}.Error{border-left:4px solid #bf4044}.Error .tag,.Blocked{background:#ffebeb;color:#972839}
            .Review .tag,em.Review{background:#fff2c9;color:#815007}.sub,footer{color:#51697f;font-size:13px}
            code{font:13px/1.6 ui-monospace,monospace;white-space:pre-wrap;overflow-wrap:anywhere}
            .delta{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(290px,100%),1fr));gap:8px;margin-top:10px}
            .delta div{background:#f2f6f9;padding:10px;border-radius:6px;min-width:0}.delta b{display:block;font-size:12px}
            ol{margin:0 16px 15px 36px;padding:0}li{padding:9px 0;border-top:1px solid #edf1f4}li::marker{color:#56738b}
            li code{display:block;color:#4b6172}footer{margin:24px 0}
            </style>
            <header><div><small>ASTRA MIXIN　 /　 注入检查</small>
            <h1>{{E(report.Host)}}</h1><em class="{{report.Status}}">{{status}}</em>　{{(report.ComparedToBaseline ? "已对照基线" : "未对照基线")}}
            <div class="stats"><span><b>{{report.HookCount}}</b> 个已解析处理器</span>
            <span><b>{{report.Sites.Length}}</b> 处原始指令</span><span><b>{{shared}}</b> 处共享</span>
            <span><b>{{conflicts}}</b> 项互斥冲突</span></div></div></header>
            <main><h2>检查结果</h2>
            """);
        if (report.Findings.Length == 0)
            b.Append("<p>未发现需要处理的问题。</p>");
        if (report.Status == AuditStatus.Review && report.ComparedToBaseline)
            b.Append("<p>保留原基线。核对下列变化并复测受影响的功能，用 <code>plan</code> 的 <code>--out candidate.json</code> 另存候选计划。</p>");
        foreach (var f in report.Findings.OrderByDescending(f => f.Severity))
        {
            b.Append($"<article class=\"{f.Severity}\"><span class=\"tag\">{E(f.Code)}</span> <b>{Title(f)}</b>");
            b.Append($"<p>{E(f.Message).Replace("\n", "<br>")}</p>");
            if (f.Code is "AM165" or "AM166" or "AM167" && f.Handler != null)
            {
                b.Append($"<p class=\"sub\">{E(Location(f with { Mod = null, Id = null, Handler = null }))}</p>");
                b.Append($"<p><b>当前绑定</b>　{E(f.Mod)} / {E(f.Id)}<br><code>{E(f.Handler)}</code></p>");
            }
            else b.Append($"<p class=\"sub\">{E(Location(f))}</p>");
            if (f.Participants.Length > 0)
            {
                b.Append(f.Code is "AM187" or "AM188" ? "<b>可能改值的处理器（按计划顺序）</b><ol>" : "<b>冲突参与方</b><ol>");
                foreach (var claim in f.Participants)
                    b.Append($"<li><b>{E(claim.Role)}</b><code>{E(Describe(claim))}</code></li>");
                b.Append("</ol>");
            }
            if (f.Resolution != null) b.Append($"<p><b>处理建议</b>　{E(f.Resolution)}</p>");
            if (f.Before != null || f.After != null)
                b.Append($"<div class=\"delta\"><div><b>基线</b><code>{E(f.Before ?? "—")}</code></div>" +
                    $"<div><b>当前</b><code>{E(f.After ?? "—")}</code></div></div>");
            b.Append("</article>");
        }
        bool firstOwner = true;
        foreach (var impact in ConflictImpact.From(report))
        {
            if (firstOwner)
            {
                b.Append("<h2>冲突涉及的插件</h2><p>先在配置副本中核对冲突规则。一个开关可能控制多条规则，修改后请重新审计。</p>" +
                    "<p class=\"sub\">下方列出当前直接或间接依赖该插件的启用项。只沿 requires 追踪，未计入可选集成、排序约束和 DLL 引用。</p>");
                firstOwner = false;
            }
            b.Append($"<article><b>{E(impact.Owner.Id)}　{E(impact.Owner.Version)}</b> · {E(impact.Owner.Assembly)}<ol>");
            foreach (var rule in impact.Rules) b.Append($"<li><code>{E(ConflictImpact.Rule(rule))}</code></li>");
            b.Append("</ol>");
            if (impact.Consumers.Length > 0)
                b.Append($"<p><b>依赖此插件的启用项</b>　{E(impact.Summary)}</p>");
            b.Append("</article>");
        }
        var env = report.Environment;
        b.Append($"<h2>规划环境</h2><p>宿主端 <b>{E(env.Side.ToString())}</b> · 标记 {E(string.Join(", ", env.Flags.DefaultIfEmpty("无")))}</p>");
        foreach (var line in Extensions(env)) b.Append($"<p><code>{E(line)}</code></p>");
        foreach (var row in env.Decisions.Where(d => d.Votes.Length != 0 || d.RequiredSide != MixinSide.Any))
        {
            b.Append($"<article><span class=\"tag\">{(row.Apply ? "选中" : "跳过")}</span> {E(Decision(row))}");
            foreach (var vote in row.Votes)
                b.Append($"<p><b>{E(vote.Plugin)}</b> · {(vote.Apply ? "允许" : "跳过")} · {E(vote.Reason)}</p>");
            b.Append("</article>");
        }
        foreach (var map in report.Refmaps)
        {
            b.Append($"<h2>Refmap　{E(map.Mod)} · {E(map.Environment)}</h2>");
            b.Append($"<p>映射摘要 <code>{E(map.MappingSha256)}</code></p>");
            b.Append($"<p>原插件 <code>{E(map.OriginalSha256)}</code><br>部署副本 <code>{E(map.OutputSha256)}</code></p>");
            b.Append("<table><thead><tr><th>类别</th><th>开发声明</th><th>部署声明</th></tr></thead><tbody>");
            foreach (var entry in map.Entries)
                b.Append($"<tr><td>{E(entry.Kind)}</td><td><code>{E(entry.Source)}</code></td><td><code>{E(entry.Target)}</code></td></tr>");
            b.Append("</tbody></table>");
        }
        if (report.Profile is { } profile)
        {
            b.Append($"<h2>插件配置</h2><p>已启用功能　{(profile.Features.Length == 0 ? "无" : E(string.Join("、", profile.Features)))}</p>");
            b.Append($"<p>加载顺序　{(profile.LoadOrder.Length == 0 ? "无" : E(string.Join(" → ", profile.LoadOrder)))}</p>");
            b.Append("<p class=\"sub\">同一处理阶段先比较 Priority 和 Order，平局时使用上面的顺序。</p>");
            foreach (var p in profile.Plugins)
            {
                b.Append($"<article><b>{E(p.Name)}</b>　{E(p.Version)}<p class=\"sub\">{E(p.Id)} · {E(p.Assembly)}.dll</p>");
                foreach (var constraint in Requirements(p)) b.Append($"<code>{E(constraint)}</code><br>");
                foreach (var m in p.Mixins)
                {
                    string state = m.Status switch
                    {
                        MixinStatus.Disabled => "插件已禁用",
                        MixinStatus.FeatureOff => "功能未开启",
                        MixinStatus.PluginAbsent => "所需插件未启用",
                        _ => "已启用"
                    };
                    b.Append($"<p><em class=\"{(m.Status == MixinStatus.Active ? "" : "Review")}\">{state}</em> {E(m.Id)}");
                    if (m.Feature != null) b.Append($"　功能 <code>{E(m.Feature)}</code>");
                    if (m.WhenPlugin != null) b.Append($"　联动 <code>{E(m.WhenPlugin)}</code>");
                    b.Append("</p>");
                }
                b.Append("</article>");
            }
        }
        if (report.MixinTargets.Length != 0)
        {
            b.Append("<h2>Mixin 目标类</h2>");
            foreach (var m in report.MixinTargets)
                b.Append($"<article><b>{E(m.Id)}</b> · {E(m.Mod)} / {E(m.MixinType)} → <code>[{E(m.TargetAssembly)}]{E(m.TargetType)}</code></article>");
        }
        if (report.Groups.Length != 0)
        {
            b.Append("<h2>注入组</h2><p class=\"sub\">每个成功绑定的处理器与目标方法组合计一次。每个 Mixin 的每个目标类分别检查。</p>");
            foreach (var g in report.Groups)
            {
                bool valid = g.Matched >= g.Min && g.Matched <= g.Max;
                b.Append($"<article class=\"{(valid ? "" : "Error")}\"><span class=\"tag\">已绑定 {g.Matched} / {g.Total}</span> " +
                    $"<b>{E(g.Name)}</b>　允许 {g.Min} 到 {Limit(g.Max)} 个" +
                    $"<p class=\"sub\">{E(g.Mod)} / {E(g.Id)} → [{E(g.TargetAssembly)}]{E(g.TargetType)}</p></article>");
            }
        }
        if (report.Selections.Length != 0)
        {
            int skipped = report.Selections.Count(s => s.Selected == 0);
            b.Append($"<h2>目标选择</h2><details{(report.Selections.Length <= 12 ? " open" : "")}><summary>" +
                $"共 {report.Selections.Length} 个候选目标，跳过 {skipped} 个</summary><ol>");
            foreach (var s in report.Selections)
            {
                string bindingStatus = s.Selected > 0 ? "已绑定" : s.Target == null ? "方法缺席" : "无匹配位置";
                b.Append($"<li><span class=\"tag\">{bindingStatus}</span> <b>{E(s.Selector)}</b>　候选 {s.Candidates} · 选中 {s.Selected}" +
                    $" · 允许 {s.Require} 到 {Limit(s.Allow)}" + (s.Expect < 0 ? "" : $" · 预期 {s.Expect}") +
                    (s.Ordinal < 0 ? "" : $" · 序号 {s.Ordinal}") + (s.Group == null ? "" : $" · 组 {E(s.Group)}") +
                    (s.PointSpec == null ? "" : $"<code>注入点　{E(s.PointSpec)}</code>") +
                    (s.PrimaryHandler == null ? "" : $"<code>已采用备用签名，主处理器　{E(s.PrimaryHandler)}</code>") +
                    string.Concat(s.Slices.Select(slice => $"<code>{E(slice.ToString())}</code>")) +
                    (s.CustomPoint == null ? "" : $"<code>自定义注入点　{E(DescribePoint(s.CustomPoint))}</code>") +
                    $"<code>{E(s.Mod)} / {E(s.Id)} / {E(s.Handler)} → {E(s.TargetAssembly)} / {E(s.Target ?? s.Selector)}</code></li>");
            }
            b.Append("</ol></details>");
        }
        if (report.Constructors.Length != 0)
        {
            b.Append("<h2>构造链与字段初始化</h2><p class=\"sub\">字段按下方顺序写入。委托给其他重载的构造器不重复写入。回调在选定构造器正常返回时执行。</p>");
            foreach (var c in report.Constructors)
            {
                var label = c.Kind switch
                {
                    ConstructorKind.Root => "直接调用基类",
                    ConstructorKind.Delegating => "委托给其他重载",
                    _ => c.Synthesized ? "新建静态构造器" : "现有静态构造器"
                };
                b.Append($"<details open><summary><span class=\"tag\">{label}</span> <b>{E(c.TargetAssembly)}</b>　<code>{E(c.Method)}</code>");
                if (c.Calls != null) b.Append($"<br><code class=\"sub\">→ {E(c.Calls)}</code>");
                if (c.BeforeFieldInit) b.Append("<br>移除 BeforeFieldInit，首次主动使用类型时触发初始化。");
                b.Append("</summary><ol>");
                foreach (var item in c.Initializers)
                    b.Append($"<li><b>{E(item.Id)}</b> · {E(item.Mod)}　优先级 {item.Priority}<code>{E(item.Field)}</code></li>");
                b.Append("</ol></details>");
            }
        }
        if (report.Interfaces.Length != 0)
        {
            b.Append("<h2>宿主接口</h2>");
            foreach (var c in report.Interfaces)
            {
                b.Append($"<details open><summary><b>{E(c.TargetType)}</b> → [{E(c.ContractAssembly)}]{E(c.Contract)}" + (c.Prefix == null ? "" : $" · prefix={E(c.Prefix)}") +
                    $"<br><span class=\"sub\">{E(c.Mod)} / {E(c.Id)} · {E(c.TargetAssembly)}</span></summary><ol>");
                foreach (var slot in c.Slots)
                    b.Append($"<li><code>{E(slot.Method)} → {E(slot.Implementation)}</code></li>");
                b.Append("</ol></details>");
            }
        }
        if (report.Members.Length != 0)
        {
            b.Append("<h2>成员映射</h2>");
            foreach (var group in report.Members.GroupBy(m => (m.Mod, m.Id, m.TargetAssembly, m.TargetType)))
            {
                var g = group.Key;
                b.Append($"<details open><summary><b>{E(g.Id)}</b> · {E(g.Mod)} → {E(g.TargetAssembly)} / {E(g.TargetType)}</summary><ol>");
                foreach (var m in group)
                    b.Append($"<li><span class=\"tag\">{m.Kind}</span> {(m.IsStatic ? "静态" : "实例")}{(m.IsReadOnly ? " · 只读" : "")}" +
                        $"<code>{E(m.Source)} → {E(m.TargetMethod ?? m.Name)}{E(MemberDetails(m))}</code></li>");
                b.Append("</ol></details>");
            }
        }
        if (report.Sites.Length != 0)
            b.Append("<h2>按原始指令查看</h2><p class=\"sub\">展开查看声明顺序。WrapMethod 包围整个方法，每次调用下一层都会重新执行内层逻辑。包装器从外向内进入，返回时顺序相反。共享位置不一定冲突。</p>");
        foreach (var site in report.Sites.OrderByDescending(s => s.Conflict).ThenByDescending(s => s.Chain.Length > 1))
        {
            var label = site.Conflict ? "冲突" : site.Chain.Length > 1 ? "共享" : "单独";
            var open = site.Conflict || (site.Chain.Length > 1 && report.Sites.Length <= 12 && site.Chain.Length <= 12);
            b.Append($"<details class=\"{(site.Conflict ? "Error" : "")}\"{(open ? " open" : "")}><summary>" +
                $"<span class=\"tag\">{label} · {site.Chain.Length}</span> <b>{E(site.Assembly)}</b>　" +
                $"<code>IL_{site.Offset:X4}　{E(site.Target)}</code><br><code class=\"sub\">{E(site.Instruction)}</code></summary><ol>");
            foreach (var link in site.Chain)
                b.Append($"<li><b>{E(link.Id)}</b> · {E(Label(link))} <span class=\"sub\">优先级 {link.Priority}　顺序 {link.Order}</span>" +
                    $"<code>{E(link.Mod)} / {E(link.Handler)}</code></li>");
            b.Append("</ol></details>");
        }
        if (report.Status == AuditStatus.Blocked)
            b.Append("<p>检查已被阻止。列表仅包含成功解析的位置，请修正错误后重新检查。</p>");
        return b.Append("<footer>Astra Mixin · 检查不启动宿主或调用注入处理器。显式注册的注入点扩展会在检查时运行。</footer></main></html>").ToString();
    }
}
