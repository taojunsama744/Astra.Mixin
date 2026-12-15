using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Astra.Mixin.Generator;

/// <summary>Conservative, source-only member composition. No metadata or application loading.</summary>
[Generator(LanguageNames.CSharp)]
public sealed class MemberGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor Invalid = new(
        "ASG001", "Unsupported member composition", "{0}", "Astra.Mixin", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor Conflict = new(
        "ASG002", "Member name conflict", "'{0}' already declares a member named '{1}'",
        "Astra.Mixin", DiagnosticSeverity.Error, true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var inputs = context.SyntaxProvider.ForAttributeWithMetadataName(
            "Astra.Mixin.AddMixinAttribute", static (_, _) => true, static (item, _) => item);
        context.RegisterSourceOutput(inputs, static (output, input) => Emit(output, input));
    }

    private static void Emit(SourceProductionContext output, GeneratorAttributeSyntaxContext input)
    {
        if (input.TargetSymbol is not INamedTypeSymbol target) return;
        var attributes = target.GetAttributes().Where(a =>
            a.AttributeClass?.ToDisplayString() == "Astra.Mixin.AddMixinAttribute").ToArray();
        var first = attributes.First().ApplicationSyntaxReference!;
        // One target may have attributes on several partial declarations.
        if (first.SyntaxTree != input.TargetNode.SyntaxTree || !input.TargetNode.Span.Contains(first.Span))
            return;

        var location = input.TargetNode.GetLocation();
        void Error(string why) => output.ReportDiagnostic(Diagnostic.Create(Invalid, location, why));
        if (input.TargetNode is not ClassDeclarationSyntax declaration ||
            !declaration.Modifiers.Any(SyntaxKind.PartialKeyword) || !Ordinary(target))
        {
            Error($"{target} must be a top-level, non-generic, non-static partial class.");
            return;
        }
        var names = target.GetMembers().Where(m => !m.IsImplicitlyDeclared).Select(m => m.Name)
            .ToHashSet(StringComparer.Ordinal);
        var snippets = new List<string>();
        foreach (var attribute in attributes)
        {
            if (attribute.ConstructorArguments is not [{ Kind: TypedConstantKind.Array, IsNull: false } list]
                || list.Values.IsEmpty)
            {
                Error("AddMixin requires at least one source type.");
                return;
            }
            foreach (var item in list.Values)
            {
                if (item.Value is not INamedTypeSymbol source || !Ordinary(source) ||
                    !SymbolEqualityComparer.Default.Equals(source.ContainingAssembly, target.ContainingAssembly) ||
                    !source.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Astra.Mixin.GenerateMixinAttribute") ||
                    source.DeclaringSyntaxReferences is not [var syntax] ||
                    syntax.GetSyntax(output.CancellationToken) is not ClassDeclarationSyntax donor)
                {
                    Error("Each source must be a single top-level, non-generic [GenerateMixin] class in this compilation.");
                    return;
                }
                if (donor.Members.Any(m => m is not (FieldDeclarationSyntax or PropertyDeclarationSyntax or MethodDeclarationSyntax)))
                {
                    Error($"{source} may only contain fields, ordinary properties and methods.");
                    return;
                }
                foreach (var member in source.GetMembers().Where(m => !m.IsImplicitlyDeclared &&
                    m is not IMethodSymbol { MethodKind: not MethodKind.Ordinary }))
                {
                    if (!names.Add(member.Name) || member.Name == target.Name)
                    {
                        output.ReportDiagnostic(Diagnostic.Create(Conflict, location, target.ToDisplayString(), member.Name));
                        return;
                    }
                }
                var model = input.SemanticModel.Compilation.GetSemanticModel(donor.SyntaxTree);
                snippets.Add(Render(target, declaration, donor, model, output.CancellationToken));
            }
        }
        // Never use the simple name as a hint. A.Policy and B.Policy must not collide.
        string identity = target.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        for (int i = 0; i < snippets.Count; i++)
            output.AddSource($"Astra.{hash}.{i}.g.cs", SourceText.From(snippets[i], Encoding.UTF8));
    }

    private static bool Ordinary(INamedTypeSymbol type) => type.TypeKind == TypeKind.Class &&
        type.ContainingType == null && type.Arity == 0 && !type.IsStatic && !type.IsRecord && !type.IsFileLocal;

    private static string Render(INamedTypeSymbol target, ClassDeclarationSyntax declaration,
        ClassDeclarationSyntax donor, SemanticModel model, CancellationToken token)
    {
        var root = donor.SyntaxTree.GetCompilationUnitRoot(token);
        var usings = root.Usings.Where(u => u.GlobalKeyword.IsKind(SyntaxKind.None))
            .Concat(donor.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().SelectMany(n => n.Usings))
            .Select(u => u.WithoutTrivia().ToString()).Distinct(StringComparer.Ordinal);
        var builder = new StringBuilder("// <auto-generated/>\n#nullable enable\n");
        foreach (var u in usings) builder.AppendLine(u);

        var sourceNamespace = donor.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse()
            .Select(n => n.Name.ToString());
        var ns = string.Join(".", sourceNamespace);
        if (ns.Length > 0 && ns != target.ContainingNamespace.ToDisplayString())
            builder.Append("using global::").Append(ns).AppendLine(";");
        if (!target.ContainingNamespace.IsGlobalNamespace)
            builder.Append("namespace ").Append(target.ContainingNamespace.ToDisplayString()).AppendLine(";");
        builder.Append("partial class ").AppendLine(declaration.Identifier.Text).AppendLine("{");
        var copy = new MemberCopy(model, token);
        foreach (var m in donor.Members) builder.AppendLine(copy.Visit(m)!.ToFullString());
        return builder.AppendLine("}").ToString();
    }

    // A directive pair can straddle the last member and the closing class brace.
    // Roslyn has selected the active branch already. Do not copy disabled text or re-evaluate it.
    private sealed class MemberCopy(SemanticModel model, CancellationToken token) : CSharpSyntaxRewriter
    {
        private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
            .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
                SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        public override SyntaxTrivia VisitTrivia(SyntaxTrivia trivia) => trivia.Kind() switch
        {
            SyntaxKind.IfDirectiveTrivia or SyntaxKind.ElseDirectiveTrivia or SyntaxKind.ElifDirectiveTrivia or
            SyntaxKind.EndIfDirectiveTrivia or SyntaxKind.DisabledTextTrivia or
            SyntaxKind.RegionDirectiveTrivia or SyntaxKind.EndRegionDirectiveTrivia => SyntaxFactory.LineFeed,
            _ => base.VisitTrivia(trivia)
        };

        public override SyntaxNode? Visit(SyntaxNode? node)
        {
            // Bind bare named types at their original location. Moving "Constants.Answer"
            // across namespaces must not start using a different Constants class.
            if (node is SimpleNameSyntax name && CanQualify(name) &&
                (name is not IdentifierNameSyntax id || model.GetAliasInfo(id, token) == null) &&
                model.GetSymbolInfo(name, token).Symbol is INamedTypeSymbol
                { IsAnonymousType: false, IsUnboundGenericType: false, TypeKind: not TypeKind.Error } symbol)
            {
                // The outer '?' is separate syntax. Nested '?'s belong to the generic name.
                var fullName = symbol.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(TypeFormat);
                if (fullName.StartsWith("global::", StringComparison.Ordinal))
                    return SyntaxFactory.ParseName(fullName)
                        .WithLeadingTrivia(VisitList(name.GetLeadingTrivia()))
                        .WithTrailingTrivia(VisitList(name.GetTrailingTrivia()));
            }
            return base.Visit(node);
        }

        private static bool CanQualify(SimpleNameSyntax name) => name is not IdentifierNameSyntax { IsVar: true } &&
            name.Parent is not AliasQualifiedNameSyntax and not MemberBindingExpressionSyntax and
                not NameColonSyntax and not NameEqualsSyntax &&
            !(name.Parent is QualifiedNameSyntax qualified && qualified.Right == name) &&
            !(name.Parent is MemberAccessExpressionSyntax access && access.Name == name);
    }
}
