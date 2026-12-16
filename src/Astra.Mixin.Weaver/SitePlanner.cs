using Mono.Cecil;
using Mono.Cecil.Cil;
using Astra.Mixin.Patterns;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    private static Hook PlanSite(string id, int priority, TargetInfo info, MethodDefinition handler,
        CustomAttribute patch, At? point, int captureCount, MatchPolicy policy, PointBinding? custom, Observer? observer,
        StringFilter? stringFilter, ExpressionPattern? expression, SliceWindows slices, Func<string, string, MixinException> fail)
    {
        var method = info.Method;
        if (!handler.IsPublic || !handler.IsStatic || handler.HasGenericParameters ||
            !handler.HasBody || IsStateMachine(handler))
            throw fail("AM130", "Expected a public static non-generic synchronous handler.");

        var window = slices.Window;
        var args = patch.ConstructorArguments;
        var kind = point switch
        {
            At.Jump => HookKind.Jump,
            At.Constant => HookKind.Constant,
            At.InvokeAssign => HookKind.InvokeAssign,
            At.Custom => HookKind.Custom,
            At.Invoke => HookKind.Invoke,
            At.Field => HookKind.Field,
            At.NewObject => HookKind.NewObject,
            At.ArrayRead => HookKind.ArrayRead,
            At.ArrayWrite => HookKind.ArrayWrite,
            _ when Is<ModifyArrayAttribute>(patch) => HookKind.ModifyArray,
            _ when Is<ModifyConstantAttribute>(patch) => HookKind.ModifyConstant,
            _ when Is<ModifyArgAttribute>(patch) => HookKind.ModifyArg,
            _ when Is<ModifyArgsAttribute>(patch) => HookKind.ModifyArgs,
            _ when Is<ModifyVariableAttribute>(patch) => HookKind.ModifyVariable,
            _ when Is<ModifyExpressionValueAttribute>(patch) => HookKind.ModifyExpressionValue,
            _ when Is<WrapOperationAttribute>(patch) => HookKind.WrapOperation,
            _ when Is<WrapWithConditionAttribute>(patch) => HookKind.WrapWithCondition,
            _ when Is<ModifyReceiverAttribute>(patch) => HookKind.ModifyReceiver,
            _ => HookKind.Redirect
        };
        int? index = null;
        int? local = null;
        int? localRank = null;
        LocalName? localSymbol = null;
        LocalAccess? operation = null;
        At? selectedOperation = null;
        ArrayType? array = null;
        Shift? shift = null;
        FieldAccess? access = null;
        bool instance = false, arguments = false;
        bool cancellable = point == At.Invoke && Option<bool>(patch, "Cancellable");
        bool stackCallback = false;
        bool captureReceiver = Option<bool>(patch, "CaptureReceiver");
        Func<Instruction, bool> matches;
        string description;

        HashSet<Instruction>? inverted = null;
        if (expression != null)
        {
            // Input changes on a write must precede wrappers and redirects. A
            // captured operation inside the RHS keeps its own producer stage.
            if (kind == HookKind.ModifyExpressionValue && expression.Target.Kind == ExpressionPattern.Form.Store)
                selectedOperation = At.ArrayWrite;
            arguments = kind == HookKind.ModifyExpressionValue && handler.Parameters.Count > 1;
            if (arguments && !ParametersMatch(handler, 1, method.Parameters))
                throw fail("AM139", "After the expression value, supply all or none of the enclosing method arguments by value.");
            inverted = [];
            matches = info.Expressions.Select(expression, window.Range, inverted).Contains;
            description = ExpressionPattern.Prefix + expression.Text;
        }
        else if (kind == HookKind.ModifyConstant)
        {
            (description, matches) = TransformLiteral(patch, handler, fail);
        }
        else if (kind == HookKind.ModifyVariable)
        {
            var (selector, mode) = ReadVariable(patch, handler, fail);
            local = ResolveVariable(window, selector, mode, policy.Require == 0, fail, out localSymbol);
            localRank = selector.TypeOrdinal;
            operation = mode;
            matches = i => local != null && LocalSlot(i, mode) == local &&
                (localSymbol == null || localSymbol.Contains(i.Offset)) &&
                (localRank == null && localSymbol == null || info.Flow.IsReachable(i));
            description = $"{mode} " + (local == null ? selector.Type.FullName : $"V_{local}");
        }
        else if (observer != null)
        {
            selectedOperation = observer.Operation;
            if (selectedOperation == null) kind = HookKind.Multi;
            shift = observer.Phase;
            access = observer.Access;
            matches = slices.Multiple ? slices.Match : i => observer.Match(i, info);
            description = observer.Description;
            instance = Option<bool>(patch, "CaptureInstance");
            int skip = instance ? 1 : 0;
            if (cancellable)
            {
                if (!CallbackType(handler.Parameters.LastOrDefault()?.ParameterType, out stackCallback, out var resultType) ||
                    (resultType == null ? method.ReturnType.MetadataType != MetadataType.Void : !Matches(resultType, method.ReturnType)))
                    throw fail("AM136", $"End the handler with a by-value callback matching the enclosing return type {method.ReturnType.FullName}.");
            }
            int trailing = captureCount + (cancellable ? 1 : 0);
            arguments = handler.Parameters.Count - trailing > skip;
            if (handler.ReturnType.MetadataType != MetadataType.Void ||
                (instance && (method.IsStatic || handler.Parameters.Count <= trailing ||
                    !MatchesReceiver(handler, handler.Parameters[0].ParameterType, info.Receiver))) ||
                (arguments && !ParametersMatch(handler, skip, method.Parameters, trailing)))
                throw fail("AM136", "A site observer returns void and takes the optional host instance, " +
                    "then all or none of the enclosing method arguments by value. Only cancellable Invoke takes a final callback.");
        }
        else
        {
            var selector = kind == HookKind.ModifyArray ? ArraySelector(patch, handler, captureCount, fail) :
                OperationSelector(patch, fail);
            if (selector.Kind == At.Field) access = selector.Access;
            if (kind == HookKind.Redirect) ValidateRedirectDeclaration(selector, handler, fail);
            selectedOperation = selector.Kind;
            matches = i => selector.Accepts(i, info, fail) && (stringFilter == null || stringFilter.Matches(i, info));
            description = $"{selector.Owner.FullName}::{selector.Member}{GenericSuffix(selector.Arguments)}";
            if (stringFilter != null) description += $" {stringFilter.Description}";
        }

        var sites = window.Find(matches, custom, policy, description, fail, out var candidates);
        if (sites.Length == 0)
            CheckMissing(handler, patch, point, false, info.Receiver, null, false, captureCount, fail);

        foreach (var site in sites)
        {
            if (expression != null)
            {
                if (kind == HookKind.WrapOperation)
                {
                    info.Expressions.CheckWrapperSite(site, handler, fail);
                    continue;
                }
                var resultType = info.Expressions.Result(site);
                if (!Matches(handler.ReturnType, resultType))
                    throw fail("AM139", $"Expression '{expression.Text}' at IL_{site.Offset:X4} needs {resultType.FullName} as its first input and result.");
                continue;
            }
            if (cancellable && !CanLeave(method, site))
                throw fail("AM136", $"Cannot return from a filter, fault or finally at IL_{site.Offset:X4}. Select another call.");
            if (kind == HookKind.ModifyVariable && localRank != null && operation == LocalAccess.Load &&
                !info.Flow.DefinitelyStored(site, local!.Value))
                throw fail("AM213", $"Cannot prove V_{local} was stored on every path to IL_{site.Offset:X4}.");
            if (kind is HookKind.ModifyConstant or HookKind.ModifyVariable) continue;
            if (site.Previous?.OpCode.OpCodeType == OpCodeType.Prefix)
                throw fail("AM132", $"Prefixed instructions are unsupported at IL_{site.Offset:X4}.");
            if (site.Operand is Instruction || IsLiteral(site)) continue;
            if (selectedOperation is At.ArrayRead or At.ArrayWrite)
            {
                array ??= info.Stack.ResolveVector(site, fail);
                if (kind == HookKind.WrapOperation) CheckArrayWrapper(site, array, handler, fail);
                continue;
            }
            if (site.Operand is FieldReference field)
            {
                if (field.DeclaringType is TypeSpecification and not GenericInstanceType || !SafeType(GenericTypes.FieldType(field)) ||
                    (site.OpCode.Code is Code.Ldfld or Code.Stfld && field.DeclaringType.IsValueType))
                    throw fail("AM132", $"Unsupported field at IL_{site.Offset:X4}: {field.FullName}.");
                if (kind == HookKind.ModifyExpressionValue) CheckTransform(handler, GenericTypes.FieldType(field), fail);
                if (kind == HookKind.WrapOperation) CheckFieldWrapper(method, site, field, handler, fail);
                if (kind == HookKind.Redirect) CheckFieldRedirect(site, field, handler, fail);
                if (kind is HookKind.ModifyReceiver or HookKind.WrapWithCondition)
                    CheckFieldOperation(method, site, field, handler, kind, fail);
                continue;
            }

            var call = GenericTypes.EffectiveCall((MethodReference)site.Operand);
            bool create = site.OpCode.Code == Code.Newobj;
            if (create && selectedOperation == At.Custom) CheckCreatedType(call.DeclaringType, fail);
            bool receiver = call.HasThis && !create;
            var result = create ? call.DeclaringType : call.ReturnType;
            if (call.HasGenericParameters || call.DeclaringType is TypeSpecification and not GenericInstanceType ||
                call.DeclaringType.ContainsGenericParameter ||
                (create ? !call.HasThis || call.ReturnType.MetadataType != MetadataType.Void : call.Name is ".ctor" or ".cctor") ||
                call.CallingConvention != MethodCallingConvention.Default ||
                (call.HasThis && call.DeclaringType.IsValueType) || !SafeType(call.ReturnType) ||
                call.Parameters.Any(p => !SafeType(p.ParameterType)))
                throw fail("AM132", $"Unsupported call signature at IL_{site.Offset:X4}: {call.FullName}.");

            if (kind == HookKind.ModifyExpressionValue) CheckTransform(handler, result, fail);
            if (kind == HookKind.WrapOperation) CheckWrapper(method, site, call, handler, fail);
            if (receiver && kind is HookKind.WrapWithCondition or HookKind.ModifyReceiver &&
                RestrictedReceiver(method, ((MethodReference)site.Operand).Resolve()))
                throw fail(kind == HookKind.WrapWithCondition ? "AM215" : "AM216",
                    $"Cannot spill a protected or unresolved receiver at IL_{site.Offset:X4}: {call.FullName}.");
            if (kind == HookKind.WrapWithCondition &&
                (result.MetadataType != MetadataType.Void || handler.ReturnType.MetadataType != MetadataType.Boolean ||
                 !ParametersMatch(handler, receiver ? 1 : 0, call.Parameters) ||
                 receiver && !Matches(handler.Parameters[0].ParameterType, call.DeclaringType)))
                throw fail("AM215", $"Return bool and match the receiver and inputs of a void call: {call.FullName} at IL_{site.Offset:X4}.");
            if (kind == HookKind.ModifyReceiver &&
                (!receiver || site.OpCode.Code != Code.Callvirt || !Matches(handler.ReturnType, call.DeclaringType) ||
                 !handler.HasParameters || !Matches(handler.Parameters[0].ParameterType, call.DeclaringType) ||
                 handler.Parameters.Count > 1 && !ParametersMatch(handler, 1, call.Parameters)))
                throw fail("AM216", $"Use an instance callvirt and transform its exact receiver type, optionally taking all call inputs: {call.FullName} at IL_{site.Offset:X4}.");
            if (kind == HookKind.ModifyArgs)
            {
                int skip = captureReceiver ? 1 : 0;
                if (captureReceiver && !receiver || handler.Parameters.Count - captureCount - skip != call.Parameters.Count ||
                    call.Parameters.Any(p => handler.Parameters[skip + p.Index].ParameterType is not ByReferenceType reference ||
                        !Matches(reference.ElementType, p.ParameterType)))
                    throw fail("AM214", $"ModifyArgs must match every argument of {call.FullName} at IL_{site.Offset:X4}. " +
                        "CaptureReceiver requires an instance call.");
            }
            if (kind == HookKind.ModifyArg)
            {
                int selected = CheckArgument(call, handler, args.Count == 4 ? (int)args[3].Value : null, captureReceiver, fail);
                if (index != null && index != selected)
                    throw fail("AM133", "Inferred indices differ across sites. Specify CallParameterTypes or an explicit index.");
                index = selected;
            }
            if (kind == HookKind.Redirect &&
                (!Matches(result, handler.ReturnType) ||
                 !ParametersMatch(handler, receiver ? 1 : 0, call.Parameters) ||
                 (receiver && !Matches(handler.Parameters[0].ParameterType, call.DeclaringType))))
                throw fail("AM133", $"Redirect must match {call.FullName} with its receiver first for instance calls.");
        }
        Instruction[] calls = [];
        if (kind == HookKind.InvokeAssign)
        {
            calls = sites;
            sites = AssignmentAnchors(info, calls, slices, Option<int?>(patch, "AssignmentWindow") ?? 1,
                Option<bool>(patch, "RequireStore"), fail);
        }
        return new Hook(id, info, handler, kind, priority, Option<int>(patch, "Order"), cancellable,
            instance, arguments, sites, index)
        {
            UsesCallbackRef = stackCallback,
            InvertedBranches = inverted,
            Expression = expression?.Text,
            CallbackId = cancellable ? Option<string>(patch, "Id") ?? method.Name : null,
            CancelOnSet = cancellable && method.ReturnType.MetadataType != MetadataType.Void,
            Candidates = candidates.Length,
            Slices = slices.Report(candidates),
            Shift = shift,
            Access = access,
            Slice = window.Range,
            CaptureReceiver = captureReceiver,
            CustomPoint = custom?.Report,
            Calls = calls,
            LocalIndex = local,
            LocalTypeOrdinal = localRank,
            LocalSymbol = localSymbol,
            LocalAccess = operation,
            Operation = selectedOperation,
            Array = array,
            ArrayContext = kind == HookKind.ModifyArray && handler.Parameters.Count - captureCount == 3
        };
    }

    internal static bool CanLeave(MethodDefinition method, Instruction site)
    {
        foreach (var handler in method.Body.ExceptionHandlers)
        {
            if (handler.FilterStart is { } filter && site.Offset >= filter.Offset && site.Offset < handler.HandlerStart.Offset)
                return false;
            if (handler.HandlerType is ExceptionHandlerType.Finally or ExceptionHandlerType.Fault &&
                site.Offset >= handler.HandlerStart.Offset && (handler.HandlerEnd == null || site.Offset < handler.HandlerEnd.Offset))
                return false;
        }
        return true;
    }

    private static bool ParametersMatch(MethodDefinition handler, int skip, IList<ParameterDefinition> expected, int trailing = 0)
    {
        if (handler.Parameters.Count != expected.Count + skip + trailing) return false;
        for (int i = 0; i < expected.Count; i++)
            if (!Matches(handler.Parameters[i + skip].ParameterType, expected[i].ParameterType)) return false;
        return true;
    }

    private static int CheckArgument(MethodReference call, MethodDefinition handler, int? explicitIndex,
        bool receiver, Func<string, string, MixinException> fail)
    {
        int skip = receiver ? 1 : 0;
        if (receiver && (!call.HasThis || handler.Parameters.Count == 0 ||
                         !Matches(handler.Parameters[0].ParameterType, call.DeclaringType)))
            throw fail("AM133", "CaptureReceiver requires the declaring type of an instance call as first parameter.");

        int index;
        if (explicitIndex is int provided) index = provided;
        else
        {
            var matches = Enumerable.Range(0, call.Parameters.Count)
                .Where(i => Matches(call.Parameters[i].ParameterType, handler.ReturnType)).ToArray();
            if (matches.Length != 1)
                throw fail("AM133", $"Return type matches {matches.Length} parameters of {call.FullName}. Specify an index.");
            index = matches[0];
        }
        if (index < 0 || index >= call.Parameters.Count || !Matches(handler.ReturnType, call.Parameters[index].ParameterType))
            throw fail("AM133", $"Invalid index or return type for argument {index} of {call.FullName}.");
        if (!(handler.Parameters.Count == skip + 1 && Matches(handler.Parameters[skip].ParameterType, handler.ReturnType)) &&
            !ParametersMatch(handler, skip, call.Parameters))
            throw fail("AM133", $"Supply argument {index} alone or all call arguments in order for {call.FullName}.");
        return index;
    }

    private static int? Integer(Instruction i) => i.OpCode.Code switch
    {
        Code.Ldc_I4 => (int)i.Operand,
        Code.Ldc_I4_S => (sbyte)i.Operand,
        Code.Ldc_I4_M1 => -1,
        >= Code.Ldc_I4_0 and <= Code.Ldc_I4_8 => i.OpCode.Code - Code.Ldc_I4_0,
        _ => null
    };
}
