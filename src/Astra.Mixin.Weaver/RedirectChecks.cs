using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    // Validate even when an optional selector has no instruction to resolve.
    private static void ValidateRedirectDeclaration(Selector selector, MethodDefinition handler,
        Func<string, string, MixinException> fail)
    {
        if (selector.Kind is not (At.ArrayRead or At.ArrayWrite or At.Field)) return;
        var args = handler.Parameters;
        if (args.Any(a => !SafeType(a.ParameterType)) || !SafeType(handler.ReturnType))
            throw fail("AM282", "Redirect inputs and results must be ordinary by-value types.");
        bool returnsVoid = handler.ReturnType.MetadataType == MetadataType.Void;
        if (selector.Kind == At.Field)
        {
            bool write = selector.Access == FieldAccess.Write;
            int skip = args.Count - (write ? 1 : 0);
            if (returnsVoid != write || skip is not (0 or 1) || skip == 1 && !Matches(args[0].ParameterType, selector.Owner))
                throw fail("AM282", "Field reads return the field type. Writes take the field value last and return void. Put any instance receiver first.");
            return;
        }

        var array = (ArrayType)selector.Owner;
        bool read = selector.Kind == At.ArrayRead;
        if (args.Count != (read ? 2 : 3) || !Matches(args[0].ParameterType, array) ||
            !Matches(args[1].ParameterType, handler.Module.TypeSystem.Int32) ||
            (read ? !Matches(handler.ReturnType, array.ElementType) :
                !returnsVoid || !Matches(args[2].ParameterType, array.ElementType)))
            throw fail("AM282", $"Redirect {array.FullName} using T Read(T[] array, int index) or void Write(T[] array, int index, T value).");
    }

    private static void CheckFieldRedirect(Instruction site, FieldReference field, MethodDefinition handler,
        Func<string, string, MixinException> fail)
    {
        bool instance = site.OpCode.Code is Code.Ldfld or Code.Stfld;
        bool write = site.OpCode.Code is Code.Stfld or Code.Stsfld;
        var definition = field.Resolve();
        if (definition == null || definition.IsStatic == instance || definition.IsLiteral ||
            write && definition.IsInitOnly)
            throw fail("AM282", $"Unsupported or read-only field operation at IL_{site.Offset:X4}.");
        if (handler.Parameters.Count != (instance ? 1 : 0) + (write ? 1 : 0) ||
            !Matches(write ? handler.Parameters[^1].ParameterType : handler.ReturnType, GenericTypes.FieldType(field)))
            throw fail("AM282", $"Redirect must match {field.FullName} at IL_{site.Offset:X4}. " +
                "Use a receiver only for an instance operation and match the exact field type.");
    }
}
