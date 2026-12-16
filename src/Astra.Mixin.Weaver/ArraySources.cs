using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    internal static At? ArrayOperation(Instruction site) => site.OpCode.Code switch
    {
        >= Code.Ldelem_I1 and <= Code.Ldelem_Ref or Code.Ldelem_Any => At.ArrayRead,
        >= Code.Stelem_I and <= Code.Stelem_Ref or Code.Stelem_Any => At.ArrayWrite,
        _ => null
    };

    private static bool ValidVector(ArrayType array) => array.IsVector && SafeType(array.ElementType) &&
        array.ElementType.MetadataType != MetadataType.Void;

    private static Selector ArraySelector(CustomAttribute patch, MethodDefinition handler, int captureCount,
        Func<string, string, MixinException> fail)
    {
        if (patch.ConstructorArguments[1].Value is not ArrayType array || !ValidVector(array) ||
            patch.ConstructorArguments[2].Value is not (0 or 1))
            throw fail("AM222", "ModifyArray requires a vector type, such as typeof(int[]), and ArrayAccess.Read or Write.");
        var kind = (ArrayAccess)patch.ConstructorArguments[2].Value == ArrayAccess.Read ? At.ArrayRead : At.ArrayWrite;
        int count = handler.Parameters.Count - captureCount;
        if (count is not (1 or 3) || !Matches(handler.ReturnType, array.ElementType) ||
            !Matches(handler.Parameters[count - 1].ParameterType, array.ElementType) ||
            count == 3 && (!Matches(handler.Parameters[0].ParameterType, array) ||
                !Matches(handler.Parameters[1].ParameterType, handler.Module.TypeSystem.Int32)))
            throw fail("AM222", $"For {array.FullName} use T Handler(T value) or T Handler(T[] array, int index, T value), " +
                "optionally followed by captured locals.");
        return new(kind, array, kind.ToString(), null, FieldAccess.Read);
    }

    // A quick exclusion only. Several IL encodings represent multiple CLR types.
    private static bool CompatibleOpcode(Instruction site, TypeReference element)
    {
        if (site.Operand is TypeReference explicitElement) return Matches(explicitElement, element);
        if (element.MetadataType == MetadataType.ValueType && element.Resolve() is { IsEnum: true } type)
            element = type.Fields.Single(f => f.Name == "value__").FieldType;
        var kind = element.MetadataType;
        return site.OpCode.Code switch
        {
            Code.Ldelem_Ref or Code.Stelem_Ref => !element.IsValueType,
            Code.Ldelem_I1 or Code.Ldelem_U1 or Code.Stelem_I1 =>
                kind is MetadataType.SByte or MetadataType.Byte or MetadataType.Boolean,
            Code.Ldelem_I2 or Code.Ldelem_U2 or Code.Stelem_I2 =>
                kind is MetadataType.Int16 or MetadataType.UInt16 or MetadataType.Char,
            Code.Ldelem_I4 or Code.Ldelem_U4 or Code.Stelem_I4 => kind is MetadataType.Int32 or MetadataType.UInt32,
            Code.Ldelem_I8 or Code.Stelem_I8 => kind is MetadataType.Int64 or MetadataType.UInt64,
            Code.Ldelem_I or Code.Stelem_I => kind is MetadataType.IntPtr or MetadataType.UIntPtr,
            Code.Ldelem_R4 or Code.Stelem_R4 => kind == MetadataType.Single,
            Code.Ldelem_R8 or Code.Stelem_R8 => kind == MetadataType.Double,
            _ => false
        };
    }

    // Trace one original stack operand. A fact must hold for every incoming producer.
    internal sealed class StackSources
    {
        private readonly MethodDefinition _method;
        private readonly Dictionary<Instruction, List<Instruction>> _incoming = [];
        private readonly Dictionary<Instruction, ArrayType> _cache = [];
        private readonly HashSet<Instruction> _roots = [];

        public StackSources(MethodDefinition method)
        {
            _method = method;
            _roots.Add(method.Body.Instructions[0]);
            foreach (var h in method.Body.ExceptionHandlers)
            {
                _roots.Add(h.HandlerStart);
                if (h.FilterStart != null) _roots.Add(h.FilterStart);
            }
            foreach (var i in method.Body.Instructions)
            {
                void Add(Instruction target)
                {
                    if (!_incoming.TryGetValue(target, out var list)) _incoming[target] = list = [];
                    list.Add(i);
                }
                if (i.Operand is Instruction target) Add(target);
                if (i.Operand is Instruction[] table)
                    foreach (var branch in table) Add(branch);
                if (i.Next != null && i.OpCode.FlowControl is not (FlowControl.Branch or FlowControl.Return or FlowControl.Throw))
                    Add(i.Next);
            }
        }

        public ArrayType ResolveVector(Instruction site, Func<string, string, MixinException> fail)
        {
            if (_cache.TryGetValue(site, out var known)) return known;
            MixinException Unknown() => fail("AM223", $"Cannot prove one exact vector type at IL_{site.Offset:X4} " +
                $"({site.OpCode}). Narrow the slice or use a typed array parameter, field or local.");
            ArrayType? result = null;
            bool proven = Trace(site, ArrayOperation(site) == At.ArrayRead ? 1 : 2, p =>
            {
                // null is assignable to every vector, but proves no type on its own.
                if (p.OpCode.Code == Code.Ldnull) return true;
                if (Producer(p) is not ArrayType { IsVector: true } array || array.ContainsGenericParameter ||
                    result != null && !Matches(result, array)) return false;
                result = array;
                return true;
            });
            if (!proven || result == null) throw Unknown();
            return _cache[site] = result;
        }

        private readonly Dictionary<(Instruction, int), string?> _strings = [];

        public string? StringArgument(Instruction site, int index)
        {
            if (_strings.TryGetValue((site, index), out var known)) return known;
            var call = (MethodReference)site.Operand;
            if ((uint)index >= call.Parameters.Count) return null;
            string? literal = null;
            bool proven = Trace(site, call.Parameters.Count - index - 1, p =>
            {
                if (p.OpCode.Code != Code.Ldstr || p.Operand is not string value) return false;
                literal ??= value;
                return value == literal;
            });
            return _strings[(site, index)] = proven ? literal : null;
        }

        public bool ReceiverFrom(Instruction site, TypeDefinition template) =>
            site.Operand is MethodReference { HasThis: true } call &&
            Trace(site, call.Parameters.Count, p => Producer(p) == template);

        private bool Trace(Instruction site, int initialDepth, Func<Instruction, bool> accepts)
        {
            var queue = new Stack<(Instruction At, int Depth)>();
            var seen = new HashSet<(Instruction, int)>();
            queue.Push((site, initialDepth));
            while (queue.TryPop(out var state))
            {
                if (!seen.Add(state)) continue;
                var (at, depth) = state;
                if (depth >= _method.Body.MaxStackSize || _roots.Contains(at) ||
                    !_incoming.TryGetValue(at, out var sources)) return false;
                foreach (var p in sources)
                {
                    if (p.OpCode.Code == Code.Dup)
                    {
                        queue.Push((p, Math.Max(0, depth - 1)));
                        continue;
                    }
                    var (pop, push) = StackEffect(p);
                    if (pop < 0 || push < 0) return false;
                    if (depth >= push)
                    {
                        queue.Push((p, depth - push + pop));
                        continue;
                    }
                    if (!accepts(p)) return false;
                }
            }
            return true;
        }

        private TypeReference? Producer(Instruction i)
        {
            int slot = LocalSlot(i, LocalAccess.Load);
            if (slot >= 0) return _method.Body.Variables[slot].VariableType;
            if (i.OpCode.Code is >= Code.Ldarg_0 and <= Code.Ldarg_3)
            {
                int index = i.OpCode.Code - Code.Ldarg_0 - (_method.HasThis ? 1 : 0);
                return index < 0 ? _method.DeclaringType : _method.Parameters[index].ParameterType;
            }
            return i.OpCode.Code switch
            {
                Code.Ldarg or Code.Ldarg_S => ((ParameterDefinition)i.Operand).ParameterType,
                Code.Ldfld or Code.Ldsfld => GenericTypes.FieldType((FieldReference)i.Operand),
                Code.Call or Code.Callvirt => GenericTypes.EffectiveCall((MethodReference)i.Operand).ReturnType,
                Code.Newarr => new ArrayType((TypeReference)i.Operand),
                Code.Isinst or Code.Castclass or Code.Unbox_Any or Code.Ldelem_Any or Code.Ldobj => (TypeReference)i.Operand,
                _ => null
            };
        }

        private static (int Pop, int Push) StackEffect(Instruction i)
        {
            if (i.OpCode.Code is Code.Call or Code.Callvirt or Code.Newobj && i.Operand is MethodReference call &&
                call.CallingConvention != MethodCallingConvention.VarArg)
                return i.OpCode.Code == Code.Newobj ? (call.Parameters.Count, 1) :
                    (call.Parameters.Count + (call.HasThis ? 1 : 0), call.ReturnType.MetadataType == MetadataType.Void ? 0 : 1);
            int pop = i.OpCode.StackBehaviourPop switch
            {
                StackBehaviour.Pop0 => 0,
                StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
                StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or
                    StackBehaviour.Popi_popi8 or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or
                    StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi => 2,
                StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8 or
                    StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref => 3,
                _ => -1
            };
            int push = i.OpCode.StackBehaviourPush switch
            {
                StackBehaviour.Push0 => 0,
                StackBehaviour.Push1 or StackBehaviour.Pushi or StackBehaviour.Pushi8 or StackBehaviour.Pushr4 or
                    StackBehaviour.Pushr8 or StackBehaviour.Pushref => 1,
                _ => -1
            };
            return (pop, push);
        }
    }
}
