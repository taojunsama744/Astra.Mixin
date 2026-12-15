using Microsoft.CodeAnalysis;

namespace Astra.Mixin.Compiler;

// C# ordinarily imports only public metadata. Use the compiler's existing references,
// never open a file by path or load a host into the compiler process.
internal sealed class MemberLookup
{
    private readonly Compilation _compilation;
    private readonly Lazy<Compilation> _all;

    public MemberLookup(Compilation compilation)
    {
        _compilation = compilation;
        // Bind the lazy factory only after the base constructor has initialized this.
        _all = new(() => _compilation.WithOptions(
            _compilation.Options.WithMetadataImportOptions(MetadataImportOptions.All)));
    }

    internal readonly record struct View(INamedTypeSymbol Type, bool Complete)
    {
        public IEnumerable<IMethodSymbol> Methods(string name) => name switch
        {
            ".ctor" => Type.InstanceConstructors,
            ".cctor" => Type.StaticConstructors,
            _ => Type.GetMembers(name).OfType<IMethodSymbol>()
        };
    }

    public View Inspect(INamedTypeSymbol owner)
    {
        var assembly = owner.ContainingAssembly;
        if (owner.TypeKind == TypeKind.Error || assembly == null) return new(owner, false);
        if (SymbolEqualityComparer.Default.Equals(_compilation.Assembly, assembly)) return new(owner, true);
        if (_compilation.GetMetadataReference(assembly) is not PortableExecutableReference reference ||
            assembly.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() ==
                "System.Runtime.CompilerServices.ReferenceAssemblyAttribute")) return new(owner, false);
        if (_compilation.Options.MetadataImportOptions == MetadataImportOptions.All) return new(owner, true);
        var full = _all.Value.GetAssemblyOrModuleSymbol(reference) as IAssemblySymbol;
        var type = full?.GetTypeByMetadataName(MetadataName(owner));
        if (type == null || owner.ContainingType?.IsGenericType == true || owner.IsUnboundGenericType)
            return new(owner, false);
        if (type.Arity != 0) type = type.Construct(owner.TypeArguments.ToArray());
        return new(type, true);
    }

    private static string MetadataName(INamedTypeSymbol type)
    {
        if (type.ContainingType != null) return MetadataName(type.ContainingType) + "+" + type.MetadataName;
        return type.ContainingNamespace.IsGlobalNamespace ? type.MetadataName :
            type.ContainingNamespace.ToDisplayString() + "." + type.MetadataName;
    }

    // Symbols from the private-metadata compilation can have different Roslyn identities.
    // Retain assembly identity at every level, including the arguments of a constructed type.
    public static bool Same(ITypeSymbol left, ITypeSymbol right)
    {
        if (SymbolEqualityComparer.Default.Equals(left, right)) return true;
        if (left is IArrayTypeSymbol a && right is IArrayTypeSymbol b)
            return a.Rank == b.Rank && a.IsSZArray == b.IsSZArray && Same(a.ElementType, b.ElementType);
        if (left is not INamedTypeSymbol x || right is not INamedTypeSymbol y ||
            x.TypeKind == TypeKind.Error || y.TypeKind == TypeKind.Error ||
            !Equals(x.ContainingAssembly?.Identity, y.ContainingAssembly?.Identity) ||
            MetadataName(x) != MetadataName(y) || x.TypeArguments.Length != y.TypeArguments.Length) return false;
        return (x.ContainingType == null || y.ContainingType != null && Same(x.ContainingType, y.ContainingType)) &&
            x.TypeArguments.Zip(y.TypeArguments).All(pair => Same(pair.First, pair.Second));
    }

    public static bool Signature(IMethodSymbol method, ITypeSymbol result, IEnumerable<IParameterSymbol> inputs,
        bool shared) => method.IsStatic == shared && !method.IsGenericMethod && !method.IsAbstract && !method.IsVararg &&
        !method.ReturnsByRef && !method.ReturnsByRefReadonly && Same(method.ReturnType, result) &&
        method.Parameters.Length == inputs.Count() && method.Parameters.Zip(inputs).All(pair =>
            pair.First.RefKind == RefKind.None && pair.Second.RefKind == RefKind.None &&
            Same(pair.First.Type, pair.Second.Type));

    public static string Candidates(IEnumerable<IMethodSymbol> methods)
    {
        var signatures = methods.Select(m => m.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(5).ToArray();
        return signatures.Length == 0 ? "No declaration with that name." :
            "Candidates: " + string.Join(", ", signatures.Take(4)) + (signatures.Length > 4 ? ", …" : "");
    }
}
