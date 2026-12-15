using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using Mono.Cecil;

namespace Astra.Mixin.Weaver;

/// <summary>Resolve static managed references without executing any of the inputs.</summary>
internal sealed class AssemblyGraph : IDisposable
{
    internal sealed record Input(AssemblyDefinition Definition, ModuleImage Image, bool Signed)
    {
        public string Name => Image.Name;

        public void CheckOriginal()
        {
            if (Definition.CustomAttributes.Any(a => Planner.Is<WovenAttribute>(a)))
                throw new MixinException("AM105", $"'{Name}' has already been woven. Use the original.");
        }

        public void CheckWritable()
        {
            if (Signed)
                throw new MixinException("AM104", $"Use an unsigned development build of '{Name}' before signing.");
        }
    }

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly string SharedDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
    private static readonly HashSet<string> Framework = Directory.EnumerateFiles(SharedDirectory, "*.dll")
        .Select(p => Path.GetFileNameWithoutExtension(p)).ToHashSet(Names);
    private static readonly AssemblyNameReference Contract = AssemblyNameReference.Parse(typeof(CallbackInfo).Assembly.FullName);
    private readonly Dictionary<string, Input> _inputs = new(Names);
    private readonly HashSet<string> _entries = new(Names);
    private readonly List<AssemblyDefinition> _opened = [];
    private readonly ImageResolver _resolver;
    private PortableSymbols? _symbols;
    internal PortableSymbols Symbols => _symbols ??= new(this);
    internal ModuleImage? OriginalImage(ModuleDefinition module) =>
        _inputs.TryGetValue(module.Assembly.Name.Name, out var entry) && entry.Definition.MainModule == module ? entry.Image : null;

    // A multi-target declaration can have a distinct deployed name on each host class.
    internal Dictionary<(TypeDefinition Target, CustomAttribute Attribute), CustomAttribute> ScopedSelectors { get; } = [];
    internal CustomAttribute Selector(TypeDefinition target, CustomAttribute attribute) =>
        ScopedSelectors.GetValueOrDefault((target, attribute), attribute);

    public Dictionary<string, AssemblyDefinition> Hosts { get; } = new(Names);
    private readonly HashSet<string> _excluded = new(Names);
    internal void Exclude(string name) => _excluded.Add(name);
    internal static bool IsFramework(string name) => Framework.Contains(name);
    public AssemblyDefinition? Find(string name) => _inputs.GetValueOrDefault(name)?.Definition;
    public IEnumerable<Input> Dependencies => _inputs.Values.Where(i => !_entries.Contains(i.Name))
        .OrderBy(i => i.Name, StringComparer.Ordinal);

    public AssemblyGraph()
    {
        _resolver = new ImageResolver(_inputs);
        foreach (var dir in _resolver.GetSearchDirectories()) _resolver.RemoveSearchDirectory(dir);
        _resolver.AddSearchDirectory(SharedDirectory);
        _resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(CallbackInfo).Assembly.Location)!);
    }

    // Cecil must see the exact images selected for execution, including an upgraded host.
    private sealed class ImageResolver(Dictionary<string, Input> images) : DefaultAssemblyResolver
    {
        public override AssemblyDefinition Resolve(AssemblyNameReference name) =>
            images.TryGetValue(name.Name, out var image) ? image.Definition : base.Resolve(name);

        public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters) =>
            images.TryGetValue(name.Name, out var image) ? image.Definition : base.Resolve(name, parameters);
    }

    public Input Entry(string path)
    {
        var input = Read(Path.GetFullPath(path));
        if (Names.Equals(input.Name, Contract.Name) || Framework.Contains(input.Name) || !_entries.Add(input.Name))
            throw new MixinException("AM102", $"Duplicate or reserved assembly name '{input.Name}' in {path}.");
        _inputs.Add(input.Name, input);
        return input;
    }

    private Input Read(string file, Input? selected = null)
    {
        try
        {
            var bytes = File.ReadAllBytes(file);
            if (selected != null && bytes.AsSpan().SequenceEqual(selected.Image.Bytes.Span)) return selected;
            using var pe = new PEReader(new MemoryStream(bytes, writable: false));
            var cor = pe.PEHeaders.CorHeader;
            if (cor == null || !cor.Flags.HasFlag(CorFlags.ILOnly) || cor.ManagedNativeHeaderDirectory.Size != 0)
                throw new MixinException("AM101", $"Expected a pure managed IL assembly (no ReadyToRun): {file}");

            var asm = AssemblyDefinition.ReadAssembly(new MemoryStream(bytes, writable: false),
                new ReaderParameters { AssemblyResolver = _resolver });
            _opened.Add(asm);
            var name = asm.Name.Name;
            if (asm.Modules.Count != 1)
                throw new MixinException("AM103", $"Multi-module assembly '{name}' is unsupported.");
            bool signed = asm.Name.HasPublicKey || pe.PEHeaders.PEHeader!.CertificateTableDirectory.Size != 0;
            return new(asm, new ModuleImage(name, file, bytes), signed);
        }
        catch (Exception e) when (e is BadImageFormatException or AssemblyResolutionException or ResolutionException)
        {
            throw new MixinException("AM106", $"Cannot read assembly metadata for '{file}': {e.Message}", e);
        }
    }

    public void Discover(Input host, Input[] mods, IReadOnlyList<string> directories,
        IReadOnlyList<string>? modules = null)
    {
        var paths = (modules ?? []).Select(Path.GetFullPath).ToArray();
        var libraries = directories.Select(Path.GetFullPath).Concat(paths.Select(p => Path.GetDirectoryName(p)!))
            .Distinct(StringComparer.Ordinal).ToArray();
        foreach (var dir in libraries)
            if (!Directory.Exists(dir)) throw new MixinException("AM150", $"Library directory not found: '{dir}'.");

        // Complete the host graph before searching any mod directory. A plugin's private
        // reference copy must never turn a missing host library into a writable target.
        Walk([host], [host], libraries, hostSide: true, checkOriginal: mods.Length != 0);
        // A probe directory is never permission to weave arbitrary DLLs. Only the
        // explicitly declared file-loaded roots and their static dependencies qualify.
        if (paths.Length > 0)
        {
            if (host.Definition.EntryPoint == null)
                throw new MixinException("AM201", "--module needs a managed game entry point. Use the launcher DLL as the host.");
            var roots = new List<Input>();
            foreach (var path in paths)
            {
                var module = Read(path);
                if (!Names.Equals(Path.GetFileName(path), module.Name + ".dll") || module.Definition.EntryPoint != null)
                    throw new MixinException("AM153", $"--module requires a library named '{module.Name}.dll': {path}");
                if (_excluded.Contains(module.Name))
                    throw new MixinException("AM246", $"Inactive plugin '{module.Name}' cannot be a game module.");
                if (Names.Equals(module.Name, Contract.Name) || Framework.Contains(module.Name) ||
                    !_inputs.TryAdd(module.Name, module))
                    throw new MixinException("AM102", $"Duplicate, static or reserved --module '{module.Name}'. Only specify dynamically loaded libraries.");
                module.CheckOriginal();
                roots.Add(module);
            }
            Walk(roots.ToArray(), [host, .. roots], libraries, hostSide: true, checkOriginal: mods.Length != 0);
        }
        if (mods.Length != 0)
            Walk(mods, [host, .. mods], libraries, hostSide: false, checkOriginal: false);
    }

    private void Walk(Input[] roots, Input[] entries, string[] libraries, bool hostSide, bool checkOriginal)
    {
        Probe? probe = null;
        var pending = new Queue<Input>(roots);
        var visited = hostSide ? new HashSet<string>(Hosts.Keys, Names) : new HashSet<string>(Names);
        var searched = new HashSet<string>(Names);
        while (pending.TryDequeue(out var owner))
        {
            if (!visited.Add(owner.Name)) continue;
            if (hostSide)
            {
                if (checkOriginal) owner.CheckOriginal();
                Hosts.Add(owner.Name, owner.Definition);
            }
            foreach (var reference in owner.Definition.MainModule.AssemblyReferences.OrderBy(r => r.Name, StringComparer.Ordinal))
            {
                var name = reference.Name;
                if (Framework.Contains(name)) continue;
                if (_excluded.Contains(name))
                    throw new MixinException("AM246", $"'{owner.Name}' references inactive plugin assembly '{name}'.");
                if (Names.Equals(name, Contract.Name))
                {
                    CheckIdentity(owner, reference, Contract);
                    continue;
                }
                if (_entries.Contains(name))
                {
                    if (hostSide && !Hosts.ContainsKey(name))
                        throw new MixinException("AM152", $"{owner.Name} depends on explicitly supplied mod '{name}'.");
                }
                else if (searched.Add(name))
                {
                    Resolve(owner, reference, probe ??= new Probe(entries, libraries));
                }
                var dependency = _inputs[name];
                CheckIdentity(owner, reference, dependency.Definition.Name);
                if (!_entries.Contains(name) && (hostSide || !Hosts.ContainsKey(name))) pending.Enqueue(dependency);
            }
        }
    }

    private void Resolve(Input owner, AssemblyNameReference reference, Probe probe)
    {
        var name = reference.Name;
        _inputs.TryGetValue(name, out var selected);
        foreach (var path in probe.Candidates(reference))
        {
            if (path == selected?.Image.FilePath) continue;
            var candidate = Read(path, selected);
            if (!Names.Equals(name, candidate.Name))
                throw new MixinException("AM153", $"{owner.Name} requires '{name}', but '{path}' declares '{candidate.Name}'.");
            if (selected == null)
            {
                selected = candidate;
                _inputs.Add(name, selected);
            }
            else if (!ReferenceEquals(candidate, selected))
            {
                throw new MixinException("AM152", $"Conflicting images for '{name}' required by {owner.Name}: " +
                    $"'{selected.Image.FilePath}' ({selected.Definition.Name.Version}) and " +
                    $"'{path}' ({candidate.Definition.Name.Version}). Keep one compatible build.");
            }
        }
        if (selected == null)
            throw new MixinException("AM150", $"{owner.Name} requires '{reference.FullName}'. " +
                "Supply the managed DLL beside its entry assembly or add --lib DIRECTORY.");
    }

    private static void CheckIdentity(Input owner, AssemblyNameReference requested, AssemblyNameReference actual)
    {
        if (actual.Version < requested.Version ||
            !Names.Equals(actual.Culture ?? "", requested.Culture ?? "") ||
            !actual.PublicKeyToken.AsSpan().SequenceEqual(requested.PublicKeyToken))
            throw new MixinException("AM151", $"{owner.Name} requires '{requested.FullName}', found '{actual.FullName}'.");
    }

    // Only probe files named by metadata. Ignore unrelated binaries in the same directory.
    private sealed class Probe
    {
        private readonly ILookup<string, string> _files;
        private readonly AssemblyDependencyResolver[] _manifests;

        public Probe(Input[] entries, string[] libraries)
        {
            var paths = entries.Select(i => i.Image.FilePath).ToArray();
            _files = paths.Select(p => Path.GetDirectoryName(p)!).Concat(libraries)
                .Distinct(StringComparer.Ordinal).SelectMany(p => Directory.EnumerateFiles(p))
                .Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .ToLookup(p => Path.GetFileNameWithoutExtension(p), Names);
            _manifests = paths.Where(p => File.Exists(Path.ChangeExtension(p, ".deps.json")))
                .Select(p => new AssemblyDependencyResolver(p)).ToArray();
        }

        public IEnumerable<string> Candidates(AssemblyNameReference reference)
        {
            var name = new System.Reflection.AssemblyName(reference.FullName);
            return _files[reference.Name].Concat(_manifests.Select(r => r.ResolveAssemblyToPath(name)).OfType<string>())
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        }
    }

    public void Dispose()
    {
        _symbols?.Dispose();
        foreach (var assembly in _opened) assembly.Dispose();
        _resolver.Dispose();
    }
}
