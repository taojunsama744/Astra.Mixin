using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Reflection;
using System.Text;

namespace Astra.Mixin.Tests;

// Inspect compiled public entry points, including nullable annotations and argument names.
// Compiler-generated record helpers and the CLI are intentionally outside this snapshot.
internal static class PublicApi
{
    private static readonly SymbolDisplayFormat Format = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters |
            SymbolDisplayGenericsOptions.IncludeTypeConstraints,
        memberOptions: SymbolDisplayMemberOptions.IncludeAccessibility | SymbolDisplayMemberOptions.IncludeModifiers |
            SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeParameters |
            SymbolDisplayMemberOptions.IncludeConstantValue | SymbolDisplayMemberOptions.IncludeRef,
        parameterOptions: SymbolDisplayParameterOptions.IncludeName | SymbolDisplayParameterOptions.IncludeType |
            SymbolDisplayParameterOptions.IncludeParamsRefOut | SymbolDisplayParameterOptions.IncludeDefaultValue,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier |
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    private static bool Visible(ISymbol member) => member.DeclaredAccessibility is
        Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal;

    private static bool Include(ISymbol member)
    {
        if (!Visible(member) || member.IsImplicitlyDeclared) return false;
        if (member is IPropertySymbol or IEventSymbol or IFieldSymbol) return true;
        return member is IMethodSymbol
        {
            MethodKind: MethodKind.Constructor or MethodKind.Ordinary or
                MethodKind.UserDefinedOperator or MethodKind.Conversion
        } &&
            !member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() ==
                "System.Runtime.CompilerServices.CompilerGeneratedAttribute");
    }

    private static string Declaration(INamedTypeSymbol type)
    {
        string kind = type.TypeKind switch
        {
            TypeKind.Enum => "enum",
            TypeKind.Interface => "interface",
            TypeKind.Struct => (type.IsReadOnly ? "readonly " : "") + (type.IsRefLikeType ? "ref " : "") + "struct",
            _ => (type.IsStatic ? "static " : type.IsAbstract ? "abstract " : type.IsSealed ? "sealed " : "") +
                (type.IsRecord ? "record" : "class")
        };
        var parents = new List<string>();
        if (type.TypeKind == TypeKind.Class && type.BaseType is { SpecialType: not SpecialType.System_Object } parent)
            parents.Add(parent.ToDisplayString(Format));
        if (type.EnumUnderlyingType is { } value) parents.Add(value.ToDisplayString(Format));
        parents.AddRange(type.Interfaces.Select(i => i.ToDisplayString(Format)).Order(StringComparer.Ordinal));
        return $"public {kind} {type.ToDisplayString(Format)}" +
            (parents.Count == 0 ? "" : " : " + string.Join(", ", parents));
    }

    public static string Snapshot()
    {
        var assemblies = new[] { typeof(CallbackInfo).Assembly, typeof(MixinWeaver).Assembly, typeof(MixinRuntime).Assembly };
        var references = assemblies.Select(a => MetadataReference.CreateFromFile(a.Location)).ToArray();
        var platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal))
            .Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create("ApiCheck", references: references.Concat(platform));
        var text = new StringBuilder();
        foreach (var (assembly, reference) in assemblies.Zip(references))
        {
            var symbols = (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(reference)!;
            text.AppendLine($"## {assembly.GetName().Name}").AppendLine().AppendLine("```text");
            foreach (var reflection in assembly.GetExportedTypes().OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                var type = symbols.GetTypeByMetadataName(reflection.FullName!)!;
                if (reflection.GetCustomAttribute<AttributeUsageAttribute>(inherit: false) is { } usage)
                    text.AppendLine($"[AttributeUsage({usage.ValidOn}, AllowMultiple={usage.AllowMultiple}, Inherited={usage.Inherited})]");
                text.AppendLine(Declaration(type));
                foreach (string signature in type.GetMembers().Where(Include)
                             .Select(m => m.ToDisplayString(Format)).Order(StringComparer.Ordinal))
                    text.AppendLine("    " + signature);
                text.AppendLine();
            }
            text.AppendLine("```").AppendLine();
        }
        return text.ToString().ReplaceLineEndings("\n").TrimEnd();
    }

    public static void Verify()
    {
        // A NuGet version change must not silently change the CLR identities used by existing mods.
        foreach (var (assembly, version) in new[]
        {
            (typeof(CallbackInfo).Assembly, "1.3.0.0"),
            (typeof(MixinWeaver).Assembly, "1.0.0.0"),
            (typeof(MixinRuntime).Assembly, "1.0.0.0")
        })
        {
            var name = assembly.GetName();
            if (name.Version?.ToString() != version || !string.IsNullOrEmpty(name.CultureName) ||
                name.GetPublicKeyToken() is { Length: > 0 })
                throw new Exception($"Review 1.0 assembly identity: {name.FullName}. Expected version {version}, neutral, unsigned.");
        }
        using var stream = typeof(PublicApi).Assembly.GetManifestResourceStream("PublicAPI.md")!;
        using var reader = new StreamReader(stream);
        var document = reader.ReadToEnd().ReplaceLineEndings("\n");
        string expected = document[document.IndexOf("## Astra.Mixin\n", StringComparison.Ordinal)..].TrimEnd();
        string actual = Snapshot();
        if (expected == actual) return;
        var before = expected.Split('\n');
        var after = actual.Split('\n');
        int line = before.Zip(after).TakeWhile(pair => pair.First == pair.Second).Count();
        throw new Exception($"API drift at snapshot line {line + 1}. Expected '{before.ElementAtOrDefault(line)}', " +
            $"got '{after.ElementAtOrDefault(line)}'. Inspect --public-api before updating docs/PublicAPI.md.");
    }
}
