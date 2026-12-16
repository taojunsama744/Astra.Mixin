using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static class SiteEmitter
{
    public static void Apply(MethodDefinition method, Hook[] hooks, Emitter? callbacks)
    {
        var groups = hooks.Where(h => h.Point is not (HookKind.Head or HookKind.Return or HookKind.Tail or HookKind.WrapMethod))
            .SelectMany(h => h.Sites.Select(site => (site, h))).GroupBy(p => p.site, p => p.h);
        foreach (var group in groups)
            Write(method, group.Key, group.ToArray(), callbacks);
    }

    private static void Write(MethodDefinition method, Instruction site, Hook[] hooks, Emitter? callbacks)
    {
        var il = method.Body.GetILProcessor();
        var opcode = site.OpCode;
        var operand = site.Operand;
        Instruction? cursor = null;

        // Keep the original instruction as the first instruction in the replacement.
        // Incoming branches, switch entries and exception boundaries still point at it.
        void Emit(Instruction instruction)
        {
            if (cursor == null)
            {
                site.OpCode = instruction.OpCode;
                site.Operand = instruction.Operand;
                cursor = site;
            }
            else
            {
                il.InsertAfter(cursor, instruction);
                cursor = instruction;
            }
        }

        void Dispatch(Hook hook)
        {
            if (hook.Point == HookKind.ModifyExpressionValue && hook.Arguments)
                foreach (var arg in method.Parameters) Emit(il.Create(OpCodes.Ldarg, arg));
            Emitter.ExtraInputs(il, hook, callbacks, Emit);
            Emit(il.Create(OpCodes.Call, hook.Callee));
        }

        if (operand is Instruction target)
        {
            Observe(Shift.Before);
            if (!hooks.Any(h => h.Point == HookKind.ModifyExpressionValue))
            {
                Emit(il.Create(opcode, target));
                return;
            }
            // Keep the original conditional branch, including its unsigned/unordered semantics.
            // Materialize its decision exactly once without reloading either operand.
            var taken = il.Create(OpCodes.Ldc_I4_1);
            var join = il.Create(OpCodes.Nop);
            Emit(il.Create(opcode, taken));
            Emit(il.Create(OpCodes.Ldc_I4_0));
            Emit(il.Create(OpCodes.Br, join));
            Emit(taken);
            Emit(join);
            void Negate()
            {
                Emit(il.Create(OpCodes.Ldc_I4_0));
                Emit(il.Create(OpCodes.Ceq));
            }
            foreach (var hook in hooks.Where(h => h.Point == HookKind.ModifyExpressionValue))
            {
                bool flip = hook.InvertedBranches!.Contains(site);
                if (flip) Negate();
                Dispatch(hook);
                if (flip) Negate();
            }
            Emit(il.Create(OpCodes.Brtrue, target));
            return;
        }

        var element = Planner.ArrayOperation(site);
        bool matrixStore = operand is MethodReference { DeclaringType: ArrayType, Name: "Set" };
        // A pure result transform can keep the original instruction, including its
        // token and branch targets. An array store consumes its value instead.
        if (element != At.ArrayWrite && !matrixStore && hooks.All(h => h.Point == HookKind.ModifyExpressionValue))
        {
            cursor = site;
            if (opcode == OpCodes.Ldlen) Emit(il.Create(OpCodes.Conv_I4));
            foreach (var hook in hooks) Dispatch(hook);
            if (opcode == OpCodes.Ldlen) Emit(il.Create(OpCodes.Conv_U));
            return;
        }

        if (Planner.IsLiteral(site))
        {
            Observe(Shift.Before);
            // Preserve the exact operand (including signed zero and NaN payloads).
            var load = il.Create(OpCodes.Nop);
            load.OpCode = opcode;
            load.Operand = operand;
            Emit(load);
            foreach (var patch in hooks.Where(h => h.Point is HookKind.ModifyConstant or HookKind.ModifyExpressionValue)) Dispatch(patch);
            Observe(Shift.After);
            return;
        }

        if (opcode == OpCodes.Ldloc || opcode == OpCodes.Stloc)
        {
            if (opcode == OpCodes.Ldloc) cursor = site;
            foreach (var patch in hooks.Where(h => h.Point == HookKind.ModifyVariable)) Dispatch(patch);
            if (opcode == OpCodes.Stloc) Emit(il.Create(opcode, (VariableDefinition)operand));
            Observe(Shift.After);
            return;
        }

        void Observe(Shift shift)
        {
            foreach (var hook in hooks.Where(h => h.Shift == shift))
            {
                if (hook.Cancellable)
                {
                    callbacks!.Invoke(hook, Emit);
                    continue;
                }
                if (hook.Instance) Emit(il.Create(OpCodes.Ldarg_0));
                if (hook.Arguments)
                    foreach (var arg in method.Parameters) Emit(il.Create(OpCodes.Ldarg, arg));
                Dispatch(hook);
            }
        }

        VariableDefinition Slot(TypeReference type)
        {
            var variable = new VariableDefinition(type);
            method.Body.Variables.Add(variable);
            return variable;
        }

        var redirect = hooks.SingleOrDefault(h => h.Point == HookKind.Redirect);
        var receivers = hooks.Where(h => h.Point == HookKind.ModifyReceiver).ToArray();
        var conditions = hooks.Where(h => h.Point == HookKind.WrapWithCondition).ToArray();

        void RequireReceiver()
        {
            var valid = il.Create(OpCodes.Nop);
            Emit(il.Create(OpCodes.Dup));
            Emit(il.Create(OpCodes.Brtrue, valid));
            Emit(il.Create(OpCodes.Pop));
            Emit(il.Create(OpCodes.Ldnull));
            Emit(il.Create(OpCodes.Throw));
            Emit(valid);
        }

        void ChangeReceiver(VariableDefinition[] inputs)
        {
            foreach (var change in receivers)
            {
                if (change.Handler.Parameters.Count > 1)
                    foreach (var slot in inputs) Emit(il.Create(OpCodes.Ldloc, slot));
                Dispatch(change);
                RequireReceiver();
            }
        }

        // A failed condition consumes just this operation's receiver. Any
        // values below it still belong to the surrounding IL expression.
        Instruction? skip = null, dropReceiver = null;
        void TestConditions(bool instance, VariableDefinition[] inputs)
        {
            foreach (var condition in conditions)
            {
                if (instance) Emit(il.Create(OpCodes.Dup));
                foreach (var slot in inputs) Emit(il.Create(OpCodes.Ldloc, slot));
                Dispatch(condition);
                skip ??= il.Create(OpCodes.Nop);
                if (instance) dropReceiver ??= il.Create(OpCodes.Pop);
                Emit(il.Create(OpCodes.Brfalse, dropReceiver ?? skip));
            }
        }

        void ArrayOperation()
        {
            Instruction Original() => operand is TypeReference type ? il.Create(opcode, type) : il.Create(opcode);
            var transforms = hooks.Where(h => h.Point is HookKind.ModifyArray or HookKind.ModifyExpressionValue).ToArray();
            if (transforms.Length == 0 && redirect == null)
            {
                Emit(Original());
                return;
            }

            bool read = element == At.ArrayRead;
            bool context = transforms.Any(h => h.ArrayContext);
            if (read && !context && redirect == null)
            {
                Emit(Original());
                foreach (var transform in transforms) Dispatch(transform);
                return;
            }

            var vector = hooks[0].Array ?? hooks[0].Info.Expressions.Vector(site);
            var array = Slot(vector);
            var index = Slot(method.Module.TypeSystem.IntPtr);
            var value = Slot(vector.ElementType);
            if (!read) Emit(il.Create(OpCodes.Stloc, value));
            // Preserve native-sized indices for the real access. Only pass an Int32
            // index to the handler once bounds have been checked.
            Emit(il.Create(OpCodes.Conv_I));
            Emit(il.Create(OpCodes.Stloc, index));
            Emit(il.Create(OpCodes.Stloc, array));
            void LoadAddress()
            {
                Emit(il.Create(OpCodes.Ldloc, array));
                Emit(il.Create(OpCodes.Ldloc, index));
            }
            if (!read || redirect != null)
            {
                // No speculative element access. Check the native index before narrowing it.
                var valid = il.Create(OpCodes.Nop);
                Emit(il.Create(OpCodes.Ldloc, index));
                Emit(il.Create(OpCodes.Ldloc, array));
                Emit(il.Create(OpCodes.Ldlen));
                Emit(il.Create(OpCodes.Blt_Un, valid));
                Emit(il.Create(OpCodes.Newobj, method.Module.ImportReference(
                    typeof(IndexOutOfRangeException).GetConstructor(Type.EmptyTypes)!)));
                Emit(il.Create(OpCodes.Throw));
                Emit(valid);
            }
            void Access()
            {
                LoadAddress();
                if (redirect != null) Emit(il.Create(OpCodes.Conv_I4));
                if (!read) Emit(il.Create(OpCodes.Ldloc, value));
                if (redirect != null) Dispatch(redirect);
                else Emit(Original());
            }
            if (read)
            {
                Access();
                Emit(il.Create(OpCodes.Stloc, value));
            }
            foreach (var transform in transforms)
            {
                if (transform.ArrayContext)
                {
                    LoadAddress();
                    Emit(il.Create(OpCodes.Conv_I4));
                }
                Emit(il.Create(OpCodes.Ldloc, value));
                Dispatch(transform);
                Emit(il.Create(OpCodes.Stloc, value));
            }
            if (read) Emit(il.Create(OpCodes.Ldloc, value));
            else Access();
        }

        // Observer calls consume only the arguments they push. Values already on the
        // evaluation stack, including a pending result, remain in their original order.
        Observe(Shift.Before);
        if (element != null) ArrayOperation();
        else if (matrixStore) WriteMatrix((MethodReference)operand, hooks, il, Emit, Dispatch, Slot);
        else if (operand is FieldReference field)
        {
            bool instance = opcode == OpCodes.Ldfld || opcode == OpCodes.Stfld;
            bool write = opcode == OpCodes.Stfld || opcode == OpCodes.Stsfld;
            if (conditions.Length > 0 || receivers.Length > 0 || redirect != null && instance)
            {
                VariableDefinition[] inputs = write ? [Slot(GenericTypes.FieldType(field))] : [];
                if (write) Emit(il.Create(OpCodes.Stloc, inputs[0]));
                if (instance) RequireReceiver();
                ChangeReceiver(inputs);
                TestConditions(instance, inputs);
                if (write) Emit(il.Create(OpCodes.Ldloc, inputs[0]));
            }
            if (redirect == null) Emit(il.Create(opcode, field));
            else
            {
                if (!instance && field.Resolve().DeclaringType.Methods.Any(m => m.IsConstructor && m.IsStatic))
                {
                    // Replacing the first static field access must not remove its type initializer.
                    Emit(il.Create(OpCodes.Ldtoken, field.DeclaringType));
                    Emit(il.Create(OpCodes.Call, method.Module.ImportReference(typeof(System.Runtime.CompilerServices.RuntimeHelpers)
                        .GetMethod(nameof(System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor), [typeof(RuntimeTypeHandle)])!)));
                }
                Dispatch(redirect);
            }
        }
        else
        {
            var call = (MethodReference)operand;
            var wrappers = hooks.Where(h => h.Point == HookKind.WrapOperation).ToArray();
            var modifiers = hooks.Where(h => h.Point is HookKind.ModifyArg or HookKind.ModifyArgs).ToArray();
            if (modifiers.Length != 0 || receivers.Length != 0 || conditions.Length != 0 ||
                ((redirect != null || wrappers.Length != 0) && call.HasThis && opcode != OpCodes.Newobj))
            {
                // Evaluate each argument and the receiver once. Leave any enclosing
                // expression below these operands untouched.
                var slots = GenericTypes.EffectiveCall(call).Parameters.Select(p => Slot(p.ParameterType)).ToArray();
                for (int i = slots.Length - 1; i >= 0; i--) Emit(il.Create(OpCodes.Stloc, slots[i]));
                // A direct base call must keep the verifier's original 'this' value.
                // Leave the receiver in place and only copy it for handlers that use it.
                if (opcode == OpCodes.Callvirt) RequireReceiver();
                ChangeReceiver(slots);
                foreach (var hook in modifiers)
                {
                    if (hook.CaptureReceiver) Emit(il.Create(OpCodes.Dup));
                    if (hook.Point == HookKind.ModifyArgs)
                    {
                        foreach (var slot in slots) Emit(il.Create(OpCodes.Ldloca, slot));
                        Dispatch(hook);
                        continue;
                    }
                    var selected = slots[hook.ArgumentIndex!.Value];
                    if (hook.Handler.Parameters.Count == (hook.CaptureReceiver ? 2 : 1))
                        Emit(il.Create(OpCodes.Ldloc, selected));
                    else
                        foreach (var slot in slots) Emit(il.Create(OpCodes.Ldloc, slot));
                    Dispatch(hook);
                    Emit(il.Create(OpCodes.Stloc, selected));
                }
                TestConditions(call.HasThis, slots);
                foreach (var slot in slots) Emit(il.Create(OpCodes.Ldloc, slot));
            }
            if (wrappers.Length != 0)
                Emit(il.Create(OpCodes.Call, OperationEmitter.Build(method, site.Offset, opcode, call, wrappers, redirect)));
            else if (redirect != null) Dispatch(redirect);
            else Emit(il.Create(opcode, call));
        }
        if (dropReceiver != null)
        {
            Emit(il.Create(OpCodes.Br, skip!));
            Emit(dropReceiver);
        }
        if (skip != null) Emit(skip);
        if (element == null && !matrixStore)
            foreach (var hook in hooks.Where(h => h.Point == HookKind.ModifyExpressionValue)) Dispatch(hook);
        Observe(Shift.After);
    }

    private static void WriteMatrix(MethodReference call, Hook[] hooks, ILProcessor il, Action<Instruction> emit,
        Action<Hook> dispatch, Func<TypeReference, VariableDefinition> slot)
    {
        var type = (ArrayType)call.DeclaringType;
        var module = il.Body.Method.Module;
        var matrix = slot(type);
        var indices = call.Parameters.Take(type.Rank).Select(p => slot(p.ParameterType)).ToArray();
        var value = slot(type.ElementType);
        emit(il.Create(OpCodes.Stloc, value));
        for (int n = indices.Length - 1; n >= 0; n--) emit(il.Create(OpCodes.Stloc, indices[n]));
        emit(il.Create(OpCodes.Stloc, matrix));
        // Keep the actual Set call for runtime store checks. Never read an element
        // to check bounds or assume that every dimension starts at zero.
        var lower = module.ImportReference(typeof(Array).GetMethod(nameof(Array.GetLowerBound))!);
        var size = module.ImportReference(typeof(Array).GetMethod(nameof(Array.GetLength))!);
        for (int n = 0; n < indices.Length; n++)
        {
            var valid = il.Create(OpCodes.Nop);
            emit(il.Create(OpCodes.Ldloc, indices[n]));
            emit(il.Create(OpCodes.Ldloc, matrix));
            emit(il.Create(OpCodes.Ldc_I4, n));
            emit(il.Create(OpCodes.Callvirt, lower));
            emit(il.Create(OpCodes.Sub));
            emit(il.Create(OpCodes.Ldloc, matrix));
            emit(il.Create(OpCodes.Ldc_I4, n));
            emit(il.Create(OpCodes.Callvirt, size));
            emit(il.Create(OpCodes.Blt_Un, valid));
            emit(il.Create(OpCodes.Newobj, module.ImportReference(typeof(IndexOutOfRangeException).GetConstructor(Type.EmptyTypes)!)));
            emit(il.Create(OpCodes.Throw));
            emit(valid);
        }
        emit(il.Create(OpCodes.Ldloc, matrix));
        foreach (var index in indices) emit(il.Create(OpCodes.Ldloc, index));
        emit(il.Create(OpCodes.Ldloc, value));
        foreach (var hook in hooks) dispatch(hook);
        emit(il.Create(OpCodes.Call, call));
    }
}
