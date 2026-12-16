using System.Text.Json;

namespace Astra.Mixin.Cli;

// Offline lookup. Links identify related checks, not a guarantee that the
// compiler can infer the instruction the weaver will actually select.
internal static class DiagnosticHelp
{
    private sealed record Entry(string Code, string[] WeaverCodes, string Advice, string? EditorFix = null);

    private static readonly Entry[] Entries =
    [
        new("ASA001", ["AM110","AM116","AM124"], "Declare a public top-level non-generic mixin. Use a public static synchronous void callback."),
        new("ASA002", ["AM125"], "End the signature with CallbackInfo or CallbackRef. For a result T, use CallbackInfo<T> or CallbackRef<T> by value.",
            "Correct the callback type or add a missing callback when the other inputs already match."),
        new("ASA003", ["AM120"], "Select an overload with ParameterTypes = new[] { typeof(int) }. For no arguments use new System.Type[0].",
            "Add ParameterTypes when exactly one ordinary overload matches the handler."),
        new("ASA004", ["AM123","AM126","AM127","AM128"], "Check the receiver and all target arguments. Only Head permits ref inputs. ModifyReturnValue takes T first and optionally all target arguments by value."),
        new("ASA005", ["AM131","AM135","AM137","AM260","AM261"], "Check Owner, Member, Shift and slices. AtOrdinal selects within one selector, Ordinal after union. Use a positive AssignmentWindow on InvokeAssign."),
        new("ASA006", ["AM136"], "Use a void observer with by-value inputs. Only cancellable Invoke takes a final CallbackInfo or CallbackRef matching the enclosing method."),
        new("ASA007", ["AM138"], "Match the receiver, arguments and result. End with the corresponding Func or Action continuation."),
        new("ASA008", ["AM139"], "Return the same type as the single value input of an expression or local transform."),
        new("ASA009", ["AM170"], "Give each merged member one role. Move initializer expressions to Unique fields."),
        new("ASA010", ["AM175"], "Use an instance target for a merged instance handler and omit CaptureInstance."),
        new("ASA011", ["AM180"], "Use a public, fully closed interface with abstract instance methods, properties or events."),
        new("ASA012", ["AM183"], "Keep an Overwrite method synchronous, non-virtual and by value, with no other patch role."),
        new("ASA013", ["AM190"], "Use non-cancellable At.Return for constructors. Static constructors only take the callback."),
        new("ASA014", ["AM191"], "Leave template constructors empty. Use Unique initializers or a constructor return hook."),
        new("ASA015", ["AM194"], "Set Require >= 0, Allow >= Require and Expect >= -1, or omit Allow."),
        new("ASA016", ["AM195","AM196"], "Use the same Min and Max for the same named Group. Count selected handler and target pairs per class."),
        new("ASA017", ["AM115","AM199"], "Use one patch attribute and distinct AlsoTarget selectors with non-null parameter types."),
        new("ASA018", ["AM210","AM211","AM212","AM213","AM283"], "Put distinct LocalCapture inputs before Share and the callback. Use ref only with Writable = true. Inspect slots and names with locals.",
            "Add ref to the parameter of an explicitly writable capture."),
        new("ASA019", ["AM214"], "Use a void ModifyArgs handler with one ref parameter per input and an optional by-value receiver first."),
        new("ASA020", ["AM220"], "Match the target method and include its receiver for instance targets. Append the matching continuation."),
        new("ASA021", ["AM222"], "Use a vector T[] and a transform T Change(T value) or T Change(T[] array, int index, T value)."),
        new("ASA022", ["AM221"], "Use a concrete non-generic class for newobj. Remove CaptureReceiver from creation points."),
        new("ASA023", ["AM250","AM251"], "Use a registered lowercase dotted point ID. Remove built-in member filters from At.Custom."),
        new("ASA024", ["AM270"], "Check shadow aliases and prefix. Choose DeclaringType or SearchBaseTypes, never both."),
        new("ASA025", ["AM272"], "Set UniqueConflict to Isolate, Rename or Error."),
        new("ASA026", ["AM274"], "Check the interface prefix, including inherited methods, indexers and property accessors."),
        new("ASA027", ["AM130"], "Match the input and result to the literal type. Use a non-null supported constant."),
        new("ASA028", ["AM282"], "Match field or vector access mode. Supply the receiver for an instance field and the value last for a write."),
        new("ASA029", ["AM300","AM301","AM302"], "Use distinct slice IDs. Bind each slice on the same handler and specify at least one boundary."),
        new("ASA030", ["AM113","AM310","AM330"], "Use distinct closed classes in Mixin or a simple assembly name and deployed class name in OptionalMixin."),
        new("ASA031", ["AM311"], "Use a nonblank callback ID. CancelOnSet requires a cancellable typed Return or Tail callback."),
        new("ASA032", ["AM320"], "Choose MixinSide.Any, Client or Server and configure the host side."),
        new("ASA033", ["AM121","AM330","AM331","AM334"], "Specify all type arguments in order. GenericArguments selects the host method. CallGenericArguments selects a method call."),
        new("ASA034", ["AM120"], "Check the declared target name and substituted ParameterTypes. Use Require = 0 only for an intentionally optional target."),
        new("ASA035", ["AM332"], "Check class, struct, new(), base and interface constraints after type substitution. Supply a compatible closed type."),
        new("ASA036", ["AM333"], "On a closed target use directly declared shadows and ordinary hooks. Avoid layout changes, constructors, interfaces, overwrites and wrappers."),
        new("ASA037", ["AM130","AM131","AM133"], "Select a zero-based ModifyArg index when several inputs share the same type. Match that input or supply all inputs in order."),
        new("ASA038", ["AM130","AM131","AM133"], "For a call Redirect, match every argument and the result. Put the receiver first only for instance calls. Check CallParameterTypes."),
        new("ASA039", ["AM121"], "Choose an ordinary synchronous managed method with a body, by-value parameters and a supported result."),
        new("ASA040", ["AM171","AM183"], "Check the declared Shadow or Overwrite member's name, static mode, result and argument types. Review aliases on the actual owner."),
        new("ASA041", ["AM215"], "Return bool. Match the receiver and all inputs of the void call or field write."),
        new("ASA042", ["AM216"], "Return the exact receiver type and take that type first, optionally followed by all operation inputs."),
        new("ASA043", ["AM217","AM218"], "Use distinct Share IDs and ordinary ref parameters before the callback. A slot has one type per target invocation.",
            "Add ref to a shared parameter."),
        new("ASA044", ["AM219"], "Put Surrogate on a same-name overload. Keep one matching alternative for each unsupported target signature."),
        new("ASA045", ["AM340"], "Pair one Expression with ModifyExpressionValue(method) or WrapOperation(method). Use deployed names, $0, $1 or a typed Definition. Capture a single operation with @(...)."),
        new("ASA046", ["AM341"], "Use Unique, opt in to AutoMerge for private declarations, or bind the accessors through MixinInterface. Do not mark the generated storage again."),
        new("ASA047", ["AM342"], "Use a synchronous Unique helper with by-value arguments and result. Keep ref, unsafe and byref-like types outside its signature."),
        new("ASA048", ["AM343"], "Use a private helper class inside the AutoMerge template. Keep it non-generic, derive from object and avoid further nesting."),
        new("ASA049", ["AM344"], "Match the exact signature of a concrete inherited virtual method. Check for a sealed override or a declaration on the target."),
        new("ASA050", ["AM345"], "Apply Intrinsic to an ordinary instance method implementing a direct or prefixed MixinInterface slot."),
        new("ASG001", [], "Use a partial target and a single ordinary source annotated with GenerateMixin in the same compilation."),
        new("ASG002", [], "Rename one of the colliding members before composing the source types."),
        new("ASG003", ["AM313"], "Declare a public static partial bridge in a top-level static partial class. Use an explicit owner for static access."),
        new("ASG004", ["AM290"], "Check the mapping JSON, format, environment and duplicate names in *.astra-map.json."),
        new("ASG005", ["AM292","AM293","AM294"], "Check the development assembly and disambiguate mapped methods by their CLR parameter lists."),
        new("ASG006", ["AM313"], "Match the field type and static mode. A setter requires a writable field."),
        new("ASG007", ["AM313"], "Select an exact declared signature. For a factory use Invoker(Constructors.Instance), return its concrete type and match all constructor inputs."),
        new("ASG008", ["AM313"], "Use GetX, SetX or IsX for fields and InvokeX or CallX for methods. When names conflict or metadata is incomplete, supply the exact name."),
        new("ASB001", [], "Target net11.0 in the mod project and build with the .NET 11 SDK. Earlier managed game DLLs may work under a compatible .NET 11 host. Verify the game runtime separately.")
    ];

    public static int Show(string? topic, bool json, bool weaver)
    {
        string? code = topic?.ToUpperInvariant();
        // Keep the legacy compiler catalogue and reverse lookups stable for editor clients.
        Entry[] selection = weaver ? [] :
            Entries.Where(e => code == null || e.Code == code || e.WeaverCodes.Contains(code)).ToArray();
        if (selection.Length == 0 && (weaver || code?.StartsWith("AM", StringComparison.Ordinal) == true))
            selection = WeaverHelp.Advice.Where(pair => code == null || pair.Key == code)
                .Select(pair => new Entry(pair.Key, [], pair.Value)).ToArray();
        if (selection.Length == 0)
            throw new UsageException($"No {(weaver ? "weaver " : "")}guidance for '{code}'.", "explain");
        if (json) Console.WriteLine(JsonSerializer.Serialize(selection, new JsonSerializerOptions { WriteIndented = true }));
        else foreach (var entry in selection)
        {
            Console.WriteLine($"{entry.Code}  {entry.Advice}");
            if (entry.EditorFix != null) Console.WriteLine($"  Editor  {entry.EditorFix}");
            if (entry.WeaverCodes.Length != 0) Console.WriteLine($"  Weaver  {string.Join(", ", entry.WeaverCodes)}");
        }
        return 0;
    }
}
