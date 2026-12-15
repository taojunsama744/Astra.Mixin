using System.Reflection.Metadata;
using Code = Mono.Cecil.Cil.Code;
using MethodDefinition = Mono.Cecil.MethodDefinition;

namespace Astra.Mixin.Weaver;

// Request-local, diagnostic-only. Never attach symbols to the Cecil modules that
// will be emitted. A symbol file is optional and must not affect plan identity.
internal sealed class ConflictSources(PortableSymbols symbols)
{
    private readonly Dictionary<MethodDefinition, string?> _locations = [];

    internal string Describe(IEnumerable<(string Id, MethodDefinition Method)> handlers)
    {
        var lines = new List<string>();
        foreach (var (id, method) in handlers)
        {
            if (!_locations.TryGetValue(method, out var location))
                _locations[method] = location = Locate(method);
            if (location != null)
                lines.Add($"\n  {location}  [{id}] {method.DeclaringType.Name}::{method.Name}");
        }
        return string.Concat(lines);
    }

    private string? Locate(MethodDefinition method) =>
        symbols.Read<string>(method, (pdb, token) =>
        {
            var points = pdb.GetMethodDebugInformation(token).GetSequencePoints().GetEnumerator();
            if (!points.MoveNext()) return null;
            SequencePoint? active = null, first = null;
            bool hasNext = true;
            foreach (var instruction in method.Body.Instructions)
            {
                while (hasNext && points.Current.Offset <= instruction.Offset)
                {
                    active = points.Current.IsHidden ? null : points.Current;
                    hasNext = points.MoveNext();
                }
                if (instruction.Operand is Mono.Cecil.MethodReference call &&
                    call.Name is "set_ReturnValue" or "CancelWith" or "Cancel" &&
                    call.DeclaringType.Scope.Name == "Astra.Mixin")
                    // A hidden write must not be attributed to an earlier visible statement.
                    return active is { } write ? Display(pdb, write, method) : null;
                // Debug builds commonly begin with a nop for the opening brace.
                if (instruction.OpCode.Code is not (Code.Nop or Code.Ret)) first ??= active;
            }
            return first is { } start ? Display(pdb, start, method) : null;
        });

    private static string? Display(MetadataReader pdb, SequencePoint point, MethodDefinition method)
    {
        if (point.Document.IsNil || point.StartLine <= 0) return null;
        var document = pdb.GetDocument(point.Document);
        var parts = pdb.GetString(document.Name).Replace('\\', '/').Split('/');
        string file = parts[^1];
        if (file is "" or "." or ".." || file.Contains(':') || file.Any(char.IsControl)) return null;
        // Keep a useful project qualifier for repeated Mixin.cs names, but never
        // include arbitrary parent directories from the author's build machine.
        if (parts.Length >= 2 && (parts[^2] == method.Module.Assembly.Name.Name ||
            parts[^2] == method.DeclaringType.Name) && parts[^2] is not ("" or "." or "..") &&
            !parts[^2].Contains(':') && !parts[^2].Any(char.IsControl))
            file = parts[^2] + "/" + file;
        return $"{file}:{point.StartLine}";
    }

}
