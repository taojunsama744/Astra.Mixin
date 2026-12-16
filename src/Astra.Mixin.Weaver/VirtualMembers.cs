using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    internal sealed partial class MemberPlan
    {
        private sealed record IntrinsicBinding(string Name, MethodDefinition? Original, string? Backup);
        private readonly Dictionary<MethodDefinition, IntrinsicBinding> _intrinsics = [];
        private readonly Dictionary<MethodDefinition, MethodDefinition> _overrides = [];
        public IEnumerable<KeyValuePair<MethodDefinition, MethodDefinition>> Overrides => _overrides;
        public bool Displaces(MethodDefinition method) => _intrinsics.ContainsKey(method);

        private static bool SameInputs(MethodDefinition candidate, MethodDefinition method) =>
            !candidate.HasGenericParameters && ParametersMatch(candidate, 0, method.Parameters);

        private (MethodDefinition Slot, ShadowBinding Binding) BindOverride(MethodDefinition method, CustomAttribute role)
        {
            string name = BoundName(method, role, "AM344");
            if (method.IsStatic || !method.HasBody || method.IsVirtual || method.IsSpecialName || method.HasOverrides)
                throw Error("AM344", method, "Use a concrete instance method with the inherited signature.");
            foreach (var (owner, depth) in ShadowClasses(method, ShadowSearch.Hierarchy, null))
            {
                var matches = owner.Methods.Where(m => m.Name == name && SameInputs(m, method)).Take(2).ToArray();
                if (matches.Length == 0) continue;
                if (depth == 0 || matches is not [var parent] || !parent.IsVirtual || parent.IsStatic ||
                    parent.IsPrivate || parent.IsFinal || parent.IsSpecialName || parent.IsSynchronized ||
                    !CompatibleMethod(parent, method))
                    throw Error("AM344", method, $"'{owner.FullName}::{name}' must be one inherited, non-final virtual method with an IL body.");
                var access = (MemberVisibility)(parent.Attributes & MethodAttributes.MemberAccessMask);
                if (!CanAccess(access, owner.Module == _target.Module, depth))
                    throw Error("AM344", method, $"The inherited slot '{parent.FullName}' is inaccessible from the target.");
                return (parent, new(name, [], null, ShadowSearch.Hierarchy, Scope(owner), owner.FullName, depth, access, true));
            }
            throw Error("AM344", method, $"No inherited virtual slot '{name}' with this signature.");
        }

        private IntrinsicBinding BindIntrinsic(MethodDefinition implementation, CustomAttribute role, string generated,
            HashSet<(TypeDefinition, string)> reserved)
        {
            var names = _slots[implementation].Select(s => s.Slot.Name).Distinct(StringComparer.Ordinal).ToArray();
            string? name = role.ConstructorArguments[0].Value as string ?? (names.Length == 1 ? names[0] : null);
            if (string.IsNullOrWhiteSpace(name) || implementation.IsStatic || !implementation.HasBody)
                throw Error("AM345", implementation, "Select one named host method for a concrete interface implementation.");
            var candidates = _target.Methods.Where(m => m.Name == name && SameInputs(m, implementation)).Take(2).ToArray();
            if (candidates.Length == 0) return new(name, null, null);
            if (candidates is not [var original] || original.IsStatic || original.IsSpecialName ||
                original.IsSynchronized || !CompatibleMethod(original, implementation))
                throw Error("AM345", implementation, $"'{name}' must identify one directly declared ordinary instance method.");
            if (!Option<bool>(role, "Displace")) return new(name, original, null);
            string backup = generated + "_original";
            if (_target.Methods.Any(m => m.Name == backup) || !reserved.Add((_target, backup)))
                throw Error("AM174", implementation, $"The backup name '{backup}' is already in use.");
            return new(name, original, backup);
        }

        // Only calls made directly in the implementation may be redirected. A
        // shared helper can also be called from a hook, where it must keep its
        // normal dispatch. Reject cycles through such helpers before emitting IL.
        private void CheckOriginalCalls(MethodDefinition entry, MethodDefinition? original, string name, bool intrinsic)
        {
            var visited = new HashSet<MethodDefinition> { entry };
            var pending = new Stack<MethodDefinition>();
            pending.Push(entry);
            while (pending.TryPop(out var caller))
            {
                StackSources? stack = null;
                foreach (var instruction in caller.Body.Instructions)
                {
                    if (instruction.Operand is not MethodReference call) continue;
                    if (intrinsic && instruction.OpCode.Code == Code.Callvirt &&
                        _slots[entry].Any(s => s.Slot.Name == call.Name && Matches(s.Owner, call.DeclaringType) &&
                            call.Resolve() == s.Slot) && (stack ??= new(caller)).ReceiverFrom(instruction, _source))
                        throw Error("AM345", entry, $"Interface dispatch via '{call.FullName}' on this would re-enter " +
                            $"the implementation at IL_{instruction.Offset:X4}. Call the saved body directly or provide a fallback.");
                    if (call.GetElementMethod() is not MethodDefinition called ||
                        called.DeclaringType != _source && !Nested(called.DeclaringType)) continue;
                    if (called == entry || original != null && _methods.GetValueOrDefault(called) == original)
                    {
                        if (caller == entry && original != null && (intrinsic || called != entry) &&
                            instruction.OpCode.Code is Code.Call or Code.Callvirt) continue;
                        throw Error(intrinsic ? "AM345" : "AM344", entry,
                            $"'{caller.FullName}' would re-enter '{name}' at IL_{instruction.Offset:X4}. " +
                            (original == null ? "Provide a non-recursive fallback." :
                                "Call the original directly through a Shadow in the implementation."));
                    }
                    if (called.HasBody && !_methods.ContainsKey(called) && visited.Add(called)) pending.Push(called);
                }
            }
        }

        private static void Forward(MethodDefinition method, MethodDefinition destination, bool dispatch)
        {
            method.Body = new MethodBody(method);
            var il = method.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            foreach (var p in method.Parameters) il.Emit(OpCodes.Ldarg, p);
            il.Emit(dispatch ? OpCodes.Callvirt : OpCodes.Call, destination);
            il.Emit(OpCodes.Ret);
        }

        private void EmitMergedMethod(MethodDefinition source)
        {
            var target = _methods[source];
            if (_overrides.TryGetValue(source, out var parent))
            {
                CopyBody(source, target);
                // An abstract Shadow stub compiles to callvirt. A base call must
                // dispatch directly to the inherited implementation.
                RouteOriginalCalls(source, target, parent, _target.Module.ImportReference(parent));
                return;
            }
            if (!_intrinsics.TryGetValue(source, out var binding) || binding.Original is not { } original)
            {
                CopyBody(source, target);
                return;
            }
            if (binding.Backup == null)
            {
                Forward(target, original, original.IsVirtual);
                return;
            }

            // Preserve the original method token and virtual slot for all external
            // callers. Only the intrinsic implementation can reach its saved body.
            var saved = new MethodDefinition(binding.Backup, MethodAttributes.Private | MethodAttributes.HideBySig,
                original.ReturnType) { HasThis = true };
            foreach (var p in original.Parameters)
                saved.Parameters.Add(new ParameterDefinition(p.Name, ParameterAttributes.None, p.ParameterType));
            _target.Methods.Add(saved);
            BodyCopy.Copy(original, saved, static t => t, static o => o);
            CopyBody(source, target);
            RouteOriginalCalls(source, target, original, saved);
            Forward(original, target, false);
        }

        private void RouteOriginalCalls(MethodDefinition source, MethodDefinition target, MethodDefinition original,
            MethodReference destination)
        {
            for (int i = 0; i < source.Body.Instructions.Count; i++)
            {
                var instruction = source.Body.Instructions[i];
                if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt) ||
                    instruction.Operand is not MethodDefinition called ||
                    !(called == source && _intrinsics.ContainsKey(source) ||
                        _methods.GetValueOrDefault(called) == original)) continue;
                var copy = target.Body.Instructions[i];
                copy.OpCode = OpCodes.Call;
                copy.Operand = destination;
            }
        }
    }
}
