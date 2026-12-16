using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

public enum MemberKind
{
    ShadowField, ShadowMethod, UniqueField, UniqueMethod, Handler, InterfaceMethod, Overwrite,
    UniqueProperty, UniqueEvent, NestedType, VirtualOverride, Intrinsic, IntrinsicDisplace
}

/// <summary>A declaration and its final binding in the host. Method shadows include the original body hash.</summary>
public sealed record MemberReport(string Mod, string Id, MemberKind Kind, string Source,
    string TargetAssembly, string TargetType, string Name, bool IsStatic, bool IsReadOnly, string? BodySha256)
{
    [JsonRequired] public ShadowBinding? Shadow { get; init; }
    [JsonRequired] public UniqueBinding? Unique { get; init; }
    public string? TargetMethod { get; init; }
    public bool HasInitializer { get; init; }
}

internal static partial class Planner
{
    internal static string MemberKey(string source, string target) =>
        target.Contains('<') ? source + "\0" + target : source;

    internal static string GeneratedName(string id, string signature, string name, int suffix = 0)
    {
        // Independent of input order, paths, timestamps and metadata tokens.
        string key = id + "\0" + signature;
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 12));
        return $"<>Astra_{hash}_{name}" + (suffix == 0 ? "" : FormattableString.Invariant($"_{suffix}"));
    }

    private static bool Declaration(CustomAttribute a) =>
        Is<ShadowAttribute>(a) || Is<UniqueAttribute>(a) || Is<OverwriteAttribute>(a) ||
        Is<VirtualOverrideAttribute>(a) || Is<IntrinsicAttribute>(a);
    private static bool Automatic(TypeDefinition type) =>
        type.CustomAttributes.Any(a => IsMixin(a) && Option<bool>(a, "AutoMerge"));

    private static bool HasMemberDeclarations(TypeDefinition type) =>
        Automatic(type) || type.CustomAttributes.Any(Is<MixinInterfaceAttribute>) || type.Fields.Any(f => f.CustomAttributes.Any(Declaration)) ||
        type.Properties.Any(p => p.CustomAttributes.Any(Declaration)) || type.Events.Any(e => e.CustomAttributes.Any(Declaration)) ||
        type.Methods.Any(m => m.CustomAttributes.Any(Declaration));

    // One donor class per plan. Resolve against the original definitions only. A shadow
    // cannot accidentally bind to a member another mod is about to introduce.
    internal sealed partial class MemberPlan
    {
        private readonly AssemblyGraph _graph;
        private readonly TargetClass _application;
        private readonly string _id;
        private readonly TypeDefinition _source, _target;
        private readonly bool _automatic;
        private readonly Dictionary<FieldDefinition, FieldDefinition> _fields = [];
        private readonly Dictionary<MethodDefinition, MethodDefinition> _methods = [];
        private readonly List<(FieldDefinition Field, string Name)> _newFields = [];
        private readonly List<(MethodDefinition Method, string Name)> _newMethods = [];
        private readonly Dictionary<MethodDefinition, MethodDefinition> _replacements = [];
        public List<MemberReport> Reports { get; } = [];
        public TypeDefinition Source => _source;
        public TypeDefinition Target => _target;
        public string Id => _id;
        public int Priority { get; }
        public IEnumerable<MethodDefinition> EntryPoints => _replacements.Keys.Concat(_slots.Keys).Concat(_overrides.Keys)
            .Concat(Initializers.Select(i => i.Constructor));
        public IEnumerable<MethodDefinition> Overwrites => _replacements.Values;
        public IEnumerable<KeyValuePair<MethodDefinition, MethodDefinition>> Replacements => _replacements.Concat(
            _intrinsics.Where(p => p.Value.Backup != null).Select(p => KeyValuePair.Create(p.Key, p.Value.Original!)));
        public MethodReference Callee(MethodDefinition handler) => _application.Closed is { } closed
            ? GenericTypes.On(_methods[handler], closed) : _methods[handler];

        public MemberPlan(string id, int priority, TypeDefinition source, TargetClass application, HashSet<(TypeDefinition, string)> reserved, AssemblyGraph graph)
        {
            _graph = graph;
            _id = id;
            Priority = priority;
            _source = source;
            _automatic = Automatic(source);
            _application = application;
            var target = _target = application.Definition;
            if (application.Closed != null && (source.CustomAttributes.Any(Is<MixinInterfaceAttribute>) ||
                source.HasProperties || source.HasEvents ||
                source.Fields.Any(f => !f.CustomAttributes.Any(Is<ShadowAttribute>)) ||
                source.Methods.Any(m => m.CustomAttributes.Any(a => Is<OverwriteAttribute>(a) || Is<VirtualOverrideAttribute>(a)))))
                throw Error("AM333", source, "Closed targets support declared shadows, handlers and unique methods only.");
            bool expose = source.CustomAttributes.Any(Is<MixinInterfaceAttribute>);
            if (source.BaseType?.FullName != "System.Object" || !expose && source.HasInterfaces || source.HasNestedTypes && !_automatic)
                throw Error("AM170", source, "Use a plain class without a custom base. Nested helpers and closures require AutoMerge. " +
                    "Interfaces require MixinInterface.");
            if (source.HasNestedTypes) PlanNested(reserved);
            if (expose) BindInterfaces();

            (string Name, UniqueBinding? Binding) Reserve(MemberReference member, CustomAttribute? role, bool isolate = false)
            {
                var unique = role != null ? ReadUnique(member, role) :
                    isolate ? new UniqueBinding(member.Name, UniqueConflict.Isolate, false, false, 0) : null;
                for (int suffix = 0; ; suffix++)
                {
                    string name = GeneratedName(id, MemberKey(SourceName(member), application.Name), member.Name, suffix);
                    if (!target.Fields.Any(f => f.Name == name) && !target.Methods.Any(m => m.Name == name) &&
                        !target.Properties.Any(p => p.Name == name) && !target.Events.Any(e => e.Name == name) &&
                        reserved.Add((target, name)))
                        return (name, unique == null ? null : unique with { Suffix = suffix });
                    if (unique is null or { Conflict: UniqueConflict.Isolate })
                        throw Error("AM174", member, $"Generated name '{name}' already exists. Change the mixin Id.");
                    // Rename can fall back to a suffixed name. Error only needs the
                    // reservation until the whole batch can decide whether the original is free.
                }
            }

            void Report(MemberReference member, MemberKind kind, string name, bool isStatic,
                bool readOnly = false, MethodDefinition? original = null, ShadowBinding? shadow = null, UniqueBinding? unique = null) =>
                Reports.Add(new(source.Module.Assembly.Name.Name, id, kind, SourceName(member),
                    target.Module.Assembly.Name.Name, application.Name, name, isStatic, readOnly,
                    original == null ? null : TargetFingerprint.Capture(original, []).BodySha256)
                { TargetMethod = original == null ? null : BoundSignature(original), Shadow = shadow, Unique = unique });

            foreach (var part in BindAssociatedMembers())
            {
                var (name, binding) = Reserve(part.Member, part.Marker, isolate: true);
                _newAssociated.Add((part.Member, name));
                Report(part.Member, part.Member is PropertyDefinition ? MemberKind.UniqueProperty : MemberKind.UniqueEvent,
                    name, part.Static, unique: binding);
            }

            foreach (var field in source.Fields)
            {
                bool implicitStorage = _storage.Contains(field);
                var role = Role(field, field.CustomAttributes, implicitStorage);
                if (field.IsLiteral || field.HasMarshalInfo || !SafeType(field.FieldType) ||
                    field.CustomAttributes.Any(a => a.AttributeType.FullName == "System.ThreadStaticAttribute"))
                    throw Error("AM170", field, "Expected a normal managed field.");
                CheckType(field.FieldType, field);
                if (role != null && Is<ShadowAttribute>(role))
                {
                    var (actual, binding) = BindShadowField(field, role);
                    _fields.Add(field, actual);
                    Report(field, MemberKind.ShadowField, actual.Name, field.IsStatic, actual.IsInitOnly, shadow: binding);
                }
                else
                {
                    if (!field.IsStatic && (!target.IsAutoLayout || target.IsAbstract && target.IsSealed))
                        throw Error("AM170", field, "Instance fields require a non-static auto-layout host.");
                    var (name, unique) = Reserve(field, role, isolate: true);
                    _newFields.Add((field, name));
                    Report(field, MemberKind.UniqueField, name, field.IsStatic, field.IsInitOnly, unique: unique);
                }
            }

            foreach (var method in source.Methods.Where(m => !m.IsConstructor))
            {
                bool handler = method.CustomAttributes.Any(IsHandler);
                bool implementation = _slots.ContainsKey(method);
                bool accessor = _accessors.Contains(method);
                bool intrinsic = method.CustomAttributes.Any(Is<IntrinsicAttribute>);
                if (intrinsic && (!implementation || accessor || handler || method.IsSpecialName))
                    throw Error("AM345", method, "Intrinsic requires one ordinary MixinInterface method.");
                if (handler && (implementation || accessor))
                    throw Error("AM181", method, "An interface implementation or accessor cannot also be a hook.");
                var role = Role(method, method.CustomAttributes, handler || implementation && !intrinsic || accessor);
                bool helper = method.HasGenericParameters && !handler && !implementation && !accessor &&
                    (role == null || Is<UniqueAttribute>(role));
                if (helper) CheckHelper(method);
                bool SupportedType(TypeReference t) => helper ? HelperType(t, method) : SafeType(t);
                if (method.IsSpecialName && !implementation && !accessor || method.HasGenericParameters && !helper ||
                    method.IsPInvokeImpl || method.CallingConvention != (helper ? MethodCallingConvention.Generic : MethodCallingConvention.Default) ||
                    IsStateMachine(method) || method.IsSynchronized || !SupportedType(method.ReturnType) ||
                    method.Parameters.Any(p => !SupportedType(handler && p.ParameterType is ByReferenceType byRef
                        ? byRef.ElementType : p.ParameterType) &&
                        !(handler && p == method.Parameters[^1] && method.CustomAttributes.Any(a => Is<InjectAttribute>(a) || Is<SurrogateAttribute>(a)) &&
                          CallbackType(p.ParameterType, out bool stack, out _) && stack)) ||
                    method.CustomAttributes.Any(a => a.AttributeType.FullName ==
                        "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute"))
                    throw Error("AM170", method, "Use ordinary synchronous managed methods. Only Unique helpers may declare type parameters.");
                CheckType(method.ReturnType, method);
                foreach (var p in method.Parameters) CheckType(p.ParameterType, method);
                if (role != null && Is<VirtualOverrideAttribute>(role))
                {
                    var (parent, binding) = BindOverride(method, role);
                    _overrides.Add(method, parent);
                    _newMethods.Add((method, parent.Name));
                    Report(method, MemberKind.VirtualOverride, parent.Name, false, original: parent, shadow: binding);
                }
                else if (intrinsic)
                {
                    var (name, _) = Reserve(method, null);
                    var binding = BindIntrinsic(method, role!, name, reserved);
                    _intrinsics.Add(method, binding);
                    _newMethods.Add((method, name));
                    Report(method, binding.Backup == null ? MemberKind.Intrinsic : MemberKind.IntrinsicDisplace,
                        name, false, original: binding.Original);
                }
                else if (role != null && (Is<ShadowAttribute>(role) || Is<OverwriteAttribute>(role)))
                {
                    bool replace = Is<OverwriteAttribute>(role);
                    string code = replace ? "AM183" : "AM171";
                    if (replace && (!method.HasBody || method.IsAbstract || method.IsVirtual))
                        throw Error(code, method, "Overwrite requires a non-virtual implementation with a managed body.");
                    if (!replace && !method.IsAbstract && !ThrowStub(method))
                        throw Error("AM170", method, "Declare a Shadow method abstract or throw new NotSupportedException() in its stub.");
                    if (replace)
                    {
                        string name = BoundName(method, role, code);
                        var matches = target.Methods.Where(m => m.Name == name && m.IsStatic == method.IsStatic &&
                            !m.IsSpecialName && !m.IsSynchronized && !m.IsRuntimeSpecialName &&
                            CompatibleMethod(m, method)).ToArray();
                        if (matches.Length != 1)
                            throw Error(code, method, $"Expected one ordinary directly declared method '{name}' with matching signature and staticness, found {matches.Length}.");
                        _methods.Add(method, matches[0]);
                        _replacements.Add(method, matches[0]);
                        Report(method, MemberKind.Overwrite, name, method.IsStatic, original: matches[0]);
                    }
                    else
                    {
                        var (actual, binding) = BindShadowMethod(method, role);
                        _methods.Add(method, actual);
                        Report(method, MemberKind.ShadowMethod, actual.Name, method.IsStatic, original: actual, shadow: binding);
                    }
                }
                else
                {
                    if (!method.HasBody || method.IsVirtual && !implementation || method.IsAbstract ||
                        !method.IsStatic && target.IsAbstract && target.IsSealed)
                        throw Error("AM170", method, "Merged methods need non-virtual IL bodies and a compatible host.");
                    var (name, unique) = Reserve(method, role, !implementation && !handler);
                    _newMethods.Add((method, name));
                    var kind = implementation ? MemberKind.InterfaceMethod :
                        handler ? MemberKind.Handler : MemberKind.UniqueMethod;
                    Report(method, kind, name, method.IsStatic, unique: unique);
                }
            }

            ValidateNested();
            foreach (var ctor in source.Methods.Where(m => m.IsConstructor)) ReadInitializer(ctor);
            foreach (var (method, _) in _newMethods) CheckBody(method);
            foreach (var method in _replacements.Keys) CheckBody(method);
            foreach (var (method, parent) in _overrides) CheckOriginalCalls(method, parent, parent.Name, false);
            foreach (var (method, binding) in _intrinsics)
                if (binding.Original == null || binding.Backup != null)
                    CheckOriginalCalls(method, binding.Original, binding.Name, true);
            if (expose) DescribeInterfaces();
        }

        public void RemoveInactiveHandlers(HashSet<MethodDefinition> active)
        {
            var inactive = _newMethods.Where(m => m.Method.CustomAttributes.Any(IsHandler) && !active.Contains(m.Method))
                .Select(m => m.Method).ToHashSet();
            if (inactive.Count == 0) return;
            _newMethods.RemoveAll(m => inactive.Contains(m.Method));
            var skippedNames = inactive.Select(m => m.FullName).ToHashSet(StringComparer.Ordinal);
            Reports.RemoveAll(m => m.Kind == MemberKind.Handler && skippedNames.Contains(m.Source));
            foreach (var method in _newMethods.Select(m => m.Method).Concat(EntryPoints)
                         .Concat(_nested.Keys.SelectMany(t => t.Methods)).Distinct())
                foreach (var instruction in method.Body.Instructions)
                    if (instruction.Operand is MethodDefinition callee && inactive.Contains(callee))
                        throw Error("AM173", method, $"Cannot call skipped handler '{callee.FullName}'. Extract a Unique helper.");
        }

        private MixinException Error(string code, MemberReference member, string message) =>
            new(code, $"{_id} / {member.FullName} -> {_target.FullName}: {message}");

        private static bool ThrowStub(MethodDefinition method) =>
            method.HasBody && !method.Body.HasExceptionHandlers &&
            method.Body.Instructions.Where(i => i.OpCode != OpCodes.Nop).ToArray() is
                [
                {
                    OpCode.Code: Code.Newobj, Operand: MethodReference
                    {
                        HasParameters: false,
                        DeclaringType.FullName: "System.NotSupportedException" or "System.NotImplementedException"
                    }
                },
                { OpCode.Code: Code.Throw }];

        private CustomAttribute? Role(MemberReference member, IEnumerable<CustomAttribute> attributes, bool implicitRole)
        {
            var declarations = attributes.Where(Declaration).ToArray();
            if (_automatic && declarations.Length == 0 &&
                member is FieldDefinition { IsPrivate: true } or MethodDefinition { IsPrivate: true })
                return null;
            if (declarations.Length != (implicitRole ? 0 : 1))
                throw Error("AM170", member, "Choose one role. Use [Unique] or AutoMerge = true for private helpers. Interface slots and hooks already have a role.");
            return declarations.Length == 0 ? null : _graph.Selector(_target, declarations[0]);
        }

        private string BoundName(MemberReference member, CustomAttribute attribute, string code)
        {
            string name = attribute.ConstructorArguments[0].Value as string ?? member.Name;
            if (string.IsNullOrWhiteSpace(name)) throw Error(code, member, "Empty target name.");
            return name;
        }
    }
}
