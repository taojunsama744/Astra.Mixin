using Astra.Mixin;

namespace Receipt.Points;

// This extension has no reference to the host, the mod, Mono.Cecil or the weaver.
// Match a literal immediately before a particular call, within the given slice.
public class NamedLine : InjectionPoint
{
    public NamedLine() : this("1") { }
    protected NamedLine(string revision) : base("receipt.named", revision) { }

    public override IEnumerable<int> Find(InjectionPointContext context)
    {
        if (context.Argument == null) throw new ArgumentException("A product name is required.");
        var offsets = context.Candidates.Select(c => c.Offset).ToHashSet();
        var body = context.Instructions;
        for (int i = 1; i < body.Count; i++)
        {
            var call = body[i];
            if (offsets.Contains(call.Offset) && call is
                {
                    OpCode: "call", OwnerAssembly: "Receipt.App",
                    Owner: "Receipt.Till", Member: "Line", Signature: "System.Int32 Receipt.Till::Line(System.Int32,System.String)"
                } &&
                body[i - 1].StringValue == context.Argument)
                yield return call.Offset;
        }
    }
}

// A second explicit registration for the baseline exercise. Same selected IL, different rule identity.
public sealed class RevisedLine() : NamedLine("2");
