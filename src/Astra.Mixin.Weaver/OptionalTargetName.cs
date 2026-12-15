namespace Astra.Mixin;

// Linked into the analyzer so malformed names cannot silently look like an absent feature.
internal static class OptionalTargetName
{
    public static bool Valid(string? assembly, string? typeName) =>
        !string.IsNullOrWhiteSpace(assembly) && assembly == assembly.Trim() &&
        !assembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
        !assembly.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        !assembly.Any(c => char.IsControl(c) || "/\\:*,?<>|\"".Contains(c)) &&
        !string.IsNullOrWhiteSpace(typeName) &&
        typeName.Split('.', '+').All(part => part.Length > 0 && (char.IsLetter(part[0]) || part[0] == '_') &&
            part.All(c => char.IsLetterOrDigit(c) || c == '_'));
}
