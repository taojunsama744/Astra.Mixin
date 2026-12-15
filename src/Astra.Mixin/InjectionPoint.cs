namespace Astra.Mixin;

/// <summary>
/// A read-only view of one original IL instruction. Member signatures include parameter types.
/// StringValue is the actual ldstr operand. Do not log private literals.
/// </summary>
public sealed record InjectionInstruction(int Offset, string OpCode, string? OwnerAssembly, string? Owner,
    string? Member, string? Signature, int? Int32Value, string? StringValue, int? LocalIndex);

/// <summary>
/// Instructions is the ordered union of the requested slices. Candidates is the eligible subset.
/// Adjacent entries can be separated by a gap. Use Slices to check the original ranges.
/// Offsets are byte offsets in the original method body, never indices into either list.
/// </summary>
public sealed record InjectionPointContext(string TargetAssembly, string Target, string? Argument,
    IReadOnlyList<InjectionInstruction> Instructions, IReadOnlyList<InjectionInstruction> Candidates)
{
    /// <summary>Side and feature flags for this planning request.</summary>
    public MixinEnvironment Environment { get; init; } = new();
    /// <summary>Inclusive ranges used by this request. Empty when no slice was declared.</summary>
    public IReadOnlyList<InjectionPointSlice> Slices { get; init; } = [];
}

/// <summary>One selected range in the original IL, with an empty ID for the default range.</summary>
public sealed record InjectionPointSlice(string Id, int StartOffset, int EndOffset);

/// <summary>
/// A trusted planning extension. Return unique offsets from Candidates. The planner restores original
/// IL order before checking counts and selecting Ordinal. Implementations should be deterministic.
/// Register instances per request. Change Revision if external configuration affects the rule.
/// </summary>
public abstract class InjectionPoint(string id, string revision = "1")
{
    /// <summary>The registered selector ID used by the Point property on a patch.</summary>
    public string Id { get; } = id;
    /// <summary>The rule revision stored in plans for upgrade comparisons.</summary>
    public string Revision { get; } = revision;

    /// <summary>Return unique byte offsets from the eligible candidates. The planner restores the original IL order.</summary>
    public abstract IEnumerable<int> Find(InjectionPointContext context);
}
