using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

/// <summary>One private nested type per call site. Each link is an open static delegate.</summary>
internal static class OperationEmitter
{
    // Install the outer chain last so next() re-enters all ordinary hooks, including Head.
    // Keep the original method token for virtual dispatch, recursive calls and interface maps.
    internal static void WrapMethod(MethodDefinition method, Hook[] wrappers)
    {
        var owner = method.DeclaringType;
        string name = $"<>AstraBody_{method.MetadataToken.RID:X}";
        while (owner.Methods.Any(m => m.Name == name)) name += "_";
        var inner = new MethodDefinition(name, MethodAttributes.Private | MethodAttributes.HideBySig, method.ReturnType)
        { IsStatic = method.IsStatic, HasThis = method.HasThis };
        foreach (var p in method.Parameters)
            inner.Parameters.Add(new ParameterDefinition(p.Name, ParameterAttributes.None, p.ParameterType));
        owner.Methods.Add(inner);
        BodyCopy.Copy(method, inner, static t => t, static op => op);

        var entry = Build(method, 0, method.IsStatic ? OpCodes.Call : OpCodes.Callvirt, inner, wrappers, null);
        method.Body = new MethodBody(method);
        var il = method.Body.GetILProcessor();
        if (method.HasThis) il.Emit(OpCodes.Ldarg_0);
        foreach (var p in method.Parameters) il.Emit(OpCodes.Ldarg, p);
        il.Emit(OpCodes.Call, entry);
        il.Emit(OpCodes.Ret);
    }

    internal static MethodDefinition Build(MethodDefinition host, int offset, OpCode opcode,
        MethodReference call, Hook[] wrappers, Hook? redirect)
    {
        var module = host.Module;
        var owner = host.DeclaringType;
        bool create = opcode == OpCodes.Newobj;
        bool receiver = call.HasThis && !create;
        var signature = GenericTypes.EffectiveCall(call);
        var result = create ? call.DeclaringType : signature.ReturnType;
        string name = $"<>AstraOperation_{host.MetadataToken.RID:X}_{offset:X}";
        while (owner.NestedTypes.Any(t => t.Name == name)) name += "_";
        var chain = new TypeDefinition("", name,
            TypeAttributes.NestedPrivate | TypeAttributes.Abstract | TypeAttributes.Sealed, module.TypeSystem.Object);
        owner.NestedTypes.Add(chain);

        // CLR type initialization publishes the entire immutable chain once, even on
        // concurrent first use. No host instance, argument or callback is captured.
        var init = new MethodDefinition(".cctor", MethodAttributes.Private | MethodAttributes.Static |
            MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void);
        chain.Methods.Add(init);
        var setup = init.Body.GetILProcessor();

        MethodDefinition Link(string label, MethodAttributes visibility)
        {
            var link = new MethodDefinition(label, visibility | MethodAttributes.Static | MethodAttributes.HideBySig,
                result);
            chain.Methods.Add(link);
            if (receiver) link.Parameters.Add(new ParameterDefinition(call.DeclaringType));
            foreach (var arg in signature.Parameters) link.Parameters.Add(new ParameterDefinition(arg.ParameterType));
            var il = link.Body.GetILProcessor();
            foreach (var parameter in link.Parameters) il.Emit(OpCodes.Ldarg, parameter);
            return link;
        }

        var next = Link("Original", MethodAttributes.Private);
        var terminal = next.Body.GetILProcessor();
        if (redirect == null) terminal.Emit(opcode, call);
        else terminal.Emit(OpCodes.Call, redirect.Callee);
        terminal.Emit(OpCodes.Ret);

        // Construct inside out. The first sorted handler runs outermost and may call
        // the next link zero, one or multiple times with explicitly supplied inputs.
        for (int i = wrappers.Length - 1; i >= 0; i--)
        {
            var handler = wrappers[i].Callee;
            var type = handler.Parameters[^1].ParameterType;
            var field = new FieldDefinition($"Next{i}", FieldAttributes.Private | FieldAttributes.Static |
                FieldAttributes.InitOnly, type);
            chain.Fields.Add(field);
            var ctor = new MethodReference(".ctor", module.TypeSystem.Void, type) { HasThis = true };
            ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
            ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.IntPtr));
            setup.Emit(OpCodes.Ldnull);
            setup.Emit(OpCodes.Ldftn, next);
            setup.Emit(OpCodes.Newobj, ctor);
            setup.Emit(OpCodes.Stsfld, field);

            next = Link($"Invoke{i}", i == 0 ? MethodAttributes.Assembly : MethodAttributes.Private);
            var il = next.Body.GetILProcessor();
            il.Emit(OpCodes.Ldsfld, field);
            il.Emit(OpCodes.Call, handler);
            il.Emit(OpCodes.Ret);
        }
        setup.Emit(OpCodes.Ret);
        return next;
    }
}
