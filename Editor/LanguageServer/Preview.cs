using System.Xml.Linq;

namespace CODE.Framework.Services.Dsl.LanguageServer;

internal static class Preview
{
    public static string Render(Language language, bool routes, CancellationToken token)
    {
        var file = language.File;
        if (file.Definition == null) return "Preview unavailable until syntax errors are corrected.";
        var version = typeof(Preview).Assembly.GetName().Version!.ToString(3);
        var reference = File.Exists(file.Project) ? XDocument.Load(file.Project).Descendants("PackageReference")
            .FirstOrDefault(e => (string?)e.Attribute("Include") == "CODE.Framework.Services.Dsl") : null;
        var installed = (string?)reference?.Attribute("Version") ?? reference?.Element("Version")?.Value;
        var notice = installed == version ? "" : installed == null ? " Project generator version unknown." : $" Project references {installed}. Verify with a build.";
        var header = $"// DSL {version}.{notice}\n";
        if (language.Files.Any(d => d.Error != null)) header += "// Other contracts contain errors. Inferred defaults may change.\n";
        if (routes)
        {
            var operations = file.Definition.Contract?.Operations ?? [];
            return header + "// Relative operation names only. Host base URL and parameter binding are not resolved.\n" +
                string.Join("\n", operations.Select(o => $"{Language.Route(o)}    {o.Name} ({(o.IsAsync ? "async" : "sync")})"));
        }

        var defaults = DataClassDefaults.Find(language.Files.Select(f => f.Definition).OfType<ContractParser.ContractFile>(), language.Root, token);
        return header + ContractEmitter.Emit(file.Definition, language.Root, defaults);
    }

    public static object[] Lenses(Language language, CancellationToken token)
    {
        var file = language.File;
        var sources = File.Exists(file.Project) ? new ProjectSources(language, token) : null;
        string Count(ContractParser.OperationDefinition operation)
        {
            if (sources == null) return "";
            var target = language.Symbols.Single(s => s.File == file && s.Kind == 6 && s.Span == operation.Metadata.NameSpan);
            return $" · {sources.References(target, token).Count()} local C# references";
        }

        return (file.Definition?.Contract?.Operations ?? []).Select(o => (object)new
        {
            range = file.Range(o.Metadata.NameSpan),
            command = new { title = $"{Language.Route(o)} · {(o.IsAsync ? "async" : "sync")}{Count(o)}", command = "codecontract.routes" }
        }).ToArray();
    }
}
