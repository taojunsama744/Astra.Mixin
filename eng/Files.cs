using System.IO.Compression;
using System.Text;

namespace Astra.Build;

internal sealed class Workspace : IDisposable
{
    private readonly string location;
    public Workspace(string prefix = "astra-", Value dir = default)
    {
        location = Path.Combine(dir.IsNull ? Path.GetTempPath() : dir.ToString(), prefix + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(location);
    }
    public static implicit operator Value(Workspace work) => work.location;
    public void Dispose()
    {
        for (int attempt = 0; Directory.Exists(location); attempt++)
        {
            try { Directory.Delete(location, true); }
            catch (IOException) when (attempt < 5) { Thread.Sleep(200); }
        }
    }
}

internal sealed class NewFile(Value path) : IDisposable
{
    private readonly Stream stream = File.Open(path.ToString(), FileMode.CreateNew, FileAccess.Write, FileShare.None);
    public void Write(Value content) => stream.Write(content.Bytes);
    public void Dispose() => stream.Dispose();
}

internal sealed class Archive : IDisposable
{
    private readonly ZipArchive zip;
    public Archive(Value path, bool create = false)
    {
        zip = create ? new ZipArchive(File.Open(path.ToString(), FileMode.CreateNew, FileAccess.Write), ZipArchiveMode.Create)
                  : ZipFile.OpenRead(path.ToString());
    }
    public Value Names() => Strings(zip.Entries.Select(e => e.FullName));
    public Value ReadEntry(Value name)
    {
        var entry = zip.GetEntry(name.ToString()) ?? throw Failure($"Missing entry {name}");
        using var input = entry.Open();
        using var result = new MemoryStream();
        input.CopyTo(result);
        return result.ToArray();
    }
    public void WriteEntry(Value name, Value content)
    {
        using var stream = zip.CreateEntry(name.ToString(), CompressionLevel.SmallestSize).Open();
        stream.Write(content.Bytes);
    }
    public void Write(Value path, Value name) => zip.CreateEntryFromFile(path.ToString(), name.ToString(), CompressionLevel.SmallestSize);
    public void ExtractTo(Value path) => zip.ExtractToDirectory(path.ToString());
    public Value VerifyEntries()
    {
        foreach (var e in zip.Entries)
        {
            using var stream = e.Open();
            stream.CopyTo(Stream.Null);
        }
        return Nil;
    }
    public void Dispose() => zip.Dispose();
}

internal static partial class Tools
{
    public static Value Root { get; set; } = LocateRoot();
    private static string LocateRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "eng", "Astra.Build.csproj"))) return d.FullName;
        return Environment.CurrentDirectory;
    }
    public static Value Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static Value FilePath(Value path) => path.ToString().Replace('/', Path.DirectorySeparatorChar);
    public static Value PosixPath(Value path) => string.Join("/", path.ToString().Split('/').Where(p => p != "" && p != "."));
    public static Value Copy(Value source, Value target)
    {
        var dest = Directory.Exists(target.ToString()) ? target / source.Name : target;
        File.Copy(source.ToString(), dest.ToString(), true);
        return dest;
    }
    public static Value CopyTree(Value source, Value target, Value ignore = default, bool dirsExistOk = false)
    {
        target.MakeDirectory(true, dirsExistOk);
        foreach (var file in source.Entries())
        {
            if (!ignore.IsNull && ignore.Has(file.Name)) continue;
            var dest = target / file.Name;
            if (file.IsFile()) Copy(file, dest);
            else CopyTree(file, dest, ignore, dirsExistOk);
        }
        return target;
    }
    public static void SetTimestamp(Value file, Value ticks) => File.SetLastWriteTimeUtc(file.ToString(), new DateTime(ticks.Integer, DateTimeKind.Utc));
    public static Value FindTool(string name)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string path = Path.Combine(dir, OperatingSystem.IsWindows() ? name + ".exe" : name);
            if (File.Exists(path)) return path;
        }
        return Nil;
    }
}

internal readonly partial struct Value
{
    public Value Name => Path.GetFileName(ToString());
    public Value Stem => Path.GetFileNameWithoutExtension(ToString());
    public Value Suffix => Path.GetExtension(ToString());
    public Value Parent => Path.GetDirectoryName(ToString()) is { Length: > 0 } p ? p : ".";
    public Value Parts => Strings(ToString().Split(Path.DirectorySeparatorChar));
    public Value StSize => new FileInfo(ToString()).Length;
    public Value StMtimeNs => File.GetLastWriteTimeUtc(ToString()).Ticks;
    public Value WithName(Value name) => Parent / name;
    public Value WithSuffix(Value suffix) => Path.ChangeExtension(ToString(), suffix.ToString());
    public Value Posix() => ToString().Replace('\\', '/');
    public Value Resolve() => Path.GetFullPath(ToString());
    public Value RelativeTo(Value root) => Path.GetRelativePath(root.ToString(), ToString());
    public bool IsRelativeTo(Value root)
    {
        string relative = RelativeTo(root).Posix().ToString();
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith("../", StringComparison.Ordinal);
    }
    public bool Exists() => Path.Exists(ToString());
    public bool IsFile() => File.Exists(ToString());
    public void MakeDirectory(bool parents = false, bool existOk = false)
    {
        if (!existOk && Exists()) throw new IOException($"Already exists: {this}");
        if (!parents && !Directory.Exists(Parent.ToString())) throw new DirectoryNotFoundException(Parent.ToString());
        Directory.CreateDirectory(ToString());
    }
    public Value Entries() => Strings(Directory.EnumerateFileSystemEntries(ToString()));
    public Value Glob(Value pattern)
    {
        if (!Directory.Exists(ToString())) return Seq();
        if (pattern.StartsWith("*/"))
        {
            Value leaf = pattern.Slice(2, Nil);
            return Collect(Directory.EnumerateDirectories(ToString()).SelectMany(dir => Val(dir).Glob(leaf)));
        }
        return Strings(Directory.EnumerateFileSystemEntries(ToString(), pattern.ToString()));
    }
    public Value Recursive(Value pattern) => Directory.Exists(ToString()) ? Strings(Directory.EnumerateFileSystemEntries(ToString(), pattern.ToString(), SearchOption.AllDirectories)) : Seq();
    public bool Match(string pattern) => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, Name.ToString(), OperatingSystem.IsWindows());
    public Value ReadBytes() => File.ReadAllBytes(ToString());
    public Value ReadText() => File.ReadAllText(ToString()).ReplaceLineEndings("\n");
    public void WriteBytes(Value data) => File.WriteAllBytes(ToString(), data.Bytes);
    public void WriteText(Value data, bool lf = false) => File.WriteAllText(ToString(), lf ? data.ToString() : data.ToString().ReplaceLineEndings());
    public Value Rename(Value dest)
    {
        if (IsFile()) File.Move(ToString(), dest.ToString());
        else Directory.Move(ToString(), dest.ToString());
        return dest;
    }
    public void Delete() => File.Delete(ToString());
}
