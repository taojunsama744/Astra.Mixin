using Astra.Mixin.Compiler;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Astra.Mixin.Generator;

[Generator(LanguageNames.CSharp)]
public sealed class BridgeGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor Invalid = new("ASG003", "Invalid accessor or invoker",
        "{0}", "Astra.Mixin", DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor InvalidField = new("ASG006", "Incompatible field access",
        "Field '{0}' is missing, has a different type or static mode, or cannot be accessed in this mode",
        "Astra.Mixin", DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor InvalidMethod = new("ASG007", "Incompatible invoker",
        "Cannot bind '{0}.{1}'. Match the declared {2} method's arguments and result. {3} (AM313)",
        "Astra.Mixin", DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor Inference = new("ASG008", "Ambiguous or missing bridge name",
        "Cannot infer one member for '{0}'. {1} Supply an explicit member name.",
        "Astra.Mixin", DiagnosticSeverity.Error, true);

    private static IEnumerable<string> Candidates(IMethodSymbol bridge, bool field)
    {
        string[] prefixes = !field ? ["Invoke", "Call"] : bridge.ReturnsVoid ? ["Set"] :
            bridge.ReturnType.SpecialType == SpecialType.System_Boolean ? ["Get", "Is"] : ["Get"];
        foreach (string prefix in prefixes)
        {
            if (bridge.Name.Length <= prefix.Length || !bridge.Name.StartsWith(prefix, StringComparison.Ordinal)) continue;
            string stem = bridge.Name[prefix.Length..];
            if (!char.IsUpper(stem[0])) continue;
            string camel = char.ToLowerInvariant(stem[0]) + stem[1..];
            yield return stem;
            yield return camel;
            if (field) yield return "_" + camel;
            if (prefix == "Is")
            {
                yield return bridge.Name;
                yield return "is" + stem;
                yield return "_is" + stem;
            }
        }
    }

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var fields = context.SyntaxProvider.ForAttributeWithMetadataName("Astra.Mixin.AccessorAttribute",
            static (_, _) => true, static (c, _) => c);
        var methods = context.SyntaxProvider.ForAttributeWithMetadataName("Astra.Mixin.InvokerAttribute",
            static (_, _) => true, static (c, _) => c);
        context.RegisterSourceOutput(fields, static (ctx, input) => Emit(ctx, input, true));
        context.RegisterSourceOutput(methods, static (ctx, input) => Emit(ctx, input, false));
    }

    private static void Emit(SourceProductionContext output, GeneratorAttributeSyntaxContext input, bool field)
    {
        var method = (IMethodSymbol)input.TargetSymbol;
        var type = method.ContainingType;
        var args = input.Attributes[0].ConstructorArguments;
        bool shared = args.Length != 0 && args[0].Kind == TypedConstantKind.Type;
        bool infer = args.Length == (shared ? 1 : 0);
        string? name = infer ? null : args[^1].Value as string;
        bool factory = !field && name == ".ctor";
        var declaring = shared ? args[0].Value as INamedTypeSymbol :
            factory ? method.ReturnType as INamedTypeSymbol : method.Parameters.FirstOrDefault()?.Type as INamedTypeSymbol;
        bool setter = field && method.ReturnsVoid;
        int receiver = shared || factory ? 0 : 1;
        void Error(string message) => output.ReportDiagnostic(Diagnostic.Create(Invalid, input.TargetNode.GetLocation(), message));
        if (input.TargetNode is not MethodDeclarationSyntax syntax ||
            syntax.Parent is not ClassDeclarationSyntax owner || !owner.Modifiers.Any(SyntaxKind.PartialKeyword) ||
            !type.IsStatic || type.IsFileLocal || type.Arity > 0 || type.ContainingType != null ||
            !method.IsStatic || !method.IsPartialDefinition || method.IsGenericMethod || method.PartialImplementationPart != null ||
            method.ReturnsByRef || method.ReturnsByRefReadonly || method.ReturnType.IsRefLikeType ||
            method.ReturnType.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer ||
            method.IsExtensionMethod || method.DeclaredAccessibility != Accessibility.Public ||
            declaring is not { TypeKind: TypeKind.Class, IsGenericType: false, IsStatic: false } ||
            method.Parameters.Any(p => p.RefKind != RefKind.None || p.IsParams || p.IsOptional ||
                p.Type.IsRefLikeType || p.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer) ||
            (field && method.Parameters.Length != receiver + (setter ? 1 : 0)) ||
            method.GetAttributes().Count(a => a.AttributeClass?.ToDisplayString() is
                "Astra.Mixin.AccessorAttribute" or "Astra.Mixin.InvokerAttribute") != 1 ||
            args.Length > 2 || !infer && string.IsNullOrWhiteSpace(name) ||
            name == ".cctor" || field && name == ".ctor" ||
            factory && (declaring.IsAbstract || !MemberLookup.Same(declaring, method.ReturnType)))
        {
            Error("Use a public static partial method in a top-level static partial class. " +
                "Pass a receiver first or supply a type for static access. Constructor factories return the exact concrete class.");
            return;
        }

        var valueType = setter ? method.Parameters[^1].Type : method.ReturnType;
        // A reference assembly may omit private fields. The weaver checks reachable bridges
        // against the actual host after applying the mod's refmap.
        var view = new MemberLookup(input.SemanticModel.Compilation).Inspect(declaring);
        var location = input.Attributes[0].ApplicationSyntaxReference?.GetSyntax(output.CancellationToken).GetLocation()
            ?? input.TargetNode.GetLocation();
        bool FitsField(IFieldSymbol symbol) => symbol.IsStatic == shared && !symbol.IsConst && !symbol.IsVolatile &&
            !symbol.IsFixedSizeBuffer && (!setter || !symbol.IsReadOnly) && MemberLookup.Same(symbol.Type, valueType);
        bool FitsMethod(IMethodSymbol symbol) => factory
            ? symbol.MethodKind == MethodKind.Constructor && MemberLookup.Signature(symbol,
                input.SemanticModel.Compilation.GetSpecialType(SpecialType.System_Void), method.Parameters, false)
            : MemberLookup.Signature(symbol, method.ReturnType, method.Parameters.Skip(receiver), shared);
        if (infer)
        {
            var candidates = Candidates(method, field).Distinct(StringComparer.Ordinal).Where(n => field
                ? view.Type.GetMembers(n).OfType<IFieldSymbol>().Any(FitsField)
                : view.Methods(n).Any(FitsMethod)).ToArray();
            if (candidates.Length != 1)
            {
                string advice = candidates.Length > 0 ? "Matches: " + string.Join(", ", candidates) + "." :
                    field ? "Use GetX/SetX/IsX, or reference the implementation DLL." :
                    "Use InvokeX/CallX, or reference the implementation DLL.";
                output.ReportDiagnostic(Diagnostic.Create(Inference, location, method.Name, advice));
                return;
            }
            name = candidates[0];
        }
        if (field)
        {
            var symbol = view.Type.GetMembers(name!).OfType<IFieldSymbol>().FirstOrDefault();
            if (symbol == null ? view.Complete : !FitsField(symbol))
            {
                output.ReportDiagnostic(Diagnostic.Create(InvalidField, location, name));
                return;
            }
        }
        else if (view.Complete)
        {
            var methods = view.Methods(name!).ToArray();
            if (methods.Count(FitsMethod) != 1)
            {
                output.ReportDiagnostic(Diagnostic.Create(InvalidMethod, location, declaring.ToDisplayString(),
                    name, factory ? "constructor" : shared ? "static" : "instance", MemberLookup.Candidates(methods)));
                return;
            }
        }

        var format = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
        string result = method.ReturnType.ToDisplayString(format);
        string parameters = string.Join(", ", method.Parameters.Select((p, i) =>
            p.Type.ToDisplayString(format) + " " + syntax.ParameterList.Parameters[i].Identifier.Text));
        var identifiers = syntax.ParameterList.Parameters.Select(p => p.Identifier.Text).ToArray();
        var tail = method.Parameters.Skip(receiver).Take(field ? 0 : method.Parameters.Length - receiver);
        string ownerType = declaring.ToDisplayString(format);
        var stubParameters = tail.Select((p, i) => p.Type.ToDisplayString(format) + " arg" + i);
        var passed = identifiers.Skip(receiver).Take(field ? 0 : identifiers.Length);
        string stub = string.Join(", ", factory ? stubParameters : stubParameters.Prepend(ownerType + " instance"));
        string arguments = string.Join(", ", factory ? passed :
            passed.Prepend(shared ? "default(" + ownerType + ")!" : identifiers[0]));
        string assignment = setter ? " = " + identifiers[^1] : "";
        string identity = type.ToDisplayString() + "/" + method.ToDisplayString();
        string tag = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        string kind = factory ? "Constructor" : (shared ? "Static" : "") + (field ? "Field" : "Method");
        string label = factory ? "" : ", Name = " + SymbolDisplay.FormatLiteral(name!, true);
        string ns = type.ContainingNamespace.IsGlobalNamespace ? "" : $"namespace {type.ContainingNamespace.ToDisplayString()};";
        string source = $$"""
            // <auto-generated/>
            #nullable enable
            {{ns}}
            static partial class {{owner.Identifier.Text}}
            {
                public static partial {{result}} {{syntax.Identifier.Text}}({{parameters}}) => __Astra_{{tag}}({{arguments}}){{assignment}};

                [global::System.Runtime.CompilerServices.UnsafeAccessor(
                    global::System.Runtime.CompilerServices.UnsafeAccessorKind.{{kind}}{{label}})]
                private static extern {{(field ? "ref " : "")}}{{valueType.ToDisplayString(format)}} __Astra_{{tag}}({{stub}});
            }
            """;
        output.AddSource($"Astra.Bridge.{tag}.g.cs", SourceText.From(source, Encoding.UTF8));
    }
}
