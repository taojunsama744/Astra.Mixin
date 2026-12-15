using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Astra.Mixin.Analyzers;

public sealed partial class HookAnalyzer
{
    private static void MissingRef(SymbolAnalysisContext ctx, DiagnosticDescriptor rule,
        IMethodSymbol handler, IParameterSymbol parameter)
    {
        var properties = ImmutableDictionary<string, string?>.Empty;
        if (!handler.IsAsync && !handler.IsExtern && !handler.IsGenericMethod && !handler.IsOverride &&
            parameter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ctx.CancellationToken) is
                ParameterSyntax { Modifiers.Count: 0, Default: null, Type: not null })
            properties = properties.Add("Astra.AddRef", "true");
        ctx.ReportDiagnostic(Diagnostic.Create(rule, parameter.Locations.FirstOrDefault(), properties, handler.Name));
    }

    private static bool AcceptsInputs(IEnumerable<IParameterSymbol> inputs, IMethodSymbol method) =>
        !inputs.Any() || inputs.Count() == method.Parameters.Length &&
            inputs.Zip(method.Parameters).All(pair => pair.First.RefKind == RefKind.None &&
                Equal(pair.First.Type, pair.Second.Type));

    private static bool ValidReturnTransform(IMethodSymbol handler, IMethodSymbol method, ImmutableArray<IParameterSymbol> inputs) =>
        !method.ReturnsVoid && !handler.ReturnsByRef && !handler.ReturnsByRefReadonly &&
        inputs is [{ RefKind: RefKind.None } value, ..] &&
        Equal(value.Type, method.ReturnType) && Equal(handler.ReturnType, method.ReturnType) &&
        AcceptsInputs(inputs.Skip(1), method);

    private static bool CanSpell(SymbolAnalysisContext ctx, ITypeSymbol type) =>
        type is IArrayTypeSymbol array ? CanSpell(ctx, array.ElementType) :
        type is INamedTypeSymbol named && !named.IsAnonymousType && named.TypeKind != TypeKind.Error &&
        (SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, ctx.Compilation.Assembly)
            ? ctx.Compilation.IsSymbolAccessibleWithin(named, ctx.Compilation.Assembly) : Public(named)) &&
        named.TypeArguments.All(t => CanSpell(ctx, t));

    // Symbols imported from the second compilation cannot be passed to the first
    // compilation's accessibility API. Only suggest public metadata types here.
    private static bool Public(INamedTypeSymbol type) => type.DeclaredAccessibility == Accessibility.Public &&
        (type.ContainingType == null || Public(type.ContainingType));

    private static ImmutableDictionary<string, string?>? OverloadFix(SymbolAnalysisContext ctx,
        IEnumerable<IMethodSymbol> candidates, IMethodSymbol handler, bool transform, INamedTypeSymbol plain,
        INamedTypeSymbol generic, INamedTypeSymbol? stack, INamedTypeSymbol? stackGeneric)
    {
        if (handler.Parameters.IsEmpty || handler.Parameters[^1].RefKind != RefKind.None) return null;
        var input = handler.Parameters[^1].Type;
        bool Fits(IMethodSymbol method)
        {
            if (UnsupportedReason(method) != null) return false;
            if (transform) return ValidReturnTransform(handler, method, handler.Parameters);
            return AcceptsInputs(handler.Parameters.SkipLast(1), method) &&
                (method.ReturnsVoid ? Equal(input, plain) || Equal(input, stack) :
                    Equal(input, generic.Construct(method.ReturnType)) || Equal(input, stackGeneric?.Construct(method.ReturnType)));
        }
        var matches = candidates.Where(Fits).Take(2).ToArray();
        if (matches.Length != 1 || matches[0].Parameters.Any(p => !CanSpell(ctx, p.Type))) return null;
        var args = matches[0].Parameters.Select(p => $"typeof({p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)})");
        return ImmutableDictionary<string, string?>.Empty.Add("Astra.ParameterTypes",
            "new global::System.Type[] { " + string.Join(", ", args) + " }");
    }

    private static void CallbackIssue(SymbolAnalysisContext ctx, IMethodSymbol handler, IMethodSymbol target,
        INamedTypeSymbol expected, INamedTypeSymbol? stack, bool simple)
    {
        var location = handler.Locations.FirstOrDefault();
        var last = handler.Parameters.LastOrDefault();
        var properties = ImmutableDictionary<string, string?>.Empty;
        bool replace = last?.Type is INamedTypeSymbol named &&
            named.ContainingAssembly?.Identity.Name == "Astra.Mixin" &&
            named.ContainingNamespace.ToDisplayString() == "Astra.Mixin" && named.Name is "CallbackInfo" or "CallbackRef";
        if (replace && last!.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ctx.CancellationToken)
            is ParameterSyntax { Type: { } type }) location = type.GetLocation();
        if (simple && (target.ReturnsVoid || CanSpell(ctx, target.ReturnType)) &&
            handler.Parameters.All(p => !p.IsOptional && !p.IsParams && p.RefKind == RefKind.None) &&
            AcceptsInputs(replace ? handler.Parameters.SkipLast(1) : handler.Parameters, target))
        {
            var contract = replace && last!.Type.Name == "CallbackRef" ? stack : expected;
            if (contract != null)
                properties = properties.Add(replace ? "Astra.ReplaceCallback" : "Astra.AppendCallback",
                    contract.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        }
        ctx.ReportDiagnostic(Diagnostic.Create(Result, location, properties, handler.Name,
            stack == null ? expected.ToDisplayString() : $"{expected.ToDisplayString()} or {stack.ToDisplayString()}"));
    }
}
