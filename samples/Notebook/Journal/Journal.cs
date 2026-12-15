using Astra.Mixin;

namespace Notebook.Journal;

[Mixin(typeof(Note), Id = "notebook.journal")]
public class Journal
{
    [Unique] private static int next = 100;
    [Unique] private readonly int number = Next();
    [Unique] private readonly List<string> history = new();

    [Unique] private static int Next() => Interlocked.Increment(ref next);

    [Inject(Constructors.Static, At.Return)]
    public static void Ready(CallbackInfo ci) => Console.WriteLine($"Journal ready at {next}");

    [Inject(Constructors.Instance, At.Return, ParameterTypes = new[] { typeof(string) })]
    private void Open(string title, CallbackInfo ci) => history.Add(title);

    [Inject(Constructors.Instance, At.Return, ParameterTypes = new Type[0])]
    private void MarkDefault(CallbackInfo ci) => history.Add("auto");

    [Inject(nameof(Note.Write), At.Return)]
    private void Record(string text, CallbackInfo ci) => history.Add(text);

    [ModifyReturnValue(nameof(Note.Read))]
    private string Show(string latest) => $"{latest}#{number}[{string.Join(">", history)}]";
}
