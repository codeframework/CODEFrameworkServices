using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace CODE.Framework.Services.Dsl.LanguageServer;

internal sealed class ProjectInputs(string path, string? rootNamespace)
{
    public string Path { get; } = path;
    public string? Namespace { get; } = rootNamespace;
    public HashSet<string> Contracts { get; } = new(ProjectCatalog.Comparer);
    public HashSet<string> Sources { get; } = new(ProjectCatalog.Comparer);
    public HashSet<string> Assemblies { get; } = new(ProjectCatalog.Comparer);
    public HashSet<string> References { get; } = new(ProjectCatalog.Comparer);
    public bool Evaluated { get; init; }
    public bool Incomplete { get; set; }
    public bool DefaultItems { get; init; }

    private readonly ConcurrentDictionary<string, PortableExecutableReference> _metadata = new(ProjectCatalog.Comparer);
    private CSharpCompilation? _library;

    public CSharpCompilation Library(CancellationToken token)
    {
        if (_library != null) return _library;
        // Roslyn needs the runtime facades to identify System.Enum in referenced libraries.
        var runtime = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(System.IO.Path.PathSeparator)
            .Where(file => System.IO.Path.GetFileName(file) is "System.Private.CoreLib.dll" or "netstandard.dll" or "System.Runtime.dll");
        var compilation = CSharpCompilation.Create("Completion", references: Metadata(token).Concat(runtime.Select(file => MetadataReference.CreateFromFile(file))));
        return Interlocked.CompareExchange(ref _library, compilation, null) ?? compilation;
    }

    public IEnumerable<PortableExecutableReference> Metadata(CancellationToken token)
    {
        foreach (var assembly in Assemblies)
        {
            token.ThrowIfCancellationRequested();
            PortableExecutableReference reference;
            try
            {
                reference = _metadata.GetOrAdd(assembly, file => MetadataReference.CreateFromImage(File.ReadAllBytes(file), filePath: file));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BadImageFormatException)
            {
                continue;
            }

            yield return reference;
        }
    }
}

internal sealed class ProjectCatalog
{
    private readonly Dictionary<string, ProjectInputs> _projects = new(Comparer);
    private readonly Dictionary<string, List<ProjectInputs>> _owners = new(Comparer);
    private readonly ConcurrentDictionary<string, (DateTime Modified, long Length, Document File)> _cache = new(Comparer);

    public Document Read(string path, string project)
    {
        var info = new FileInfo(path);
        if (_cache.TryGetValue(path, out var entry) && entry.Modified == info.LastWriteTimeUtc && entry.Length == info.Length && entry.File.Project == project)
            return entry.File;
        var document = new Document(new Uri(path).AbsoluteUri, SourceText.From(File.ReadAllText(path)), null, project) { Catalog = this };
        _cache[path] = (info.LastWriteTimeUtc, info.Length, document);
        return document;
    }

    public ProjectCatalog(string[] roots)
    {
        var packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        foreach (var root in roots.Where(Directory.Exists))
        foreach (var project in Workspace.Enumerate(root, "*.csproj", CancellationToken.None))
        {
            if (_projects.ContainsKey(project)) continue;
            try
            {
                var directory = Path.GetDirectoryName(project)!;
                var intermediate = Path.Combine(directory, "obj");
                var indices = Directory.Exists(intermediate) && Safe(roots, intermediate)
                    ? Directory.GetFiles(intermediate, Path.GetFileName(project) + ".*.codecontract.inputs").Where(p => Safe(roots, p)).ToArray() : [];
                var inputs = indices.Length == 0 ? ReadProject(project, directory, roots) : ReadTargets(project, indices, roots, packages);
                _projects[project] = inputs;
                foreach (var file in inputs.Contracts)
                {
                    if (!_owners.TryGetValue(file, out var owners)) _owners[file] = owners = [];
                    owners.Add(inputs);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine($"Project unavailable ({exception.GetType().Name}).");
            }
        }
    }

    internal static StringComparer Comparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public IEnumerable<ProjectInputs> Projects => _projects.Values;

    public ProjectInputs? Get(string project) => _projects.GetValueOrDefault(project);

    public bool Shared(string file) => _owners.TryGetValue(file, out var owners) && owners.Count > 1;

    public ProjectInputs? Owner(string file) => _owners.TryGetValue(file, out var owners) && owners.Count == 1 ? owners[0] : null;

    private static bool Safe(string[] roots, string file)
    {
        foreach (var root in roots)
        {
            if (!Workspace.Inside(root, file)) continue;
            var current = file;
            while (current != null && !Comparer.Equals(current, Path.TrimEndingDirectorySeparator(root)))
            {
                if (File.Exists(current) || Directory.Exists(current))
                    if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return false;
                current = Path.GetDirectoryName(current);
            }

            return current != null;
        }

        return false;
    }

    private static ProjectInputs ReadTargets(string project, string[] indices, string[] roots, string packages)
    {
        var targets = indices.Select(index => ReadIndex(project, index, roots, packages)).ToArray();
        var first = targets[0];
        if (targets.Length == 1) return first;

        // There is no active target in the protocol. Keep only inputs shared by every build.
        var common = new ProjectInputs(project, targets.All(t => t.Namespace == first.Namespace) ? first.Namespace : null) { Evaluated = true, Incomplete = true };
        common.Contracts.UnionWith(first.Contracts);
        common.Sources.UnionWith(first.Sources);
        common.Assemblies.UnionWith(first.Assemblies);
        common.References.UnionWith(first.References);
        foreach (var target in targets.Skip(1))
        {
            common.Contracts.IntersectWith(target.Contracts);
            common.Sources.IntersectWith(target.Sources);
            common.Assemblies.IntersectWith(target.Assemblies);
            common.References.IntersectWith(target.References);
        }

        return common;
    }

    private static ProjectInputs ReadIndex(string project, string index, string[] roots, string packages)
    {
        using var reader = File.OpenText(index);
        var header = reader.ReadLine();
        if (header == null || !header.StartsWith("Namespace|", StringComparison.Ordinal)) throw new IOException("Invalid contract input list.");
        var result = new ProjectInputs(project, header["Namespace|".Length..]) { Evaluated = true, Incomplete = File.GetLastWriteTimeUtc(project) > File.GetLastWriteTimeUtc(index) };
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split('|', 2);
            if (parts.Length != 2 || !Path.IsPathFullyQualified(parts[1])) continue;
            var path = Path.GetFullPath(parts[1]);
            var reference = parts[0] == "Reference";
            if (reference && PlatformAssembly(path)) continue;
            if (!Safe(roots, path) && !(reference && Safe([packages], path)))
            {
                if (!reference) result.Incomplete = true;
                continue;
            }

            switch (parts[0])
            {
                case "Contract" when path.EndsWith(".codecontract", StringComparison.OrdinalIgnoreCase):
                    result.Contracts.Add(path);
                    break;
                case "Source" when path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase):
                    if (!InBuildOutput(project, path)) result.Sources.Add(path);
                    break;
                case "Reference" when path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase):
                    if (File.Exists(path)) result.Assemblies.Add(path);
                    break;
                case "Project" when path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase):
                    result.References.Add(path);
                    break;
            }
        }

        return result;
    }

    private static bool InBuildOutput(string project, string file) =>
        Path.GetRelativePath(Path.GetDirectoryName(project)!, file).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj");

    private static bool PlatformAssembly(string path) =>
        Path.GetFileName(path) is "mscorlib.dll" or "netstandard.dll" or "System.dll" || path.Contains("/netstandard.library/", StringComparison.OrdinalIgnoreCase) ||
        path.Contains(@"\netstandard.library\", StringComparison.OrdinalIgnoreCase);

    private static ProjectInputs ReadProject(string project, string directory, string[] roots)
    {
        var xml = XDocument.Load(project);
        string? Property(string name) => xml.Descendants(name).LastOrDefault(e => e.Attribute("Condition") == null && e.Parent?.Attribute("Condition") == null)?.Value;
        var root = Property("RootNamespace") ?? Path.GetFileNameWithoutExtension(project);
        var defaults = Property("EnableDefaultCodeContractItems") != "false";
        var inputs = new ProjectInputs(project, root.Contains("$(") ? null : root) { DefaultItems = defaults };
        var exclusions = new[] { Property("CodeContractFileExcludes"), Property("DefaultItemExcludes"), Property("DefaultItemExcludesInProjectFolder") }
            .OfType<string>().SelectMany(Split).Where(p => !p.Contains("$(")).ToArray();
        var available = Workspace.Enumerate(directory, "*.codecontract", CancellationToken.None, true).ToArray();
        if (defaults)
            inputs.Contracts.UnionWith(available.Where(file => !exclusions.Any(p => Matches(directory, p, file))));
        foreach (var item in xml.Descendants("AdditionalFiles"))
        {
            if (item.Attribute("Condition") != null || item.Parent?.Attribute("Condition") != null)
            {
                inputs.Incomplete = true;
                continue;
            }

            if ((string?)item.Attribute("Remove") is { } remove)
                inputs.Contracts.RemoveWhere(file => Split(remove).Any(pattern => Matches(directory, pattern, file)));
            if ((string?)item.Attribute("Include") is not { } include) continue;
            var excluded = Split((string?)item.Attribute("Exclude") ?? "");
            foreach (var raw in Split(include))
            {
                var pattern = raw.Replace("$(MSBuildProjectDirectory)", directory);
                if (pattern.Contains("$("))
                {
                    inputs.Incomplete = true;
                    continue;
                }

                if (pattern.IndexOfAny(['*', '?']) >= 0)
                {
                    inputs.Contracts.UnionWith(available.Where(f => Matches(directory, pattern, f) && !excluded.Any(p => Matches(directory, p, f))));
                    continue;
                }

                if (!pattern.EndsWith(".codecontract", StringComparison.OrdinalIgnoreCase)) continue;
                var path = Path.GetFullPath(pattern.Replace('\\', Path.DirectorySeparatorChar), directory);
                if (Safe(roots, path) && !excluded.Any(p => Matches(directory, p, path))) inputs.Contracts.Add(path);
                else inputs.Incomplete = true;
            }
        }

        foreach (var item in xml.Descendants("ProjectReference"))
        {
            if ((string?)item.Attribute("ReferenceOutputAssembly") == "false" || (string?)item.Attribute("Include") is not { } value || value.Contains("$(")) continue;
            var path = Path.GetFullPath(value.Replace('\\', Path.DirectorySeparatorChar), directory);
            if (Safe(roots, path)) inputs.References.Add(path);
        }

        if (xml.Descendants("Compile").Any() || Property("EnableDefaultCompileItems") == "false") inputs.Incomplete = true;
        return inputs;
    }

    private static string[] Split(string value) => value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool Matches(string directory, string pattern, string file)
    {
        var value = Path.IsPathRooted(pattern) ? file : Path.GetRelativePath(directory, file);
        var regex = Regex.Escape(pattern.Replace('\\', '/')).Replace(@"\*\*/", "(?:.*/)?").Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
        var options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
        if (OperatingSystem.IsWindows()) options |= RegexOptions.IgnoreCase;
        return Regex.IsMatch(value.Replace('\\', '/'), "^" + regex + "$", options);
    }
}
