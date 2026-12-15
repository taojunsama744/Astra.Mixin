using System.Text.Json;
using Astra.Mixin.Weaver;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Cli;

internal sealed record GameCall(int Number, string Owner, string Member, string[] Arguments, int AtOrdinal,
    int Offset, string[] Scopes, string Signature, string? Literal)
{
    internal int SignatureCount { get; init; }
    internal bool UniqueLiteral { get; init; }
    internal bool HasReceiver { get; init; }
    internal bool ReturnsVoid { get; init; }
}

internal static partial class GameTargets
{
    // A displayed number is only a choice in this build. Bind the mod by owner, member,
    // overload and occurrence, never by the displayed number or a raw IL offset.
    private static GameCall[] Calls(MethodDefinition method, bool readStrings = false)
    {
        var calls = new List<GameCall>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var literals = new Dictionary<(string, string), int>();
        Planner.StackSources? sources = null;
        foreach (var i in method.Body.Instructions)
        {
            if (i.OpCode.Code is not (Code.Call or Code.Callvirt) || i.Operand is not MethodReference callee ||
                callee is GenericInstanceMethod || callee.HasGenericParameters || !Identifier(callee.Name) ||
                callee.DeclaringType is TypeSpecification || callee.DeclaringType.IsValueType ||
                callee.CallingConvention != MethodCallingConvention.Default ||
                !Planner.SafeType(callee.ReturnType) || callee.Parameters.Any(p => !Planner.SafeType(p.ParameterType)))
                continue;
            var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (TypeName(callee.DeclaringType, scopes) is not { } owner) continue;
            var args = callee.Parameters.Select(p => TypeName(p.ParameterType, scopes)).ToArray();
            if (args.Contains(null)) continue;
            string key = $"{owner}::{callee.Name}({string.Join(",", args)})";
            int ordinal = counts.GetValueOrDefault(key);
            counts[key] = ordinal + 1;
            string? literal = null;
            if (readStrings && args.Count(a => a == "string") == 1)
            {
                sources ??= new(method);
                literal = sources.StringArgument(i, Array.IndexOf(args, "string"));
                if (literal != null) literals[(key, literal)] = literals.GetValueOrDefault((key, literal)) + 1;
            }
            // Even a skipped instruction contributes to its overload's original IL ordinal.
            if (i.Previous?.OpCode.OpCodeType == OpCodeType.Prefix || !Planner.CanLeave(method, i)) continue;
            calls.Add(new(calls.Count + 1, owner, callee.Name, args!, ordinal, i.Offset, [.. scopes], key, literal)
            { HasReceiver = callee.HasThis, ReturnsVoid = callee.ReturnType.MetadataType == MetadataType.Void });
        }
        return calls.Select(c => c with
        {
            SignatureCount = counts[c.Signature],
            UniqueLiteral = c.Literal != null && literals[(c.Signature, c.Literal)] == 1
        }).ToArray();
    }

    private static void WriteCalls(GameCall[] calls, bool json, bool showStrings = false)
    {
        var rows = calls.Select(c => new
        {
            c.Number, Call = $"{Display(c.Owner)}::{c.Member}({string.Join(",", c.Arguments.Select(Display))})",
            c.AtOrdinal, c.Offset
        }).ToArray();
        if (json)
        {
            object output = showStrings ? rows.Select((r, i) => new
            {
                r.Number, r.Call, r.AtOrdinal, r.Offset, calls[i].Literal, calls[i].UniqueLiteral
            }).ToArray() : rows;
            Console.WriteLine(JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = true }));
        }
        else if (rows.Length == 0) Console.WriteLine("没有适合生成调用回调的位置。");
        else foreach (var c in rows)
        {
            var site = calls[c.Number - 1];
            string label = showStrings && site.Literal != null ?
                $"   ID {QuoteLiteral(site.Literal)}" + (site.UniqueLiteral ? "" : "（重复）") : "";
            Console.WriteLine($"  {c.Number}. {c.Call}{label}   第 {c.AtOrdinal + 1} 次   IL_{c.Offset:X4}" +
                (site.ReturnsVoid ? "   void" : ""));
        }
    }

    // Use escaped string literals both on the console and in generated C#.
    private static readonly JsonSerializerOptions LiteralOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
    };
    internal static string QuoteLiteral(string value) => JsonSerializer.Serialize(value, LiteralOptions);

    private static bool TryChoose(GameCall[] calls, string[] numbers, out GameCall[] chosen)
    {
        chosen = [];
        var indexes = new SortedSet<int>();
        foreach (var value in numbers)
            if (!int.TryParse(value, out int number) || number < 1 || number > calls.Length || !indexes.Add(number))
                return false;
        chosen = indexes.Select(i => calls[i - 1]).ToArray();
        return chosen.Length != 0;
    }
}
