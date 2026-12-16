using System.Text.Json;
using Astra.Mixin.Patterns;
using Astra.Mixin.Weaver;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Cli;

internal static partial class GameTargets
{
    private sealed record GameExpression(string Pattern, string Result, int Offset, bool Branch);

    private static GameExpression[] WriteExpressions(AssemblyGraph graph, MethodDefinition method, bool json)
    {
        var sites = new TargetInfo(method, null, graph.Symbols).Expressions;
        var items = sites.Preview().Select(p => new GameExpression(p.Pattern,
            Display(TypeName(sites.Result(p.Site)) ?? sites.Result(p.Site).FullName),
            p.Site.Offset, p.Site.OpCode.FlowControl == FlowControl.Cond_Branch)).ToArray();
        if (json) Console.WriteLine(JsonSerializer.Serialize(items, new JsonSerializerOptions { WriteIndented = true }));
        else if (items.Length == 0) Console.WriteLine("No proven expression in this method. Try --calls or a return transform.");
        else
        {
            for (int i = 0; i < items.Length; i++)
            {
                var item = items[i];
                Console.WriteLine($"  {i + 1}. {item.Pattern} -> {item.Result}   IL_{item.Offset:X4}" +
                    (item.Branch ? "   [branch]" : ""));
            }
            Console.WriteLine("Copy a unique pattern into new --expression. A branch may use the opposite condition to the source.");
        }
        return items;
    }

    private static string ExpressionResult(AssemblyGraph graph, MethodDefinition method, string text, HashSet<string> scopes)
    {
        if (!ExpressionPattern.TryParse(text, out var pattern, out var error))
            throw new UsageException("AM340: " + error, "new");
        var sites = new TargetInfo(method, null, graph.Symbols).Expressions;
        var hits = method.Body.Instructions.Where(i => sites.Match(i, pattern.Root, null)).ToArray();
        if (hits.Length != 1)
        {
            string offsets = string.Join(", ", hits.Take(8).Select(i => $"IL_{i.Offset:X4}"));
            throw new UsageException($"AM131: '{pattern.Text}' matched {hits.Length} sites in {Name(method)}. {offsets}\n" +
                "Choose a unique pattern with targets --expressions, or use Slice or Require and Ordinal in a handwritten mod.", "new");
        }
        return TypeName(sites.Result(hits[0]), scopes)
            ?? throw new UsageException("The expression result type is not accessible from a generated C# mod.", "new");
    }
}
