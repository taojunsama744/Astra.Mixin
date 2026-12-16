using Mono.Cecil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    // Explicit C# implementations put the interface name before get_/set_/add_/remove_.
    internal static string AccessorName(string name, string prefix) => name.Insert(name.LastIndexOf('.') + 1, prefix);

    private static bool GeneratedStorage(FieldDefinition field) => field.IsPrivate &&
        field.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.CompilerGeneratedAttribute");

    internal sealed partial class MemberPlan
    {
        private readonly HashSet<FieldDefinition> _storage = [];
        private readonly HashSet<MethodDefinition> _accessors = [];
        private readonly List<(MemberReference Member, string Name)> _newAssociated = [];

        // An event and its field have the same CLR name and type. Give the metadata row
        // a distinct identity while retaining the real field and method names in the plan.
        internal static string SourceName(MemberReference member) => member switch
        {
            PropertyDefinition p => $"property {p.PropertyType.FullName} {p.DeclaringType.FullName}::{p.Name}",
            EventDefinition e => $"event {e.EventType.FullName} {e.DeclaringType.FullName}::{e.Name}",
            // Cecil's FullName omits method arity, even for overloads distinguished only by arity.
            MethodDefinition { HasGenericParameters: true } m =>
                m.FullName.Insert(m.FullName.IndexOf('('), $"<{string.Join(",", m.GenericParameters.Select(p => p.Name))}>"),
            _ => member.FullName
        };

        private sealed record Associated(MemberReference Member, CustomAttribute? Marker, bool Static);

        private IEnumerable<Associated> BindAssociatedMembers()
        {
            if (!_source.HasProperties && !_source.HasEvents) yield break;
            var storage = _source.Fields.Where(GeneratedStorage)
                .ToLookup(f => f.Name, StringComparer.Ordinal);
            foreach (var property in _source.Properties)
            {
                var get = property.GetMethod;
                var set = property.SetMethod;
                string backing = $"<{property.Name}>k__BackingField";
                // An existing interface implementation (including an indexer) already
                // dispatches through its slots. Preserve the 1.0 method-only projection.
                if (!property.CustomAttributes.Any(Declaration) && (get != null || set != null) &&
                    (get == null || _slots.ContainsKey(get)) && (set == null || _slots.ContainsKey(set)) &&
                    !storage[backing].Any(f => !f.CustomAttributes.Any(Declaration)))
                    continue;
                if (property.HasParameters || property.HasOtherMethods || property.HasConstant ||
                    property.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.RequiredMemberAttribute") ||
                    get == null && set == null || get != null && (!get.IsGetter || get.HasParameters ||
                        get.Name != AccessorName(property.Name, "get_") || !Matches(get.ReturnType, property.PropertyType)) ||
                    set != null && (!set.IsSetter || set.Name != AccessorName(property.Name, "set_") || !Writer(set, property.PropertyType)))
                    throw Error("AM341", property, "Use an ordinary by-value property without index parameters, required or init-only setters.");
                yield return Associate(property, property.PropertyType, storage[backing], get, set);
            }
            foreach (var ev in _source.Events)
            {
                if (ev.AddMethod is not { IsAddOn: true } add || ev.RemoveMethod is not { IsRemoveOn: true } remove ||
                    ev.HasOtherMethods || ev.InvokeMethod != null || !Writer(add, ev.EventType) || !Writer(remove, ev.EventType) ||
                    add.Name != AccessorName(ev.Name, "add_") || remove.Name != AccessorName(ev.Name, "remove_") ||
                    ev.EventType.Resolve()?.BaseType?.FullName != "System.MulticastDelegate")
                    throw Error("AM341", ev, "Use an event with a visible delegate and matching add/remove accessors.");
                yield return Associate(ev, ev.EventType, storage[ev.Name], add, remove);
            }

            static bool Writer(MethodDefinition method, TypeReference type) =>
                method.ReturnType.MetadataType == MetadataType.Void && method.Parameters.Count == 1 &&
                Matches(method.Parameters[0].ParameterType, type);
        }

        private Associated Associate(MemberReference member, TypeReference type, IEnumerable<FieldDefinition> storage,
            MethodDefinition? first, MethodDefinition? second)
        {
            var methods = new[] { first, second }.OfType<MethodDefinition>().ToArray();
            var roles = ((ICustomAttributeProvider)member).CustomAttributes.Where(Declaration).ToArray();
            bool exposed = methods.Any(_slots.ContainsKey);
            if (roles.Length > 1 || roles.Any(r => !Is<UniqueAttribute>(r)) ||
                roles.Length == 0 && !exposed && !(_automatic && methods.All(m => m.IsPrivate)))
                throw Error("AM341", member, "Mark the property or event [Unique] or implement an interface via [MixinInterface].");
            CheckType(type, member);
            if (!SafeType(type) || string.IsNullOrWhiteSpace(member.Name) ||
                methods.Any(m => m.DeclaringType != _source || m.IsStatic != methods[0].IsStatic ||
                    m.IsAbstract || m.IsVirtual && !_slots.ContainsKey(m) ||
                    !m.IsSpecialName || m.CustomAttributes.Any(Declaration) || !_accessors.Add(m)))
                throw Error("AM341", member, "Use one property or event declaration with matching accessors and no separate accessor roles.");
            if (exposed && methods.Any(m => !_slots.ContainsKey(m) && !m.IsPrivate))
                throw Error("AM181", member, "Any additional accessor outside the interface must be private.");

            var fields = storage.ToArray();
            if (fields.Length > 1)
                throw Error("AM341", member, $"Multiple compiler-generated fields named '{fields[0].Name}'.");
            if (fields is [var field])
            {
                if (field.IsStatic != methods[0].IsStatic || !Matches(field.FieldType, type) ||
                    !methods.Any(m => m.HasBody && m.Body.Instructions.Any(i => i.Operand == field)))
                    throw Error("AM341", member, $"Cannot verify the backing field '{field.Name}'.");
                if (field.CustomAttributes.Any(Declaration))
                {
                    if (roles.Length != 0 || !field.CustomAttributes.Any(Is<UniqueAttribute>))
                        throw Error("AM341", member, "Choose the property/event role or the existing field role, not both.");
                }
                else
                {
                    if (!_storage.Add(field)) throw Error("AM341", field, "A backing field cannot belong to two declarations.");
                }
            }
            return new(member, roles.SingleOrDefault(), methods[0].IsStatic);
        }

        private void EmitAssociatedMembers()
        {
            MethodDefinition? Map(MethodDefinition? m) => m == null ? null : _methods[m];
            foreach (var (member, name) in _newAssociated)
            {
                if (member is PropertyDefinition property)
                {
                    _target.Properties.Add(new PropertyDefinition(FinalName(name), PropertyAttributes.None, Import(property.PropertyType))
                    {
                        HasThis = !((property.GetMethod ?? property.SetMethod).IsStatic),
                        GetMethod = Map(property.GetMethod), SetMethod = Map(property.SetMethod)
                    });
                }
                else
                {
                    var ev = (EventDefinition)member;
                    _target.Events.Add(new EventDefinition(FinalName(name), EventAttributes.None, Import(ev.EventType))
                    {
                        AddMethod = Map(ev.AddMethod), RemoveMethod = Map(ev.RemoveMethod)
                    });
                }
            }
        }
    }
}
