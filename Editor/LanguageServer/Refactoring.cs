using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace CODE.Framework.Services.Dsl.LanguageServer;

internal sealed class Refactoring(Language language, Navigation navigation)
{
    private static object Edit(Document file, TextSpan span, string newText) => new { range = file.Range(span), newText };

    public object[] Actions(JsonNode parameters)
    {
        var file = language.File;
        if (file.Definition == null) return [];
        var actions = new List<object>();
        var line = (int)parameters["range"]!["start"]!["line"]!;
        void Add(string title, TextSpan span, string value, string kind)
        {
            var changes = new Dictionary<string, object[]> { [file.Uri] = [Edit(file, span, value)] };
            actions.Add(new { title, kind, edit = new { changes } });
        }

        var defaults = DataClassDefaults.Find(language.Files.Select(f => f.Definition).OfType<ContractParser.ContractFile>(), language.Root, CancellationToken.None);
        foreach (var data in file.Definition.DataTypes)
        foreach (var member in data.Members)
        {
            if (file.Text.Lines.GetLineFromPosition(member.NameSpan.Start).LineNumber != line || member.Initializer != null) continue;
            var ns = DataClassDefaults.NormalizeNamespace(file.Definition.DeclaredNamespace ?? language.Root);
            if (defaults.IsCircular(DataClassDefaults.Qualify(ns, data.Name), member.Name))
                Add("Break recursive default with null", new TextSpan(member.NameSpan.End, 0), " = null", "quickfix");
        }

        var current = file.Text.Lines[line];
        var symbols = language.Symbols.Where(s => s.File == file && current.Span.Contains(s.Span)).ToArray();
        var newline = file.Text.ToString().Contains("\r\n") ? "\r\n" : "\n";
        if (symbols.Length == 1 && symbols[0].Documentation == null && !current.ToString().Contains('['))
        {
            var indent = current.ToString()[..(current.Span.Length - current.ToString().TrimStart().Length)];
            Add("Add a summary", new TextSpan(current.Start, 0), $"{indent}summary: {symbols[0].Name}{newline}", "refactor.rewrite");
        }

        if (file.Definition.Contract != null)
        {
            foreach (var operation in file.Definition.Contract.Operations.Where(op => current.Span.Contains(op.Metadata.NameSpan)))
            foreach (var type in new[] { operation.Request, operation.Response }.Distinct())
            {
                if (SyntaxFacts.IsValidIdentifier(type) && language.Type(type) == null)
                    Add($"Declare {type} in this file", new TextSpan(file.Text.Length, 0), $"{newline}data {type} {{ }}{newline}", "refactor.rewrite");
            }
        }

        return actions.ToArray();
    }

    public object? Rename(string name, CancellationToken token)
    {
        var target = navigation.Target();
        if (target == null || !SyntaxFacts.IsValidIdentifier(name) || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ||
            language.Files.Any(f => f.Definition == null) || language.Symbols.Any(s => s.Name == name && s.Scope == target.Scope)) return null;
        if (target.File.Text.ToString(target.Span) != target.Name || !File.Exists(target.File.Project)) return null;

        var changes = new Dictionary<Document, List<TextChange>>();
        void Replace(Document file, TextSpan span, string replacement)
        {
            if (!changes.TryGetValue(file, out var list)) changes[file] = list = [];
            list.Add(new TextChange(span, replacement));
        }

        var renames = new Dictionary<Symbol, string> { [target] = name };
        if (target.Kind == 6)
        {
            var operation = target.File.Definition!.Contract!.Operations.Single(o => o.Metadata.NameSpan == target.Span);
            foreach (var suffix in new[] { "Request", "Response" })
            {
                var old = target.Name + suffix;
                if (!(suffix == "Request" ? operation.ImplicitRequest : operation.ImplicitResponse)) continue;
                var data = language.Type(old);
                if (data == null || language.Type(name + suffix) != null) return null;
                renames[data] = name + suffix;
            }
        }

        foreach (var (symbol, replacement) in renames)
        foreach (var (file, span) in navigation.Occurrences(symbol, token))
        {
            if (file.Text.ToString(span) == symbol.Name) Replace(file, span, replacement);
        }

        var defaults = DataClassDefaults.Find(language.Files.Select(f => f.Definition!), language.Root, token);
        var trees = language.Files.ToDictionary(f => f, f => CSharpSyntaxTree.ParseText(ContractEmitter.Emit(f.Definition!, language.Root, defaults), cancellationToken: token));
        var sources = new Dictionary<SyntaxTree, Document>();
        foreach (var path in language.SourceFiles(token))
        {
            var source = File.ReadAllText(path);
            if (path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) || source.Contains("<auto-generated", StringComparison.OrdinalIgnoreCase))
            {
                if (renames.Keys.Any(s => source.Contains(s.Name, StringComparison.Ordinal))) return null;
                continue;
            }
            var tree = CSharpSyntaxTree.ParseText(source, path: path, cancellationToken: token);
            sources.Add(tree, new Document(new Uri(path).AbsoluteUri, tree.GetText(token), null, target.File.Project));
        }

        var compilation = CSharpCompilation.Create("ContractPreview", trees.Values.Concat(sources.Keys), [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        var bound = new Dictionary<ISymbol, string>(SymbolEqualityComparer.Default);
        foreach (var (symbol, replacement) in renames)
        {
            ISymbol? declared;
            if (symbol.Kind is 5 or 10 or 11)
            {
                if (compilation.GetTypeByMetadataName(symbol.Scope.Length == 0 ? replacement : symbol.Scope + "." + replacement) != null) return null;
                declared = compilation.GetTypeByMetadataName(symbol.ScopeName);
            }
            else
            {
                var owner = compilation.GetTypeByMetadataName(symbol.Scope);
                if (owner == null || !owner.GetMembers(replacement).IsEmpty) return null;
                declared = owner.GetMembers(symbol.Name).SingleOrDefault();
            }

            if (declared == null) return null;
            bound[declared] = replacement;
        }

        foreach (var (tree, document) in sources)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var node in tree.GetRoot(token).DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (!renames.Keys.Any(s => s.Name == node.Identifier.ValueText)) continue;
                var resolved = model.GetSymbolInfo(node, token).Symbol;
                if (resolved == null || resolved is ITypeSymbol { TypeKind: TypeKind.Error }) return null;
                if (bound.TryGetValue(resolved, out var replacement)) Replace(document, node.Identifier.Span, replacement);
            }

            foreach (var method in tree.GetRoot(token).DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                if (target.Kind != 6 || method.Identifier.ValueText != target.Name) continue;
                var implementation = model.GetDeclaredSymbol(method, token);
                if (implementation == null) return null;
                var owner = implementation.ContainingType;
                if (bound.Keys.OfType<IMethodSymbol>().Any(m => SymbolEqualityComparer.Default.Equals(owner.FindImplementationForInterfaceMember(m), implementation)))
                {
                    if (!owner.GetMembers(name).IsEmpty) return null;
                    Replace(document, method.Identifier.Span, name);
                }
            }
        }

        foreach (var (file, tree) in trees)
        {
            var edited = changes.TryGetValue(file, out var list) ? file.Text.WithChanges(list.OrderBy(c => c.Span.Start)) : file.Text;
            var updated = ContractParser.Parse(edited, token);
            var generated = CSharpSyntaxTree.ParseText(ContractEmitter.Emit(updated, language.Root, defaults), cancellationToken: token);
            var model = compilation.GetSemanticModel(tree);
            var identifiers = tree.GetRoot(token).DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken));
            var expected = new List<string>();
            foreach (var identifier in identifiers)
            {
                var parent = identifier.Parent!;
                var symbol = parent is IdentifierNameSyntax reference ? model.GetSymbolInfo(reference, token).Symbol : model.GetDeclaredSymbol(parent, token);
                expected.Add(symbol != null && bound.TryGetValue(symbol, out var replacement) ? replacement : identifier.ValueText);
            }

            var actual = generated.GetRoot(token).DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText);
            if (!expected.SequenceEqual(actual)) return null;
        }

        return new
        {
            documentChanges = changes.Select(pair => new
            {
                textDocument = new { uri = pair.Key.Uri, version = pair.Key.Version },
                edits = pair.Value.Select(e => Edit(pair.Key, e.Span, e.NewText!)).ToArray(),
                original = pair.Key.Text.ToString()
            }).ToArray()
        };
    }
}
