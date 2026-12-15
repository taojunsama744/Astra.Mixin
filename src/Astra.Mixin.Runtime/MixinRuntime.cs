using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Runtime;

/// <summary>One collectible context per host. This is not a security boundary.</summary>
public sealed class MixinRuntime : IDisposable
{
    private Context? _context;
    private Assembly? _host;

    public Assembly Host => _host ?? throw new ObjectDisposedException(nameof(MixinRuntime));

    public MixinEnvironment Environment { get; }

    public static MixinRuntime Load(WeaveRequest request) => new(MixinWeaver.Weave(request));
    public static MixinRuntime Load(string host, params string[] mods) => new(MixinWeaver.Weave(host, mods));

    public MixinRuntime(WeaveResult result)
    {
        Environment = new MixinEnvironment(result.Environment.Side, result.Environment.Flags);
        _context = new Context(result);
        try
        {
            _host = _context.LoadImage(result.Host);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public async Task<int> RunAsync(params string[] args)
    {
        var entry = Host.EntryPoint ?? throw new MixinException("AM201",
            "Host is a library. Use MixinRuntime.Host to access its public API.");
        using var scope = AssemblyLoadContext.EnterContextualReflection(Host);
        try
        {
            object? result = entry.Invoke(null, entry.GetParameters().Length == 0 ? null : [args]);
            if (result is Task<int> code) return await code.ConfigureAwait(false);
            if (result is Task work) await work.ConfigureAwait(false);
            return result is int value ? value : 0;
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    public void Dispose()
    {
        _host = null;
        Interlocked.Exchange(ref _context, null)?.Unload();
    }

    private sealed class Context : AssemblyLoadContext
    {
        // The contract is shared by all hosts. Never retain a collectible host or plugin here.
        private static readonly Assembly Contract = typeof(CallbackInfo).Assembly;
        private static readonly string ContractName = Contract.GetName().Name!;
        private readonly Dictionary<string, ModuleImage> _images;
        private readonly AssemblyDependencyResolver[] _resolvers;
        private readonly string[] _directories;
        private readonly HashSet<string>? _inactive;

        public Context(WeaveResult result) : base($"Astra:{result.Host.Name}", isCollectible: true)
        {
            _images = result.Mods.Concat(result.Dependencies.Select(d => d.Image))
                .ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
            _inactive = result.Profile?.Plugins.Where(p => !_images.ContainsKey(p.Assembly))
                .Select(p => p.Assembly).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var directories = new HashSet<string>(StringComparer.Ordinal);
            var flat = new HashSet<string>(StringComparer.Ordinal);
            var resolvers = new List<AssemblyDependencyResolver>();
            var search = new List<string>();
            foreach (var image in result.Mods.Prepend(result.Host))
            {
                var path = image.FilePath;
                var dir = Path.GetDirectoryName(path)!;
                if (directories.Add(dir)) search.Add(dir);
                if (!File.Exists(path)) continue;
                // Without a deps file the resolver indexes the whole directory. Retain
                // the first such probe per folder, plus every component-specific manifest.
                if (File.Exists(Path.ChangeExtension(path, ".deps.json")) || flat.Add(dir))
                    resolvers.Add(new AssemblyDependencyResolver(path));
            }
            _resolvers = resolvers.ToArray();
            _directories = search.ToArray();
        }

        internal Assembly LoadImage(ModuleImage image)
        {
            // LoadFromStream can read a visible buffer directly. Keep it private to this
            // synchronous call and respect the range of a caller-provided memory slice.
            if (!MemoryMarshal.TryGetArray(image.Bytes, out var buffer))
                buffer = new ArraySegment<byte>(image.Bytes.ToArray());
            using var stream = new MemoryStream(buffer.Array!, buffer.Offset, buffer.Count,
                writable: false, publiclyVisible: true);
            return LoadFromStream(stream);
        }

        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == ContractName) return Contract;
            if (_inactive?.Contains(name.Name!) == true)
                throw new FileLoadException($"AM246: Inactive plugin assembly '{name.Name}'.");
            if (_images.TryGetValue(name.Name!, out var image)) return LoadImage(image);
            foreach (var resolver in _resolvers)
                if (resolver.ResolveAssemblyToPath(name) is { } path) return LoadFromAssemblyPath(path);

            if (Path.GetFileName(name.Name) != name.Name) return null;
            foreach (var dir in _directories)
            {
                var path = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(path)) return LoadFromAssemblyPath(path);
            }
            return null;
        }

        protected override nint LoadUnmanagedDll(string name)
        {
            foreach (var resolver in _resolvers)
                if (resolver.ResolveUnmanagedDllToPath(name) is { } path) return LoadUnmanagedDllFromPath(path);
            return 0;
        }
    }
}
