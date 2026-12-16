using System.Text.Json;
using Astra.Mixin.Patterns;
using Astra.Mixin.Weaver;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Cli;

internal sealed record ExpressionChoice(string Pattern, int Count, int Ordinal, string? Context);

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

    private static (TypeReference Type, ExpressionChoice Choice) BindExpression(
        AssemblyGraph graph, MethodDefinition method, string text, int? offset = null)
    {
        if (!ExpressionPattern.TryParse(text, out var pattern, out var error))
            throw new UsageException("AM340: " + error, "new");
        var sites = new TargetInfo(method, null, graph.Symbols).Expressions;
        var hits = method.Body.Instructions.Where(sites.Select(pattern, null).Contains).ToArray();
        // Only the interactive list supplies an explicit offset. A typed pattern alone
        // always requires a single match, including equivalent branch spellings.
        int ordinal = offset == null ? hits.Length == 1 ? 0 : -1 : Array.FindIndex(hits, i => i.Offset == offset);
        if (ordinal < 0)
        {
            string offsets = string.Join(", ", hits.Take(8).Select(i =>
                $"IL_{i.Offset:X4}" + (sites.Context(i) is string hint ? $" ({hint})" : "")));
            throw new UsageException($"AM131: '{pattern.Text}' matched {hits.Length} sites in {Name(method)}. {offsets}\n" +
                "Use a unique pattern, confirm one occurrence in new --interactive, or use Slice or Require and Ordinal.", "new");
        }
        return (sites.Result(hits[ordinal]), new(pattern.Text, hits.Length, ordinal,
            hits.Length > 1 ? sites.Context(hits[ordinal]) : null));
    }
}
