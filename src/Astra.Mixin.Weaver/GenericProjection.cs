using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace Astra.Mixin.Weaver;

/// <summary>Exact instantiation routed to a private helper. Definition is the original open signature.</summary>
public sealed record GenericBindingReport(string Definition, string[] TypeArguments, string[] MethodArguments, string Helper)
{
    internal string ExpectedHelper(string target) => Planner.GeneratedName(Definition,
        string.Join("\0", TypeArguments) + "\0::\0" + string.Join("\0", MethodArguments) + "\0" + target, "closed");

    internal bool Matches(SelectionReport selection)
    {
        static bool Valid(string value) => !string.IsNullOrWhiteSpace(value) && value.StartsWith('[') &&
            value.IndexOf(']') > 1 && value.IndexOf(']') < value.Length - 1;
        static string Suffix(string[] args) => args.Length == 0 ? "" :
            "<" + string.Join(",", args.Select(a => a[(a.IndexOf(']') + 1)..])) + ">";
        if (TypeArguments.Length + MethodArguments.Length == 0 ||
            !TypeArguments.All(Valid) || !MethodArguments.All(Valid)) return false;
        var owner = Suffix(TypeArguments);
        var method = Suffix(MethodArguments);
        return selection.TargetType.EndsWith(owner, StringComparison.Ordinal) &&
            selection.Method.EndsWith(method, StringComparison.Ordinal) &&
            Definition.Contains($" {selection.TargetType[..^owner.Length]}::{selection.Method[..^method.Length]}(", StringComparison.Ordinal) &&
            Helper == ExpectedHelper(selection.Target!);
    }
}

// Keep the original MethodDef as the fallback for every unselected instantiation.
// A plan owns one concrete body per binding, shared by all of its hooks.
internal sealed class GenericProjection
{
    public MethodDefinition Original { get; }
    public MethodDefinition Method { get; }
    public TargetClass Owner { get; }
    public string Name { get; }
    public GenericBindingReport Report { get; }
    private readonly TypeReference[] _arguments;

    public bool SameArguments(TypeReference[] args) => args.Length == _arguments.Length &&
        args.Zip(_arguments).All(p => Planner.Matches(p.First, p.Second));

    public GenericProjection(MethodDefinition original, TargetClass owner, TypeReference[] arguments, string display)
    {
        Original = original;
        Owner = owner;
        _arguments = arguments;
        GenericTypes.CheckConstraints(original.GenericParameters, arguments, owner.Arguments, arguments);
        TypeReference Map(TypeReference type) => GenericTypes.Substitute(type, owner.Arguments, arguments);
        Method = new MethodDefinition(original.Name, MethodAttributes.Private | MethodAttributes.HideBySig, Map(original.ReturnType))
        {
            DeclaringType = original.DeclaringType,
            IsStatic = original.IsStatic,
            HasThis = original.HasThis
        };
        foreach (var p in original.Parameters)
            Method.Parameters.Add(new ParameterDefinition(p.Name, ParameterAttributes.None, Map(p.ParameterType)));

        Name = Method.FullName.Replace($" {original.DeclaringType.FullName}::{original.Name}(",
            $" {owner.Name}::{display}(", StringComparison.Ordinal);
        var binding = new GenericBindingReport(original.FullName, owner.Arguments.Select(TargetFingerprint.TypeName).ToArray(),
            arguments.Select(TargetFingerprint.TypeName).ToArray(), "");
        Report = binding with { Helper = binding.ExpectedHelper(Name) };
        if (original.DeclaringType.Methods.Any(m => m.Name == Report.Helper))
            throw new MixinException("AM333", $"Reserved helper '{Report.Helper}' already exists on {owner.Name}.");

        TypeReference Declaring(TypeReference type) => type == owner.Definition ? owner.Receiver : Map(type);
        MethodReference Rebind(MethodReference reference)
        {
            if (reference is GenericInstanceMethod spec)
            {
                var instance = new GenericInstanceMethod(Rebind(spec.ElementMethod));
                foreach (var arg in spec.GenericArguments) instance.GenericArguments.Add(Map(arg));
                return instance;
            }
            var declaring = Declaring(reference.DeclaringType);
            return declaring == reference.DeclaringType ? reference : GenericTypes.On(reference, declaring);
        }
        BodyCopy.Copy(original, Method, Map, operand => operand switch
        {
            MethodReference call => Rebind(call),
            FieldReference field => new FieldReference(field.Name, field.FieldType, Declaring(field.DeclaringType)),
            TypeReference type => Map(type),
            CallSite => throw new MixinException("AM333", $"Indirect call in '{Name}' is unsupported."),
            _ => operand
        });
    }

    public static void Install(IEnumerable<Hook> hooks)
    {
        foreach (var group in hooks.Select(h => h.Info.Projection).OfType<GenericProjection>()
            .Distinct().GroupBy(p => p.Original))
        {
            var body = group.Key.Body;
            body.SimplifyMacros();
            var entry = body.Instructions[0];
            foreach (var projection in group.OrderBy(p => p.Name, StringComparer.Ordinal))
                projection.Publish(entry);
            body.OptimizeMacros();
        }
    }

    // The CLR type of 'this' inside Box<T> is Box<!0>, even after an equality
    // test. Give the helper an explicit Box<int> parameter so its body verifies.
    private MethodReference PublishHelper()
    {
        if (Owner.Closed != null && Method.HasThis)
        {
            var body = Method.Body;
            body.SimplifyMacros();
            var receiver = new ParameterDefinition("self", ParameterAttributes.None, Owner.Closed);
            foreach (var i in body.Instructions)
                if (i.Operand == body.ThisParameter) i.Operand = receiver;
            Method.IsStatic = true;
            Method.HasThis = false;
            Method.Parameters.Insert(0, receiver);
            body.OptimizeMacros();
        }
        Method.Name = Report.Helper;
        Owner.Definition.Methods.Add(Method);
        return Owner.Closed == null ? Method : GenericTypes.On(Method, Owner.Closed);
    }

    private void Publish(Instruction entry)
    {
        var helper = PublishHelper();
        var il = Original.Body.GetILProcessor();
        var getType = Original.Module.ImportReference(typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle))!);
        var next = il.Create(OpCodes.Nop);
        void Emit(Instruction instruction) => il.InsertBefore(entry, instruction);
        void Guard(GenericParameter parameter, TypeReference actual)
        {
            Emit(il.Create(OpCodes.Ldtoken, parameter));
            Emit(il.Create(OpCodes.Call, getType));
            Emit(il.Create(OpCodes.Ldtoken, actual));
            Emit(il.Create(OpCodes.Call, getType));
            Emit(il.Create(OpCodes.Bne_Un, next));
        }
        void ConvertValue(TypeReference from, TypeReference to)
        {
            if (!from.ContainsGenericParameter && !to.ContainsGenericParameter) return;
            if (from.IsValueType || from.IsGenericParameter) Emit(il.Create(OpCodes.Box, from));
            Emit(il.Create(to.IsValueType || to.IsGenericParameter ? OpCodes.Unbox_Any : OpCodes.Castclass, to));
        }
        foreach (var p in Owner.Definition.GenericParameters) Guard(p, Owner.Arguments[p.Position]);
        foreach (var p in Original.GenericParameters) Guard(p, _arguments[p.Position]);
        if (Original.HasThis)
        {
            Emit(il.Create(OpCodes.Ldarg_0));
            if (Owner.Closed != null) Emit(il.Create(OpCodes.Castclass, Owner.Closed));
        }
        int skip = Original.HasThis && Method.IsStatic ? 1 : 0;
        foreach (var p in Original.Parameters)
        {
            Emit(il.Create(OpCodes.Ldarg, p));
            ConvertValue(p.ParameterType, Method.Parameters[p.Index + skip].ParameterType);
        }
        Emit(il.Create(OpCodes.Call, helper));
        ConvertValue(Method.ReturnType, Original.ReturnType);
        Emit(il.Create(OpCodes.Ret));
        Emit(next);
    }
}
