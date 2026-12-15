using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;

namespace Astra.Mixin.CodeFixes;

// Keep editor dependencies out of the compiler analyzer. The analyzer supplies a
// fully-qualified replacement only when binding identifies one safe edit.
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(MixinCodeFixProvider)), Shared]
public sealed class MixinCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["ASA002", "ASA003", "ASA018", "ASA043"];
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root == null) return;
        foreach (var diagnostic in context.Diagnostics)
        {
            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            void Offer(string key, string title, SyntaxNode original, SyntaxNode replacement)
            {
                if (original.ContainsDirectives || original.ContainsDiagnostics || replacement.ContainsDiagnostics) return;
                context.RegisterCodeFix(CodeAction.Create(title, token =>
                {
                    token.ThrowIfCancellationRequested();
                    var updated = root.ReplaceNode(original, replacement.WithAdditionalAnnotations(Formatter.Annotation));
                    return Task.FromResult(context.Document.WithSyntaxRoot(updated));
                }, key), diagnostic);
            }

            var properties = diagnostic.Properties;
            if (diagnostic.Id is "ASA018" or "ASA043" && properties.ContainsKey("Astra.AddRef") &&
                node.FirstAncestorOrSelf<ParameterSyntax>() is { Modifiers.Count: 0, Default: null, Type: not null } input &&
                input.Identifier.Span == diagnostic.Location.SourceSpan)
            {
                var keyword = SyntaxFactory.Token(SyntaxKind.RefKeyword).WithTrailingTrivia(SyntaxFactory.Space);
                Offer("Astra.AddRef", $"Pass {input.Identifier.ValueText} by ref", input, input.AddModifiers(keyword));
            }
            if (diagnostic.Id == "ASA003" && properties.TryGetValue("Astra.ParameterTypes", out var signature) &&
                signature != null && node.FirstAncestorOrSelf<AttributeSyntax>() is { ArgumentList: { } list } &&
                !list.Arguments.Any(arg => arg.NameEquals?.Name.Identifier.ValueText == "ParameterTypes"))
            {
                var argument = SyntaxFactory.AttributeArgument(SyntaxFactory.ParseExpression(signature))
                    .WithNameEquals(SyntaxFactory.NameEquals("ParameterTypes"));
                Offer("Astra.ParameterTypes", $"Select overload with ParameterTypes = {signature}",
                    list, list.AddArguments(argument));
            }
            // A Fix All scope can contain both missing and mistyped callbacks.
            // Formatters select a single equivalence key per diagnostic ID.
            if (diagnostic.Id != "ASA002") continue;
            if (properties.TryGetValue("Astra.ReplaceCallback", out var type) && type != null &&
                node.FirstAncestorOrSelf<ParameterSyntax>()?.Type is { } current &&
                current.Span == diagnostic.Location.SourceSpan)
                Offer("Astra.Callback", $"Use {type}", current, SyntaxFactory.ParseTypeName(type).WithTriviaFrom(current));
            if (properties.TryGetValue("Astra.AppendCallback", out var contract) && contract != null &&
                node.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } method &&
                method.Identifier.Span == diagnostic.Location.SourceSpan)
            {
                var used = method.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken))
                    .Select(t => t.ValueText).ToHashSet(StringComparer.Ordinal);
                string name = "callback";
                for (int index = 2; used.Contains(name); index++) name = $"callback{index}";
                var parameter = SyntaxFactory.Parameter(SyntaxFactory.Identifier(name))
                    .WithType(SyntaxFactory.ParseTypeName(contract));
                Offer("Astra.Callback", $"Add {contract} {name}", method.ParameterList,
                    method.ParameterList.AddParameters(parameter));
            }
        }
    }
}
