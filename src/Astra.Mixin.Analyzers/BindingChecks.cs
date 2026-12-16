using Astra.Mixin.Compiler;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Astra.Mixin.Analyzers;

public sealed partial class HookAnalyzer
{
    private static readonly DiagnosticDescriptor MissingTarget = Rule("ASA034",
        "No required target '{0}.{1}' matches. Check the method name and ParameterTypes. {2} (AM120)");
    private static readonly DiagnosticDescriptor Constraint = Rule("ASA035",
        "'{0}' does not satisfy '{1}' on type parameter '{2}' of '{3}'. Change GenericArguments (AM332)");
    private static readonly DiagnosticDescriptor Closed = Rule("ASA036",
        "'{0}' cannot use {1} on a closed generic target. Use a declared Shadow or a method hook (AM333)");
    private static readonly DiagnosticDescriptor ArgumentCall = Rule("ASA037",
        "Invalid ModifyArg on '{0}'. {1} (AM133)");
    private static readonly DiagnosticDescriptor RedirectCall = Rule("ASA038",
        "Invalid call Redirect on '{0}'. {1} (AM133)");
    private static readonly DiagnosticDescriptor Unsupported = Rule("ASA039",
        "'{0}' needs a synchronous managed body with by-value inputs and result. {1} (AM121)");
    private static readonly DiagnosticDescriptor UnboundMember = Rule("ASA040",
        "Cannot bind {0} '{1}' on '{2}'. Check the declared name, static mode and exact signature ({3})");
    private static readonly DiagnosticDescriptor ConditionCall = Rule("ASA041",
        "Invalid WrapWithCondition on '{0}'. {1} (AM215)");
    private static readonly DiagnosticDescriptor ReceiverCall = Rule("ASA042",
        "Invalid ModifyReceiver on '{0}'. {1} (AM216)");

    private static Location? AtAttribute(AttributeData attribute, CancellationToken token, string? option = null)
    {
        if (attribute.ApplicationSyntaxReference?.GetSyntax(token) is not AttributeSyntax node) return null;
        var argument = option == null ? null : node.ArgumentList?.Arguments
            .FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == option);
        return argument?.Expression.GetLocation() ?? node.GetLocation();
    }

    private static bool HasFlag(AttributeData attribute, string option) =>
        attribute.NamedArguments.Any(a => a.Key == option && a.Value.Value is true);

    private static void CheckMember(SymbolAnalysisContext ctx, MemberLookup lookup, AttributeData marker,
        AttributeData role, bool replace, bool unique)
    {
        var symbol = ctx.Symbol;
        if (Targets(marker, ctx.Compilation) is not { } owners) return;
        var location = AtAttribute(role, ctx.CancellationToken);
        bool hierarchy = HasFlag(role, "SearchBaseTypes") || role.NamedArguments.Any(a => a.Key == "DeclaringType");
        string name = role.ConstructorArguments.FirstOrDefault().Value as string ?? symbol.Name;
        if (role.NamedArguments.FirstOrDefault(a => a.Key == "Prefix").Value.Value is string prefix)
            name = name[prefix.Length..];
        var names = new List<string> { name };
        if (role.NamedArguments.FirstOrDefault(a => a.Key == "Aliases").Value is { Kind: TypedConstantKind.Array, IsNull: false } aliases)
            names.AddRange(aliases.Values.Select(a => (string)a.Value!));
        foreach (var target in owners)
        {
            if (target.IsGenericType && (replace || hierarchy || unique && symbol is
                IFieldSymbol or IPropertySymbol or IEventSymbol or IMethodSymbol { IsGenericMethod: true }))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(Closed, location, target.ToDisplayString(),
                    replace ? "Overwrite" : hierarchy ? "inherited Shadow" : "Unique storage or generic helpers"));
                continue;
            }
            if (unique || hierarchy) continue;
            var view = lookup.Inspect(target);
            if (!view.Complete) continue;
            bool Matches(string candidate) => symbol switch
            {
                IFieldSymbol field => view.Type.GetMembers(candidate).OfType<IFieldSymbol>().Any(f =>
                    !f.IsConst && !f.IsVolatile && f.IsStatic == field.IsStatic && MemberLookup.Same(f.Type, field.Type)),
                IMethodSymbol method => view.Methods(candidate).Count(m => MemberLookup.Signature(m, method.ReturnType,
                    method.Parameters, method.IsStatic) && (!replace || m.MethodKind == MethodKind.Ordinary)) == 1,
                _ => false
            };
            if (!names.Any(Matches))
                ctx.ReportDiagnostic(Diagnostic.Create(UnboundMember, location, replace ? "Overwrite" : "Shadow",
                    string.Join(" / ", names), target.ToDisplayString(), replace ? "AM183" : "AM171"));
        }
    }

    private static bool HasInheritedSlot(SymbolAnalysisContext ctx, MemberLookup lookup, AttributeData marker,
        AttributeData role, IMethodSymbol method)
    {
        if (Targets(marker, ctx.Compilation) is not { } targets) return true;
        string name = role.ConstructorArguments.FirstOrDefault().Value as string ?? method.Name;
        foreach (var target in targets)
        {
            var view = lookup.Inspect(target);
            if (!view.Complete) continue;
            var owner = view.Type;
            for (; owner != null; owner = owner.BaseType)
            {
                if (owner.TypeKind == TypeKind.Error) break;
                if (owner.IsGenericType || owner.SpecialType == SpecialType.System_Object) return false;
                var match = owner.GetMembers(name).OfType<IMethodSymbol>().FirstOrDefault(m =>
                    MemberLookup.Signature(m, method.ReturnType, method.Parameters, false));
                if (match == null) continue;
                if (Equal(owner, view.Type) || !(match.IsVirtual || match.IsOverride) || match.IsSealed ||
                    match.IsExtern || match.DeclaredAccessibility == Accessibility.Private) return false;
                break;
            }
            if (owner == null) return false;
        }
        return true;
    }

    private static string? UnsupportedReason(IMethodSymbol method)
    {
        if (method.IsAbstract || method.IsExtern || method.IsVararg) return "Abstract, external or vararg method.";
        if (method.IsAsync || method.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() is
            "System.Runtime.CompilerServices.AsyncStateMachineAttribute" or
            "System.Runtime.CompilerServices.IteratorStateMachineAttribute" or
            "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute")) return "State machine entry point.";
        if (method.ReturnsByRef || method.ReturnsByRefReadonly || InvalidValue(method.ReturnType))
            return "Unsupported return type.";
        var parameter = method.Parameters.FirstOrDefault(p => p.RefKind != RefKind.None || InvalidValue(p.Type));
        return parameter == null ? null : $"Unsupported parameter '{parameter.Name}'.";
    }

    // Roslyn Construct creates a symbol even for invalid constraints. Substitute both
    // method and owner arguments before checking the same CLR constraints as the weaver.
    private static (ITypeParameterSymbol Parameter, ITypeSymbol Argument, string Requirement)? Violation(
        Compilation compilation, IMethodSymbol method)
    {
        ITypeSymbol Substitute(ITypeSymbol type)
        {
            if (type is ITypeParameterSymbol p)
            {
                var args = p.TypeParameterKind == TypeParameterKind.Method ?
                    method.TypeArguments : method.ContainingType.TypeArguments;
                return p.Ordinal < args.Length ? args[p.Ordinal] : type;
            }
            if (type is IArrayTypeSymbol array)
                return compilation.CreateArrayTypeSymbol(Substitute(array.ElementType), array.Rank);
            if (type is INamedTypeSymbol { Arity: > 0, IsUnboundGenericType: false } generic)
                return generic.ConstructedFrom.Construct(generic.TypeArguments.Select(Substitute).ToArray());
            return type;
        }

        foreach (var p in method.TypeParameters)
        {
            var arg = method.TypeArguments[p.Ordinal];
            if (arg.TypeKind == TypeKind.Error) continue;
            if (p.HasReferenceTypeConstraint && !arg.IsReferenceType) return (p, arg, "class");
            if (p.HasValueTypeConstraint && (!arg.IsValueType ||
                arg.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)) return (p, arg, "struct");
            if (p.HasConstructorConstraint && !arg.IsValueType && (arg is not INamedTypeSymbol t || t.IsAbstract ||
                !t.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length == 0)))
                return (p, arg, "new()");
            foreach (var constraint in p.ConstraintTypes)
            {
                var required = Substitute(constraint);
                if (required.TypeKind == TypeKind.Error || MemberLookup.Same(arg, required) ||
                    required.SpecialType == SpecialType.System_Object) continue;
                if (arg is IArrayTypeSymbol && required.SpecialType == SpecialType.System_Array) continue;
                if (arg is INamedTypeSymbol named && named.AllInterfaces.Any(i => MemberLookup.Same(i, required))) continue;
                var parent = arg.BaseType;
                while (parent != null && !MemberLookup.Same(parent, required)) parent = parent.BaseType;
                if (parent == null) return (p, arg, required.ToDisplayString());
            }
        }
        return null;
    }

    private static string? InvalidCall(MemberLookup lookup, AttributeData patch, IMethodSymbol handler,
        DiagnosticDescriptor rule, bool badShape, bool optional)
    {
        bool modify = rule == ArgumentCall;
        bool condition = rule == ConditionCall, change = rule == ReceiverCall;
        var args = patch.ConstructorArguments;
        if (badShape || handler.ReturnsByRef || handler.ReturnsByRefReadonly || InvalidValue(handler.ReturnType) ||
            handler.Parameters.Any(p => p.RefKind != RefKind.None || InvalidValue(p.Type)))
            return "Use a public static synchronous handler with by-value parameters and result.";
        if (args.Length < 3 || args[1].Value is not INamedTypeSymbol owner ||
            args[2].Value is not string name || string.IsNullOrWhiteSpace(name) || name == ".cctor")
            return "Select a declaring type and a method or .ctor.";
        bool create = name == ".ctor";
        bool capture = HasFlag(patch, "CaptureReceiver");
        int index = args.Length == 4 && args[3].Value is int explicitIndex ? explicitIndex : -1;
        var inputs = handler.Parameters;
        if (condition && (create || handler.ReturnType.SpecialType != SpecialType.System_Boolean))
            return "Return bool for a void call or a field write.";
        if (change && (create || owner.IsValueType || inputs.IsEmpty ||
            !MemberLookup.Same(inputs[0].Type, owner) || !MemberLookup.Same(handler.ReturnType, owner)))
            return "Take and return the exact reference receiver type.";
        if ((condition || change) && args.Length == 4)
        {
            bool write = args[3].Value is 1;
            if (args[3].Value is not (0 or 1) || condition && !write ||
                patch.NamedArguments.Any(p => p.Key is "CallParameterTypes" or "CallGenericArguments"))
                return "Check the field access direction and omit call type filters.";
            var fieldView = lookup.Inspect(owner);
            var fields = fieldView.Type.GetMembers(name).OfType<IFieldSymbol>().ToArray();
            if (fields.Length == 0 && (optional || !fieldView.Complete)) return null;
            foreach (var field in fields)
            {
                if (field.IsConst || field.IsReadOnly && write || field.IsStatic && change ||
                    !field.IsStatic && (owner.IsValueType || inputs.IsEmpty || !MemberLookup.Same(inputs[0].Type, owner)))
                    continue;
                if (change && inputs.Length == 1 ||
                    write && inputs.Length == (field.IsStatic ? 1 : 2) && MemberLookup.Same(inputs[^1].Type, field.Type))
                    return null;
            }
            return "Match the instance (if any) and the field value. Check that the field exists and is writable for writes.";
        }
        if (modify && (handler.ReturnsVoid || inputs.Length <= (capture ? 1 : 0) ||
            args.Length == 4 && index < 0 || capture && !MemberLookup.Same(inputs[0].Type, owner)))
            return "Use a non-negative index, a value input and result, and the declaring type for CaptureReceiver.";
        if (modify && capture) inputs = inputs.RemoveAt(0);
        var signature = patch.NamedArguments.FirstOrDefault(p => p.Key == "CallParameterTypes");
        if (signature.Key != null && (signature.Value is not { Kind: TypedConstantKind.Array, IsNull: false } ||
            signature.Value.Values.Any(a => a.Value is not ITypeSymbol))) return "Use non-null types in CallParameterTypes.";
        var generic = patch.NamedArguments.FirstOrDefault(p => p.Key == "CallGenericArguments");
        var types = generic.Key == null ? [] : generic.Value.Values.Select(t => (ITypeSymbol)t.Value!).ToArray();
        var view = lookup.Inspect(owner);
        var methods = view.Methods(name).Where(m => m.Arity == types.Length)
            .Select(m => types.Length == 0 ? m : m.Construct(types)).Where(m => signature.Key == null ||
                m.Parameters.Length == signature.Value.Values.Length && m.Parameters.Zip(signature.Value.Values)
                    .All(pair => MemberLookup.Same(pair.First.Type, (ITypeSymbol)pair.Second.Value!))).ToArray();
        if (methods.Length == 0)
            return optional || !view.Complete ? null : $"No matching call '{owner}.{name}'. Check CallGenericArguments and CallParameterTypes.";

        bool Fits(IMethodSymbol call)
        {
            bool receiver = !create && !call.IsStatic;
            if (call.Parameters.Any(p => p.RefKind != RefKind.None || InvalidValue(p.Type)) ||
                call.ReturnsByRef || call.ReturnsByRefReadonly || call.IsVararg || receiver && owner.IsValueType) return false;
            if (!modify)
            {
                if (condition && !call.ReturnsVoid || change && !receiver) return false;
                if (change && inputs.Length == 1) return true;
                int skip = receiver ? 1 : 0;
                return inputs.Length == call.Parameters.Length + skip &&
                    (condition || change || MemberLookup.Same(handler.ReturnType, create ? owner : call.ReturnType)) &&
                    (!receiver || MemberLookup.Same(inputs[0].Type, owner)) &&
                    inputs.Skip(skip).Zip(call.Parameters).All(pair => MemberLookup.Same(pair.First.Type, pair.Second.Type));
            }
            if (capture && !receiver) return false;
            bool Selected(IParameterSymbol p) => MemberLookup.Same(p.Type, handler.ReturnType);
            return (index < 0 ? call.Parameters.Count(Selected) == 1 :
                index < call.Parameters.Length && Selected(call.Parameters[index])) &&
                (inputs.Length == 1 && Selected(inputs[0]) || inputs.Length == call.Parameters.Length &&
                    inputs.Zip(call.Parameters).All(pair => MemberLookup.Same(pair.First.Type, pair.Second.Type)));
        }
        // The compiler cannot tell which overloads actually appear in the selected IL.
        if (methods.Any(Fits) || !view.Complete) return null;
        if (condition) return "Use a void call with all inputs, including the receiver for instance calls. " + MemberLookup.Candidates(methods);
        if (change) return "Choose an instance call and supply the receiver plus all or no inputs. " + MemberLookup.Candidates(methods);
        return (modify ? "Choose a zero-based argument index. Match its type or supply every input. " :
            "Match the result and every input. Put the instance receiver first. ") + MemberLookup.Candidates(methods);
    }
}
