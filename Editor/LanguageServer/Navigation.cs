using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace CODE.Framework.Services.Dsl.LanguageServer;

internal sealed class Navigation(Language language)
{
    private readonly IReadOnlyList<Symbol> _symbols = language.Symbols;
    private readonly Document _file = language.File;

    private static object Location(Document file, TextSpan span) => new { uri = file.Uri, range = file.Range(span) };

    internal static object Describe(Symbol symbol) => new { name = symbol.Name, kind = symbol.Kind, containerName = symbol.Scope, location = Location(symbol.File, symbol.Span) };

    public object[] Outline() => _symbols.Where(s => s.File == _file && !s.Span.IsEmpty).OrderBy(s => s.Span.Start).Select(Describe).ToArray();

    public Symbol? Target()
    {
        var span = language.Word();
        var name = _file.Text.ToString(span);
        var declaration = _symbols.FirstOrDefault(s => s.File == _file && s.Span == span && s.Name == name);
        if (declaration != null) return declaration;
        var prefix = _file.Text.ToString(TextSpan.FromBounds(_file.Text.Lines.GetLineFromPosition(span.Start).Start, span.Start));
        var qualifier = Regex.Match(prefix, @"([\w.:]+)\.$");
        if (qualifier.Success && language.Type(qualifier.Groups[1].Value) is { } type)
            return _symbols.FirstOrDefault(s => s.Scope == type.ScopeName && s.Name == name);
        var member = Regex.Match(prefix, @"([\w.:]+)\??\s+\w+\s*=\s*$");
        if (member.Success && language.Type(member.Groups[1].Value) is { } parent)
            return _symbols.FirstOrDefault(s => s.Scope == parent.ScopeName && s.Name == name);
        return language.Type(qualifier.Value + name);
    }

    public object? Definition(CancellationToken token)
    {
        if (Target() is { } target) return Location(target.File, target.Span);
        var qualified = language.QualifiedWord();
        var name = qualified.Split('.').Last();
        if (name.Length == 0 || !File.Exists(_file.Project)) return null;
        var candidates = new List<(string Project, string Namespace, object Location)>();
        var projects = _file.Inputs?.References.Select(path => _file.Catalog?.Get(path)).OfType<ProjectInputs>() ?? [];
        foreach (var project in projects.Prepend(_file.Inputs).OfType<ProjectInputs>())
        foreach (var path in project.Evaluated ? (IEnumerable<string>)project.Sources : Workspace.SourceFiles(project.Path, token))
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(path)) continue;
            var source = File.ReadAllText(path);
            if (!source.Contains(name, StringComparison.Ordinal)) continue;
            var tree = CSharpSyntaxTree.ParseText(source, cancellationToken: token);
            foreach (var type in tree.GetRoot(token).DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                if (type.Identifier.ValueText != name || type.Parent is BaseTypeDeclarationSyntax) continue;
                if (type.Modifiers.Any(SyntaxKind.FileKeyword) || project != _file.Inputs && !type.Modifiers.Any(SyntaxKind.PublicKeyword)) continue;
                var ns = string.Join(".", type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString()));
                if (qualified.Contains('.') ? qualified != ns + "." + name : !language.Visible(ns)) continue;
                var doc = new Document(new Uri(path).AbsoluteUri, tree.GetText(token), null, project.Path);
                candidates.Add((project.Path, ns, Location(doc, type.Identifier.Span)));
            }
        }

        if (candidates.Count == 0) return null;
        if (candidates.Any(c => c.Project == _file.Project)) candidates.RemoveAll(c => c.Project != _file.Project);
        if (candidates.Select(c => (c.Project, c.Namespace)).Distinct().Skip(1).Any()) return Array.Empty<object>();
        return candidates.Select(c => c.Location).ToArray();
    }

    public IEnumerable<(Document File, TextSpan Span)> Occurrences(Symbol target, CancellationToken token)
    {
        yield return (target.File, target.Span);
        if (target.Kind is 6 or 7) yield break;
        foreach (var file in language.Files)
        {
            token.ThrowIfCancellationRequested();
            var model = file.Definition;
            if (model == null) continue;
            var ns = model.DeclaredNamespace ?? language.Root ?? "";
            var imports = model.FileUsings.Concat(model.NamespaceUsings).Where(d => d.Alias == null).Select(d => d.Name?.ToString()).Append(ns).ToHashSet();
            var visible = _symbols.Where(s => s.Name == target.Name && s.Kind == target.Kind && imports.Contains(s.Scope)).ToArray();
            var source = file.Text.ToString();
            foreach (var word in SyntaxFactory.ParseTokens(source))
            {
                if (word.ValueText != target.Name || word.Span.IsEmpty || _symbols.Any(s => s.File == file && s.Span == word.Span)) continue;
                var line = file.Text.Lines.GetLineFromPosition(word.SpanStart);
                var prefix = source[line.Start..word.SpanStart];
                if (Regex.IsMatch(prefix, @"--|^\s*(description|summary|url):")) continue;
                if (target.Kind == 22)
                {
                    var owner = _symbols.FirstOrDefault(s => s.ScopeName == target.Scope && s.Kind == 10);
                    if (owner == null || !imports.Contains(owner.Scope)) continue;
                    if (!Regex.IsMatch(prefix, $@"\b{Regex.Escape(owner.Name)}(?:\.|\??\s+\w+\s*=\s*)$")) continue;
                }
                else if (!prefix.EndsWith(target.Scope + ".", StringComparison.Ordinal) && (prefix.EndsWith('.') || visible.Length != 1 || visible[0] != target)) continue;
                yield return (file, word.Span);
            }
        }
    }

    public object[] References(bool includeDeclaration, CancellationToken token)
    {
        if (Target() is not { } target) return [];
        var sites = Occurrences(target, token).Skip(includeDeclaration ? 0 : 1);
        if (File.Exists(_file.Project)) sites = sites.Concat(new ProjectSources(language, token, includeCallers: true).References(target, token));
        return sites.Select(r => Location(r.File, r.Span)).ToArray();
    }

    public object[] Folding()
    {
        var stack = new Stack<int>();
        var ranges = new List<object>();
        foreach (var item in SyntaxFactory.ParseTokens(_file.Text.ToString()))
        {
            var line = _file.Text.Lines.GetLineFromPosition(item.SpanStart).LineNumber;
            if (item.IsKind(SyntaxKind.OpenBraceToken)) stack.Push(line);
            if (item.IsKind(SyntaxKind.CloseBraceToken) && stack.TryPop(out var start) && line > start)
                ranges.Add(new { startLine = start, endLine = line });
        }

        return ranges.ToArray();
    }
}
