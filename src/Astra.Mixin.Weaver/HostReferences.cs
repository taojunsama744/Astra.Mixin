using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    // Use the assembly chosen for execution. Ignore generic instantiations and platform code.
    private static AssemblyDefinition? Owner(AssemblyGraph graph, MemberReference member)
    {
        if (member is not (MethodReference or FieldReference) || member is MethodSpecification ||
            member.ContainsGenericParameter || member.DeclaringType is null or TypeSpecification) return null;
        return graph.Find(Scope(member.DeclaringType));
    }

    private static void CheckReferences(AssemblyGraph graph, IEnumerable<Hook> hooks, List<MemberPlan> merges)
    {
        // Read MemberRef rows directly, without decoding every host method body.
        foreach (var host in graph.Hosts.Values)
        {
            if (!host.MainModule.AssemblyReferences.Any(r => graph.Hosts.ContainsKey(r.Name))) continue;
            bool hasExternalFields = false;
            foreach (var member in host.MainModule.GetMemberReferences())
            {
                var owner = Owner(graph, member);
                if (owner == null || owner == host) continue;
                if (member is FieldReference)
                {
                    hasExternalFields = true;
                    continue;
                }
                CheckReference(graph, host, owner, member);
            }
            if (hasExternalFields) CheckFieldInstructions(graph, host);
        }

        // Follow statically reachable plugin methods, including helpers in other DLLs.
        var visited = new HashSet<MethodDefinition>();
        var templates = merges.Select(m => (Scope(m.Source), m.Source.FullName)).ToHashSet();
        var pending = new Stack<MethodDefinition>();
        var roots = hooks.Select(h => (h.Id, Method: h.Handler))
            .Concat(merges.SelectMany(m => m.EntryPoints.Select(method => (m.Id, Method: method))));
        foreach (var (id, method) in roots)
        {
            pending.Push(method);
            while (pending.TryPop(out var caller))
            {
                if (!visited.Add(caller) || !caller.HasBody) continue;
                ValidateBridge(graph, caller);
                QueueInitializer(caller.DeclaringType, pending);
                foreach (var instruction in caller.Body.Instructions)
                {
                    if (templates.Count != 0 && instruction.Operand is MethodReference or FieldReference)
                    {
                        var declaring = ((MemberReference)instruction.Operand).DeclaringType;
                        if (declaring != caller.DeclaringType && declaring != caller.DeclaringType.DeclaringType &&
                            templates.Contains((Scope(declaring), declaring.FullName)))
                            throw new MixinException("AM173", $"{id} / {caller.FullName} IL_{instruction.Offset:X4}: " +
                                $"direct reference to the unmerged template '{declaring.FullName}'. Use the woven host.");
                    }
                    if (instruction.Operand is MethodReference call && call.GetElementMethod() is MethodDefinition local &&
                        local.Module == caller.Module)
                    {
                        pending.Push(local);
                        continue;
                    }
                    if (instruction.Operand is FieldDefinition field && field.Module == caller.Module)
                    {
                        if (field.IsStatic) QueueInitializer(field.DeclaringType, pending);
                        continue;
                    }
                    if (instruction.Operand is not MemberReference member ||
                        Owner(graph, member) is not { } owner || owner == caller.Module.Assembly) continue;
                    var match = CheckReference(graph, caller.Module.Assembly, owner, member, caller, instruction, id);
                    if (match == null || graph.Hosts.ContainsKey(match.DeclaringType.Module.Assembly.Name.Name)) continue;
                    if (match is MethodDefinition helper) pending.Push(helper);
                    if (match is FieldDefinition { IsStatic: true }) QueueInitializer(match.DeclaringType, pending);
                }
            }
        }
    }

    // The FieldRef row has no static/instance flag. Only the actual load/store tells us.
    private static void CheckFieldInstructions(AssemblyGraph graph, AssemblyDefinition host)
    {
        foreach (var method in host.MainModule.GetTypes().SelectMany(t => t.Methods))
        {
            if (!method.HasBody) continue;
            foreach (var site in method.Body.Instructions)
            {
                if (site.Operand is not FieldReference field || field is FieldDefinition ||
                    Owner(graph, field) is not { } owner || owner == host) continue;
                CheckReference(graph, host, owner, field, method, site);
            }
        }
    }

    private static void ValidateBridge(AssemblyGraph graph, MethodDefinition bridge)
    {
        foreach (var attribute in bridge.CustomAttributes)
        {
            bool field = Is<AccessorAttribute>(attribute);
            if (!field && !Is<InvokerAttribute>(attribute)) continue;
            var args = attribute.ConstructorArguments;
            bool shared = args.Count != 0 && args[0].Value is TypeReference;
            bool inferred = args.Count == (shared ? 1 : 0);
            // The generated CLR stub carries the compile-time choice, including
            // any refmap rename. Never re-infer against a changed release.
            var name = inferred ? BridgeName(bridge) : args[^1].Value as string;
            bool factory = !field && !inferred && name == ".ctor";
            var owner = shared ? args[0].Value as TypeReference :
                factory ? bridge.ReturnType : bridge.Parameters.FirstOrDefault()?.ParameterType;
            if (owner == null || !graph.Hosts.TryGetValue(Scope(owner), out var host)) continue;
            var type = host.MainModule.GetType(owner.FullName);
            int skip = shared ? 0 : 1;
            bool valid = bridge.IsStatic && type != null && !type.IsValueType && !type.IsInterface &&
                !type.HasGenericParameters && !string.IsNullOrWhiteSpace(name) && name != ".cctor";
            if (factory)
                valid = valid && !type!.IsAbstract && Matches(bridge.ReturnType, type) &&
                    type.Methods.Count(m => m.IsConstructor && !m.IsStatic && ParametersMatch(bridge, 0, m.Parameters)) == 1;
            else if (field)
            {
                bool write = bridge.ReturnType.MetadataType == MetadataType.Void;
                valid = valid && bridge.Parameters.Count == skip + (write ? 1 : 0) &&
                    type!.Fields.Count(f => f.Name == name && f.IsStatic == shared && !f.IsLiteral &&
                        (!write || !f.IsInitOnly) && f.FieldType is not RequiredModifierType &&
                        Matches(f.FieldType, write ? bridge.Parameters[skip].ParameterType : bridge.ReturnType)) == 1;
            }
            else
                valid = valid && type!.Methods.Count(m => m.Name == name && m.IsStatic == shared &&
                    !m.HasGenericParameters && !m.IsConstructor && !m.IsAbstract && Matches(m.ReturnType, bridge.ReturnType) &&
                    ParametersMatch(bridge, skip, m.Parameters)) == 1;
            if (!valid)
                throw new MixinException("AM313", $"{bridge.FullName} -> [{host.Name.Name}]{owner.FullName}::{name}: " +
                    "bridge requires an exact declared member. A setter requires a writable field.");
        }
    }

    private static string? BridgeName(MethodDefinition bridge)
    {
        if (!bridge.HasBody) return null;
        foreach (var i in bridge.Body.Instructions)
            if (i.OpCode == OpCodes.Call && i.Operand is MethodDefinition stub && stub.DeclaringType == bridge.DeclaringType)
                foreach (var a in stub.CustomAttributes)
                    if (a.AttributeType.FullName == typeof(System.Runtime.CompilerServices.UnsafeAccessorAttribute).FullName)
                        return Option<string>(a, "Name");
        return null;
    }

    private static void QueueInitializer(TypeDefinition type, Stack<MethodDefinition> pending)
    {
        var init = type.Methods.FirstOrDefault(m => m.IsConstructor && m.IsStatic);
        if (init != null) pending.Push(init);
    }

    private static IMemberDefinition? CheckReference(AssemblyGraph graph, AssemblyDefinition caller,
        AssemblyDefinition owner, MemberReference member, MethodDefinition? method = null,
        Instruction? site = null, string? id = null)
    {
        MixinException Error(string code, string problem)
        {
            var context = caller.Name.Name;
            if (id != null) context = $"{id} / {context}";
            if (method != null && site != null) context += $" / {method.FullName} IL_{site.Offset:X4}";
            return new(code, $"{context} -> {owner.Name.Name}: {problem}: {member.FullName}.");
        }
        var target = owner.MainModule.GetType(member.DeclaringType.FullName);
        HashSet<TypeDefinition>? seen = null;
        while (target != null)
        {
            if (target.HasGenericParameters) return null;
            bool friend = IsFriend(target.Module.Assembly, caller);
            if ((!friend && (target.IsNotPublic || target.IsNestedAssembly)) || target.IsNestedPrivate)
                throw Error("AM141", "Type is not accessible to the caller");

            if (member is MethodReference call)
            {
                // A generic MemberRef can have a fully concrete signature (e.g. bool Has<T>()).
                // Its generic arity is still part of the method identity.
                var match = target.Methods.FirstOrDefault(m => m.Name == call.Name &&
                    m.HasThis == call.HasThis && m.GenericParameters.Count == call.GenericParameters.Count &&
                    Matches(m.ReturnType, call.ReturnType) && ParametersMatch(m, 0, call.Parameters));
                if (match != null)
                {
                    if (match.IsPrivate || (!friend && (match.IsAssembly || match.IsFamilyAndAssembly)))
                        throw Error("AM141", "Method is not accessible to the caller");
                    return match;
                }
                if (call.Name is ".ctor" or ".cctor") break;
            }
            else if (member is FieldReference field)
            {
                bool? isStatic = site?.OpCode.Code switch
                {
                    Code.Ldsfld or Code.Ldsflda or Code.Stsfld => true,
                    Code.Ldfld or Code.Ldflda or Code.Stfld => false,
                    _ => null
                };
                var match = target.Fields.FirstOrDefault(f => f.Name == field.Name &&
                    (isStatic == null || f.IsStatic == isStatic) && Matches(f.FieldType, field.FieldType));
                if (match != null)
                {
                    if (match.IsPrivate || (!friend && (match.IsAssembly || match.IsFamilyAndAssembly)))
                        throw Error("AM141", "Field is not accessible to the caller");
                    return match;
                }
            }

            var parent = target.BaseType;
            if (parent == null || parent.FullName is "System.Object" or "System.ValueType" or "System.Enum") break;
            // An external or constructed base may still provide the member. Do not guess.
            if (parent is TypeSpecification || graph.Find(Scope(parent)) is not { } parentOwner) return null;
            if (!(seen ??= []).Add(target)) break;
            target = parentOwner.MainModule.GetType(parent.FullName);
        }
        throw Error("AM140", "Member is missing or its signature changed");
    }

    private static bool IsFriend(AssemblyDefinition host, AssemblyDefinition plugin) =>
        host.CustomAttributes.Any(a =>
            a.AttributeType.FullName == "System.Runtime.CompilerServices.InternalsVisibleToAttribute" &&
            a.ConstructorArguments[0].Value is string friend &&
            string.Equals(friend.Split(',')[0].Trim(), plugin.Name.Name, StringComparison.OrdinalIgnoreCase));
}
