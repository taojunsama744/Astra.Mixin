using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace Astra.Mixin.Weaver;

/// <summary>Keep the original method token, instructions and exception boundaries intact.</summary>
internal sealed class Emitter
{
    private readonly MethodDefinition _method;
    private readonly ILProcessor _il;
    private readonly VariableDefinition? _result;
    private sealed record ObjectSlot(VariableDefinition Value, MethodReference HeadCtor, MethodReference ReturnCtor,
        MethodReference IsCancelled, MethodReference? GetValue);

    private ObjectSlot? _object;
    private VariableDefinition? _flag;
    private MethodReference? _refCtor;
    private Instruction? _cancelExit;
    private readonly List<VariableDefinition> _snapshot = [];
    private Dictionary<(bool, string, string), VariableDefinition>? _shares;

    public static void Apply(MethodDefinition method, Hook[] hooks)
    {
        var body = method.Body;
        bool hadLocals = body.HasVariables;
        body.SimplifyMacros();
        // Preserve the original local layout for mods without cancellable call sites.
        var callbacks = hooks.Any(h => h.Shares.Length != 0 || h.Cancellable && h.Point is HookKind.Invoke or HookKind.Multi)
            ? new Emitter(method) : null;
        if (callbacks != null)
            foreach (var hook in hooks)
                foreach (var share in hook.Shares)
                {
                    var slots = callbacks._shares ??= [];
                    var key = share.Key(hook.Id);
                    if (!slots.ContainsKey(key))
                        slots.Add(key, callbacks.Local(method.Module.ImportReference(share.Type)));
                }
        SiteEmitter.Apply(method, hooks, callbacks);
        if (callbacks?._shares != null || hooks.Any(h => h.Point is HookKind.Head or HookKind.Return or HookKind.Tail))
            (callbacks ?? new Emitter(method)).Write(hooks);
        callbacks?.FinishCancellation();
        // Tiny headers carry no InitLocals flag. When promoting one, initialize our new
        // slots without changing initialization policy for pre-existing locals or stackalloc.
        if (!hadLocals && body.HasVariables && !body.Instructions.Any(i => i.OpCode == OpCodes.Localloc))
            body.InitLocals = true;
        body.OptimizeMacros();
        var wrappers = hooks.Where(h => h.Point == HookKind.WrapMethod).ToArray();
        if (wrappers.Length != 0) OperationEmitter.WrapMethod(method, wrappers);
    }

    private Emitter(MethodDefinition method)
    {
        _method = method;
        _il = method.Body.GetILProcessor();
        if (method.ReturnType.MetadataType != MetadataType.Void)
            _result = Local(method.ReturnType);
    }

    // Preserve !0 in the member signature. Only the declaring type is instantiated.
    private MethodReference Bind(System.Reflection.MethodBase member)
    {
        var reference = _method.Module.ImportReference(member);
        reference.DeclaringType = _method.Module.ImportReference(member.DeclaringType!)
            .MakeGenericInstanceType(_method.ReturnType);
        return reference;
    }

    private ObjectSlot CreateObjectSlot()
    {
        var module = _method.Module;
        var cancelled = module.ImportReference(typeof(CallbackInfo).GetProperty(nameof(CallbackInfo.IsCancelled))!.GetMethod!);
        if (_result == null)
        {
            var ctor = module.ImportReference(typeof(CallbackInfo).GetConstructor([typeof(bool), typeof(string), typeof(At)])!);
            return new(Local(ctor.DeclaringType), ctor, ctor, cancelled, null);
        }
        var definition = typeof(CallbackInfo<>);
        var head = Bind(definition.GetConstructor([typeof(bool), typeof(string)])!);
        var exit = Bind(definition.GetConstructors().Single(c => c.GetParameters().Length == 5));
        var get = Bind(definition.GetProperty(nameof(CallbackInfo<int>.ReturnValue))!.GetMethod!);
        return new(Local(head.DeclaringType), head, exit, cancelled, get);
    }

    private VariableDefinition Local(TypeReference type)
    {
        var variable = new VariableDefinition(type);
        _method.Body.Variables.Add(variable);
        return variable;
    }

    private void Write(Hook[] hooks)
    {
        var body = _method.Body;
        var first = body.Instructions[0];
        var returns = body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray();
        var after = hooks.Where(h => h.Point is HookKind.Return or HookKind.Tail).ToArray();

        // New code stays outside the original try blocks. A loop to 'first' skips the prologue.
        void Prepend(Instruction instruction) => _il.InsertBefore(first, instruction);
        // Explicitly initialize our own slots even when the host uses SkipLocalsInit.
        // Branches back to the original first instruction never reinitialize them.
        if (_shares != null)
            foreach (var slot in _shares.Values)
            {
                Prepend(_il.Create(OpCodes.Ldloca, slot));
                Prepend(_il.Create(OpCodes.Initobj, slot.VariableType));
            }
        foreach (var hook in hooks.Where(h => h.Point == HookKind.Head)) Invoke(hook, Prepend);
        if (after.Any(h => h.Arguments))
        {
            foreach (var arg in _method.Parameters)
            {
                var slot = Local(arg.ParameterType);
                _snapshot.Add(slot);
                Prepend(_il.Create(OpCodes.Ldarg, arg));
                Prepend(_il.Create(OpCodes.Stloc, slot));
            }
        }
        if (after.Length == 0) return;

        // Ordinary returns still share their epilogue. A physical ret with a sliced,
        // Tail or ordinal handler needs its own ordered chain. Keep each original branch target.
        Instruction? shared = null;
        var specific = after.Where(h => h.Sites.Length != returns.Length)
            .SelectMany(h => h.Sites.Select(ret => (ret, h))).ToLookup(p => p.ret, p => p.h);
        var common = after.Where(h => h.Sites.Length == returns.Length).ToArray();
        foreach (var ret in returns)
        {
            bool unique = specific.Contains(ret);
            if (!unique && common.Length == 0) continue;
            var epilogue = unique ? null : shared;
            if (epilogue == null)
            {
                epilogue = _il.Create(OpCodes.Nop);
                if (!unique) shared = epilogue;
                _il.Append(epilogue);
                foreach (var handler in body.ExceptionHandlers)
                {
                    handler.TryEnd ??= epilogue;
                    handler.HandlerEnd ??= epilogue;
                }
                var selected = unique ? specific[ret].ToHashSet(ReferenceEqualityComparer.Instance) : null;
                var chain = selected == null ? common : after.Where(h => h.Sites.Length == returns.Length || selected.Contains(h));
                foreach (var hook in chain) Invoke(hook, _il.Append);
                if (_result != null) _il.Emit(OpCodes.Ldloc, _result);
                _il.Emit(OpCodes.Ret);
            }
            if (_result == null)
            {
                ret.OpCode = OpCodes.Br;
                ret.Operand = epilogue;
                continue;
            }
            // Store before joining control flow. Two concrete values may implement the
            // same interface but merge to System.Object on the evaluation stack.
            ret.OpCode = OpCodes.Stloc;
            ret.Operand = _result;
            _il.InsertAfter(ret, _il.Create(OpCodes.Br, epilogue));
        }
    }

    // Append only after selecting the original returns, so cancellation skips Return/Tail.
    private void FinishCancellation()
    {
        if (_cancelExit == null) return;
        foreach (var region in _method.Body.ExceptionHandlers)
        {
            region.TryEnd ??= _cancelExit;
            region.HandlerEnd ??= _cancelExit;
        }
        _il.Append(_cancelExit);
        if (_result != null) _il.Emit(OpCodes.Ldloc, _result);
        _il.Emit(OpCodes.Ret);
    }

    internal static void ExtraInputs(ILProcessor il, Hook hook, Emitter? context, Action<Instruction> emit)
    {
        foreach (var capture in hook.Captures)
            emit(il.Create(capture.Writable ? OpCodes.Ldloca : OpCodes.Ldloc, capture.Local));
        foreach (var share in hook.Shares)
            emit(il.Create(OpCodes.Ldloca, context!._shares![share.Key(hook.Id)]));
    }

    internal void Invoke(Hook hook, Action<Instruction> emit)
    {
        if (hook.DirectResult)
        {
            if (!hook.Handler.IsStatic) emit(_il.Create(OpCodes.Ldarg_0));
            emit(_il.Create(OpCodes.Ldloc, _result!));
            if (hook.Arguments)
                foreach (var arg in _snapshot) emit(_il.Create(OpCodes.Ldloc, arg));
            ExtraInputs(_il, hook, this, emit);
            emit(_il.Create(OpCodes.Call, hook.Callee));
            emit(_il.Create(OpCodes.Stloc, _result!));
            return;
        }
        bool head = hook.Point == HookKind.Head;
        bool invoke = hook.Point is HookKind.Invoke or HookKind.Multi;
        At point = invoke ? At.Invoke : head ? At.Head : hook.Point == HookKind.Tail ? At.Tail : At.Return;
        if (invoke && _result != null)
        {
            // This slot is the enclosing return value, never the pending call result.
            emit(_il.Create(OpCodes.Ldloca, _result));
            emit(_il.Create(OpCodes.Initobj, _result.VariableType));
        }
        void Metadata(bool stack)
        {
            emit(_il.Create(OpCodes.Ldstr, hook.CallbackId!));
            if (stack || !head || _result == null)
                emit(_il.Create(OpCodes.Ldc_I4, (int)point));
            if (_result != null && (stack || !head))
                emit(_il.Create(hook.CancelOnSet ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
        }
        var slot = hook.UsesCallbackRef ? null : _object ??= CreateObjectSlot();
        if (slot != null)
        {
            if (!head && _result != null) emit(_il.Create(OpCodes.Ldloc, _result));
            emit(_il.Create(hook.Cancellable ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
            Metadata(false);
            emit(_il.Create(OpCodes.Newobj, head ? slot.HeadCtor : slot.ReturnCtor));
            emit(_il.Create(OpCodes.Stloc, slot.Value));
        }
        else
        {
            // The stack view cannot escape a synchronous handler. Each invocation owns
            // its slots. Initialize explicitly even when the host skips initlocals.
            _flag ??= Local(_method.Module.TypeSystem.Boolean);
            emit(_il.Create(OpCodes.Ldc_I4_0));
            emit(_il.Create(OpCodes.Stloc, _flag));
            if (head && _result != null)
            {
                emit(_il.Create(OpCodes.Ldloca, _result));
                emit(_il.Create(OpCodes.Initobj, _result.VariableType));
            }
        }

        if (hook.Instance || !hook.Handler.IsStatic) emit(_il.Create(OpCodes.Ldarg_0));
        if (hook.Arguments)
        {
            foreach (var arg in _method.Parameters)
            {
                if (!head && !invoke) emit(_il.Create(OpCodes.Ldloc, _snapshot[arg.Index]));
                else
                {
                    var p = hook.Handler.Parameters[arg.Index + (hook.Instance ? 1 : 0)];
                    emit(_il.Create(p.ParameterType.IsByReference ? OpCodes.Ldarga : OpCodes.Ldarg, arg));
                }
            }
        }
        ExtraInputs(_il, hook, this, emit);
        if (slot != null) emit(_il.Create(OpCodes.Ldloc, slot.Value));
        else
        {
            _refCtor ??= _result == null
                ? _method.Module.ImportReference(typeof(CallbackRef).GetConstructors().Single(c => c.GetParameters().Length == 4))
                : Bind(typeof(CallbackRef<>).GetConstructors().Single(c => c.GetParameters().Length == 6));
            emit(_il.Create(hook.Cancellable ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
            emit(_il.Create(OpCodes.Ldloca, _flag!));
            if (_result != null)
            {
                emit(_il.Create(OpCodes.Ldloca, _result));
            }
            Metadata(true);
            // newobj for a value type pushes a value, not a boxed object.
            emit(_il.Create(OpCodes.Newobj, _refCtor));
        }
        emit(_il.Create(OpCodes.Call, hook.Callee));

        if (slot != null && !head && _result != null)
        {
            emit(_il.Create(OpCodes.Ldloc, slot.Value));
            emit(_il.Create(OpCodes.Callvirt, slot.GetValue!));
            emit(_il.Create(OpCodes.Stloc, _result));
        }
        if (!hook.Cancellable) return;
        var next = _il.Create(OpCodes.Nop);
        if (slot == null) emit(_il.Create(OpCodes.Ldloc, _flag!));
        else
        {
            emit(_il.Create(OpCodes.Ldloc, slot.Value));
            emit(_il.Create(OpCodes.Callvirt, slot.IsCancelled));
        }
        emit(_il.Create(OpCodes.Brfalse, next));
        if (invoke)
        {
            // leave discards pending expression operands and runs intervening finally
            // blocks. The fall-through path retains the original stack exactly.
            _cancelExit ??= _il.Create(OpCodes.Nop);
            emit(_il.Create(OpCodes.Leave, _cancelExit));
            emit(next);
            return;
        }
        if (_result != null)
        {
            if (head && slot != null)
            {
                emit(_il.Create(OpCodes.Ldloc, slot.Value));
                emit(_il.Create(OpCodes.Callvirt, slot.GetValue!));
            }
            else emit(_il.Create(OpCodes.Ldloc, _result));
        }
        emit(_il.Create(OpCodes.Ret));
        emit(next);
    }
}
