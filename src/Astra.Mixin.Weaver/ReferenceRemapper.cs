using Astra.Mixin.Mapping;
using Mono.Cecil;

namespace Astra.Mixin.Weaver;

// Resolve every destination against the original host graph first. Keep source identities
// intact until all selector strings and MemberRefs have been interpreted.
internal sealed partial class ReferenceRemapper
{
    private readonly Dictionary<(string, string), MapType> _types;
    private readonly Dictionary<MapType, TypeDefinition> _destinations = [];
    private readonly HashSet<TypeReference> _references = [];
    private readonly HashSet<MemberReference> _members = [];
    private readonly AssemblyGraph _graph;
    private readonly string _mod;
    public List<RefmapEntry> Entries { get; } = [];

    private MixinException Error(string code, string reason) => new(code, $"{_mod}: {reason}");

    public ReferenceRemapper(AssemblyGraph graph, MapDocument map)
    {
        _graph = graph;
        _mod = map.Mod;
        _types = map.Types.ToDictionary(t => (t.Assembly, t.Source));
        foreach (var t in map.Types)
        {
            string source = $"[{t.Assembly}]{t.Source}", target = $"[{t.Assembly}]{t.Target}";
            if (!graph.Hosts.TryGetValue(t.Assembly, out var assembly) || assembly.Name.Name != t.Assembly ||
                assembly.MainModule.GetType(t.Target.Replace('+', '/')) is not { } type || type.HasGenericParameters ||
                type.IsInterface || type.IsValueType)
                throw Error("AM292", $"Expected a non-generic host class for {source} -> {target}.");
            _destinations.Add(t, type);
            Entries.Add(new("Type", source, target));
            foreach (var field in t.Fields)
            {
                var value = Translate(field.Type);
                string prefix = field.Static ? "static " : "instance ";
                var row = new RefmapEntry("Field", $"{prefix}{field.Type} {source}::{field.Source}",
                    $"{prefix}{value} {target}::{field.Target}");
                if (type.Fields.Count(f => f.Name == field.Target && f.IsStatic == field.Static && !f.IsLiteral &&
                        Clr(f.FieldType) == value) != 1)
                    throw Error("AM293", $"Field mapping no longer matches: {row.Source} -> {row.Target}.");
                Entries.Add(row);
            }
            var signatures = new HashSet<string>(StringComparer.Ordinal);
            foreach (var method in t.Methods)
            {
                var parameters = method.Parameters.Select(Translate).ToArray();
                var result = Translate(method.Returns);
                string prefix = method.Static ? "static " : "instance ";
                var row = new RefmapEntry("Method",
                    $"{prefix}{method.Returns} {source}::{MapDocument.Key(method.Source, method.Parameters)}",
                    $"{prefix}{result} {target}::{MapDocument.Key(method.Target, parameters)}");
                if (!signatures.Add(MapDocument.Key(method.Target, parameters)) ||
                    type.Methods.Count(m => m.Name == method.Target && !m.HasGenericParameters && !m.IsConstructor &&
                        m.IsStatic == method.Static && Clr(m.ReturnType) == result &&
                        parameters.SequenceEqual(m.Parameters.Select(p => Clr(p.ParameterType)))) != 1)
                    throw Error("AM293", $"Method mapping no longer matches: {row.Source} -> {row.Target}.");
                Entries.Add(row);
            }
        }
    }

    private static string Scope(TypeReference t) => t.Scope is ModuleDefinition module ? module.Assembly.Name.Name : t.Scope.Name;
    private static string MetadataName(TypeReference t) => t.FullName.Replace('/', '+');
    private static string Clr(TypeReference t) => t is ArrayType { IsVector: true } array ? Clr(array.ElementType) + "[]" :
        AssemblyGraph.IsFramework(Scope(t)) && t.FullName.StartsWith("System.", StringComparison.Ordinal) ?
            MetadataName(t) : $"[{Scope(t)}]{MetadataName(t)}";

    private string Translate(string name)
    {
        if (!name.StartsWith('[')) return name;
        int stop = name.IndexOf(']');
        string assembly = name[1..stop], element = name[(stop + 1)..];
        int length = element.IndexOf('[');
        if (length == -1) length = element.Length;
        return _types.TryGetValue((assembly, element[..length]), out var mapped) ?
            $"[{assembly}]{mapped.Target}{element[length..]}" : name;
    }

    private MapType? Lookup(TypeReference? t) => t == null || t is TypeSpecification or TypeDefinition ||
        t.Scope == null ? null : _types.GetValueOrDefault((Scope(t), MetadataName(t)));

    private void Track(TypeReference? type)
    {
        if (type == null || type is TypeDefinition || !_references.Add(type)) return;
        if (type is GenericInstanceType generic)
            foreach (var argument in generic.GenericArguments) Track(argument);
        if (type is TypeSpecification spec) Track(spec.ElementType);
        Track(type.DeclaringType);
    }

    private void Reference(MemberReference member)
    {
        if (member is TypeReference type) { Track(type); return; }
        if (member is MethodDefinition or FieldDefinition || !_members.Add(member)) return;
        if (member is GenericInstanceMethod generic)
        {
            foreach (var arg in generic.GenericArguments) Track(arg);
            Reference(generic.ElementMethod);
            return;
        }
        Track(member.DeclaringType);
        var map = Lookup(member.DeclaringType);
        if (member is FieldReference field)
        {
            Track(field.FieldType);
            if (map?.Fields.SingleOrDefault(f => f.Source == member.Name) is not { } found) return;
            if (found.Type != Clr(field.FieldType))
                throw Error("AM295", $"Field type disagrees with development reference {field.FullName}.");
            field.Name = found.Target;
        }
        if (member is MethodReference call)
        {
            Track(call.ReturnType);
            foreach (var p in call.Parameters) Track(p.ParameterType);
            if (map == null || !map.Methods.Any(m => m.Source == member.Name)) return;
            var match = map.Methods.SingleOrDefault(m => m.Source == call.Name && m.Static == !call.HasThis &&
                Clr(call.ReturnType) == m.Returns && m.Parameters.SequenceEqual(call.Parameters.Select(p => Clr(p.ParameterType))));
            if (match == null || call.HasGenericParameters)
                throw Error("AM295", $"Method signature disagrees with development reference {call.FullName}.");
            call.Name = match.Target;
        }
    }

    private void AttributeTypes(ICustomAttributeProvider provider)
    {
        void Visit(CustomAttributeArgument arg)
        {
            if (arg.Value is TypeReference t) Track(t);
            if (arg.Value is CustomAttributeArgument nested) Visit(nested);
            if (arg.Value is CustomAttributeArgument[] array)
                foreach (var child in array) Visit(child);
        }
        foreach (var attr in provider.CustomAttributes)
        {
            foreach (var arg in attr.ConstructorArguments) Visit(arg);
            foreach (var p in attr.Properties) Visit(p.Argument);
            foreach (var f in attr.Fields) Visit(f.Argument);
        }
    }

    public void Rewrite(ModuleDefinition module)
    {
        foreach (var type in module.GetTypes()) RewriteSelectors(type);
        AttributeTypes(module.Assembly);
        AttributeTypes(module);
        foreach (var type in module.GetTypes())
        {
            AttributeTypes(type);
            Track(type.BaseType);
            foreach (var contract in type.Interfaces) Track(contract.InterfaceType);
            foreach (var field in type.Fields) { Track(field.FieldType); AttributeTypes(field); }
            foreach (var p in type.Properties) { Track(p.PropertyType); AttributeTypes(p); }
            foreach (var e in type.Events) { Track(e.EventType); AttributeTypes(e); }
            foreach (var method in type.Methods)
            {
                AttributeTypes(method);
                AttributeTypes(method.MethodReturnType);
                Track(method.ReturnType);
                foreach (var p in method.Parameters) { Track(p.ParameterType); AttributeTypes(p); }
                foreach (var implementation in method.Overrides) Reference(implementation);
                if (!method.HasBody) continue;
                foreach (var v in method.Body.Variables) Track(v.VariableType);
                foreach (var h in method.Body.ExceptionHandlers) Track(h.CatchType);
                foreach (var instruction in method.Body.Instructions)
                    if (instruction.Operand is MemberReference member) Reference(member);
            }
        }
        foreach (var t in module.GetTypeReferences()) Track(t);
        // Stage renames before writing any of them. This permits A -> B and B -> A in one map.
        var changes = _references.Select(t => (Type: t, Map: Lookup(t))).Where(x => x.Map != null).ToArray();
        foreach (var (reference, mapping) in changes)
        {
            var target = mapping!.Target;
            int split = target.LastIndexOf(reference.IsNested ? '+' : '.');
            reference.Namespace = split < 0 || reference.IsNested ? "" : target[..split];
            reference.Name = target[(split + 1)..];
        }
    }
}
