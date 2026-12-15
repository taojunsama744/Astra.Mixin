using System.Reflection;
using System.Runtime.Loader;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Cli;

/// <summary>Load only explicitly named trusted planning code. Never search the mods or profile.</summary>
internal sealed class PointLoader : IDisposable
{
    private readonly Dictionary<string, Context> _contexts = new(StringComparer.Ordinal);

    public InjectionPoint Load(string specification) => Load<InjectionPoint>(specification, "--point");
    public IMixinConfigPlugin Plugin(string specification) => Load<IMixinConfigPlugin>(specification, "--config-plugin");
    public IMixinService Service(string specification) => Load<IMixinService>(specification, "--service");

    private T Load<T>(string specification, string option)
    {
        if (specification.Split("::", StringSplitOptions.None) is not [string file, string name] ||
            string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(name))
        {
            if (option == "--point") throw new ArgumentException("Use --point path/to/Trusted.dll::Namespace.Type");
            throw new MixinException("AM324", $"Use {option} path/to/Trusted.dll::Namespace.Type");
        }
        var path = Path.GetFullPath(file);
        try
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Provider DLL not found.");
            if (!_contexts.TryGetValue(path, out var context))
                _contexts.Add(path, context = new Context(path));
            var type = context.LoadFromAssemblyPath(path).GetType(name, throwOnError: true)!;
            if (!type.IsVisible || type.IsAbstract || type.ContainsGenericParameters ||
                !typeof(T).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) == null)
                throw new InvalidOperationException($"Expected a public concrete {typeof(T).Name} with a public parameterless constructor.");
            return (T)Activator.CreateInstance(type)!;
        }
        catch (Exception e)
        {
            throw new MixinException(option == "--point" ? "AM255" : "AM324", $"Cannot load {option} '{name}' from '{Path.GetFileName(path)}': " +
                e.GetBaseException().Message, e);
        }
    }

    public void Dispose()
    {
        foreach (var context in _contexts.Values) context.Unload();
        _contexts.Clear();
    }

    private sealed class Context(string path) : AssemblyLoadContext(isCollectible: true)
    {
        private readonly AssemblyDependencyResolver _resolver = new(path);
        protected override Assembly? Load(AssemblyName name)
        {
            var contract = typeof(InjectionPoint).Assembly;
            if (name.Name == contract.GetName().Name) return contract;
            return _resolver.ResolveAssemblyToPath(name) is { } dependency ? LoadFromAssemblyPath(dependency) : null;
        }
    }
}
