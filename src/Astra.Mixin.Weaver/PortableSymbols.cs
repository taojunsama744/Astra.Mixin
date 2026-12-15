using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using MethodDefinition = Mono.Cecil.MethodDefinition;
using ModuleDefinition = Mono.Cecil.ModuleDefinition;

namespace Astra.Mixin.Weaver;

/// <summary>One named local's lifetime in original IL. EndOffset is exclusive.</summary>
public sealed record LocalName(string Name, int StartOffset, int EndOffset)
{
    internal bool Contains(int offset) => offset >= StartOffset && offset < EndOffset;
}

internal readonly record struct NamedSlot(int Index, LocalName Scope);

// Match symbols to the exact original bytes. Never open a document path, attach
// symbols to an emitted Cecil module, or cache a reader across weave requests.
internal sealed class PortableSymbols(AssemblyGraph graph) : IDisposable
{
    private readonly Dictionary<ModuleDefinition, MetadataReaderProvider?> _readers = [];
    private readonly Dictionary<MethodDefinition, NamedSlot[]?> _names = [];

    private MetadataReaderProvider? Open(ModuleDefinition module)
    {
        var image = graph.OriginalImage(module);
        if (image == null) return null;
        using var pe = new PEReader(ImmutableArray.Create(image.Bytes.Span));
        var metadata = pe.GetMetadataReader();
        if (metadata.GetGuid(metadata.GetModuleDefinition().Mvid) != module.Mvid) return null;
        string sibling = Path.ChangeExtension(image.FilePath, ".pdb");
        return pe.TryOpenAssociatedPortablePdb(image.FilePath,
            _ => File.Exists(sibling) ? File.OpenRead(sibling) : null, out var provider, out _)
            ? provider : null;
    }

    internal T? Read<T>(MethodDefinition method, Func<MetadataReader, MethodDefinitionHandle, T?> read) where T : class
    {
        try
        {
            if (!_readers.TryGetValue(method.Module, out var provider))
            {
                _readers[method.Module] = null;
                _readers[method.Module] = provider = Open(method.Module);
            }
            if (provider == null || !method.HasBody || method.MetadataToken.RID == 0) return null;
            return read(provider.GetMetadataReader(), MetadataTokens.MethodDefinitionHandle((int)method.MetadataToken.RID));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException
            or ArgumentException or InvalidOperationException or IndexOutOfRangeException or OverflowException
            or NotSupportedException or InvalidDataException)
        {
            return null;
        }
    }

    public NamedSlot[]? Names(MethodDefinition method)
    {
        if (_names.TryGetValue(method, out var known)) return known;
        return _names[method] = Read<NamedSlot[]>(method, (pdb, token) =>
        {
            var slots = new List<NamedSlot>();
            foreach (var handle in pdb.GetLocalScopes(token))
            {
                var scope = pdb.GetLocalScope(handle);
                if (scope.StartOffset < 0 || scope.EndOffset > method.Body.CodeSize || scope.Length <= 0) continue;
                foreach (var local in scope.GetLocalVariables())
                {
                    var symbol = pdb.GetLocalVariable(local);
                    if ((symbol.Attributes & LocalVariableAttributes.DebuggerHidden) != 0 ||
                        (uint)symbol.Index >= (uint)method.Body.Variables.Count) continue;
                    string name = pdb.GetString(symbol.Name);
                    if (Planner.ValidLocalName(name))
                        slots.Add(new(symbol.Index, new(name, scope.StartOffset, scope.EndOffset)));
                }
            }
            return slots.Distinct().ToArray();
        });
    }

    public void Dispose()
    {
        foreach (var reader in _readers.Values) reader?.Dispose();
    }
}
