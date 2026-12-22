using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using static CODE.Framework.Services.Dsl.ContractParser;

namespace CODE.Framework.Services.Dsl.LanguageServer;

internal sealed record Symbol(Document File, string Name, int Kind, string Scope, TextSpan Span, string Detail, string? Documentation)
{
    public string ScopeName => Scope.Length == 0 ? Name : Scope + "." + Name;
}

internal sealed class Language
{
    private readonly Document _file;
    private readonly string _text;
    private readonly int _cursor;
    private readonly string _before;
    private readonly List<Symbol> _symbols = [];
    private readonly Dictionary<string, string> _aliases = [];
    private readonly HashSet<string> _imports = [""];
    private readonly string _namespace;
    private readonly ContractFile? _model;
    private readonly string? _root;
    private readonly Document[] _files;

    public Language(Document[] snapshot, JsonNode parameters, CancellationToken token)
    {
        var uri = (string)parameters["textDocument"]!["uri"]!;
        _file = snapshot.First(d => new Uri(d.Uri) == new Uri(uri));
        _text = _file.Text.ToString();
        if (parameters["position"] is { } position)
            _cursor = _file.Text.Lines.GetPosition(new LinePosition((int)position["line"]!, (int)position["character"]!));
        _before = _text[.._cursor];
        (_files, _root) = Workspace.Load(snapshot.Where(d => d.Project == _file.Project), token);
        _model = _file.Recover(token) ?? RecoverAtCursor(token);
        _namespace = _model?.DeclaredNamespace ?? _root ?? "";
        _imports.Add(_namespace);
        if (_model != null)
        {
            foreach (var directive in _model.FileUsings.Concat(_model.NamespaceUsings))
            {
                var name = directive.Name?.ToString().Replace("global::", "") ?? "";
                if (directive.Alias != null) _aliases[directive.Alias.Name.ToString()] = name;
                else _imports.Add(name);
            }
        }

        foreach (var file in _files)
        {
            token.ThrowIfCancellationRequested();
            if ((file == _file ? _model : file.Recover(token)) is { } model) Index(file, model);
        }
    }

    private ContractFile? RecoverAtCursor(CancellationToken token)
    {
        var line = _file.Text.Lines.GetLineFromPosition(_cursor);
        var initializer = Regex.Match(_before, @"=\s*(?:[\w.:]+)?$");
        if (initializer.Success)
        {
            var suffix = _text[_cursor..].TrimStart();
            var replacement = suffix.StartsWith(';') ? "" : ";";
            try
            {
                return Parse(_file.Text.Replace(new TextSpan(initializer.Index, initializer.Length), replacement.PadRight(initializer.Length)), token);
            }
            catch (ContractSyntaxException) { }
        }
        try
        {
            return Parse(_file.Text.Replace(line.Span, new string(' ', line.Span.Length)), token);
        }
        catch (ContractSyntaxException)
        {
            return null;
        }
    }

    private static string? Docs(DeclarationMetadata? metadata) => metadata?.Documentation.Summary ?? metadata?.Documentation.Description;

    private void Index(Document file, ContractFile model)
    {
        var ns = model.DeclaredNamespace ?? _root ?? "";
        if (model.Contract is { } contract)
        {
            _symbols.Add(new(file, contract.Name, 11, ns, contract.Metadata.NameSpan, "contract " + contract.Name, Docs(contract.Metadata)));
            foreach (var operation in contract.Operations)
            {
                var response = operation.IsAsync ? $"Task<{operation.Response}>" : operation.Response;
                var signature = $"{response} {operation.Name}({operation.Request} request)";
                _symbols.Add(new(file, operation.Name, 6, Qualify(ns, contract.Name), operation.Metadata.NameSpan, signature + "\n" + Route(operation), Docs(operation.Metadata)));
            }
        }

        foreach (var data in model.DataTypes)
        {
            var span = data.Metadata.NameSpan;
            if (span.IsEmpty)
                span = model.Contract?.Operations.FirstOrDefault(o => o.Request == data.Name || o.Response == data.Name)?.Metadata.NameSpan ?? span;
            _symbols.Add(new(file, data.Name, 5, ns, span, "data " + data.Name, Docs(data.Metadata)));
            foreach (var member in data.Members)
                _symbols.Add(new(file, member.Name, 7, Qualify(ns, data.Name), member.NameSpan, member.Type + " " + member.Name, Docs(member.Metadata)));
        }

        foreach (var value in model.Enums)
        {
            _symbols.Add(new(file, value.Name, 10, ns, value.Metadata.NameSpan, "enum " + value.Name, Docs(value.Metadata)));
            var start = value.Metadata.NameSpan.Start - value.Syntax.Identifier.SpanStart;
            foreach (var member in value.Syntax.Members)
            {
                var docs = value.DocumentedMembers.FirstOrDefault(d => d.MemberStart == member.SpanStart);
                var span = new TextSpan(start + member.Identifier.SpanStart, member.Identifier.Span.Length);
                _symbols.Add(new(file, member.Identifier.ValueText, 22, Qualify(ns, value.Name), span, value.Name + "." + member.Identifier.ValueText, Docs(docs?.Metadata)));
            }
        }
    }

    private static string Qualify(string ns, string name) => ns.Length == 0 ? name : ns + "." + name;

    internal static string Route(OperationDefinition operation)
    {
        var attribute = operation.Metadata.Attributes.FirstOrDefault(a => Regex.IsMatch(a, @"\bRest(?:Attribute)?\s*\(")) ?? "";
        var method = Regex.Match(attribute, @"\bMethod\s*=\s*[\w.:]*?RestMethods\.(\w+)").Groups[1].Value;
        var name = Regex.Match(attribute, "\\bName\\s*=\\s*\"([^\"]*)\"").Groups[1].Value;
        if (name.Length == 0) name = operation.Name;
        return (method switch { "PostOrPut" => "POST / PUT", "" => "Unresolved method", _ => method.ToUpperInvariant() }) + " " + name;
    }

    public Document File => _file;

    public Document[] Files => _files;

    public string? Root => _root;

    public IReadOnlyList<Symbol> Symbols => _symbols;

    public bool Visible(string ns) => _imports.Contains(ns) || ns == "CODE.Framework.Services.Contracts";

    public IEnumerable<string> SourceFiles(CancellationToken token) => _file.Inputs is { Evaluated: true } project ? project.Sources : Workspace.SourceFiles(_file.Project, token);

    internal string ExpandAlias(string name)
    {
        name = name.TrimEnd('?').Replace("global::", "");
        var first = name.Split('.')[0];
        return _aliases.TryGetValue(first, out var alias) ? alias + name[first.Length..] : name;
    }

    internal string QualifiedWord()
    {
        var span = Word();
        var line = _file.Text.Lines.GetLineFromPosition(span.Start);
        var prefix = Regex.Match(_text[line.Start..span.Start], @"[\w.:]+\.$").Value;
        return ExpandAlias(prefix + _file.Text.ToString(span));
    }

    internal Symbol? Type(string name)
    {
        name = ExpandAlias(name);
        var candidates = _symbols.Where(s => s.Kind is 5 or 10 or 11 && (Qualify(s.Scope, s.Name) == name || s.Name == name && _imports.Contains(s.Scope))).ToArray();
        var local = candidates.Where(s => s.Scope == _namespace).ToArray();
        return local.Length == 1 ? local[0] : candidates.Length == 1 ? candidates[0] : null;
    }

    private static readonly Dictionary<string, string> Keywords = new()
    {
        ["inline"] = "Bind the property to a URL path segment. An explicit position controls segment order.",
        ["named"] = "Bind the property by name in the query string.",
        [">"] = "Generate a synchronous operation returning the response directly.",
        ["sync"] = "Generate a synchronous operation returning the response directly.",
        ["optional"] = "Allow the member to be omitted during serialization.",
        ["required"] = "Require the member in the serialized message.",
        ["id"] = "Use System.Guid for this property.",
        ["datetime"] = "Use System.DateTime for this property."
    };

    internal TextSpan Word()
    {
        var start = _cursor;
        var end = _cursor;
        static bool Identifier(char c) => char.IsLetterOrDigit(c) || c == '_';
        while (start > 0 && Identifier(_text[start - 1])) start--;
        while (end < _text.Length && Identifier(_text[end])) end++;
        if (_cursor < _text.Length && _text[_cursor] == '>') return new TextSpan(_cursor, 1);
        return TextSpan.FromBounds(start, end);
    }

    private INamedTypeSymbol? LibraryType(string name, CancellationToken token)
    {
        if (_file.Inputs is not { Assemblies.Count: > 0 } inputs || name.Length == 0) return null;
        var library = inputs.Library(token);
        if (name.Contains('.')) return library.GetTypeByMetadataName(name) is { DeclaredAccessibility: Accessibility.Public } named ? named : null;
        var local = library.GetTypeByMetadataName(Qualify(_namespace, name));
        if (local?.DeclaredAccessibility == Accessibility.Public) return local;
        var types = _imports.Append("CODE.Framework.Services.Contracts").Distinct().Select(ns => library.GetTypeByMetadataName(Qualify(ns, name)))
            .Where(type => type?.DeclaredAccessibility == Accessibility.Public).Take(2).ToArray();
        return types.Length == 1 ? types[0] : null;
    }

    public object? Hover(CancellationToken token)
    {
        var span = Word();
        var word = _file.Text.ToString(span);
        var symbol = _symbols.FirstOrDefault(s => s.File == _file && s.Span == span && s.Name == word) ?? Type(word);
        var value = symbol == null ? Keywords.GetValueOrDefault(word) : (symbol.Detail + "\n" + symbol.Documentation).TrimEnd();
        if (value == null && LibraryType(QualifiedWord(), token) is { } type)
            value = $"{type.TypeKind} {type.ToDisplayString()} ({type.ContainingAssembly.Name})";
        return value == null ? null : new { contents = new { kind = "plaintext", value }, range = _file.Range(span) };
    }

    public object[] Complete(CancellationToken token)
    {
        var line = _before[(_before.LastIndexOf('\n') + 1)..];
        var indent = line.Length - line.TrimStart().Length;
        for (var i = _file.Text.Lines.GetLineFromPosition(_cursor).LineNumber - 1; indent > 0 && i >= 0; i--)
        {
            var previous = _file.Text.Lines[i].ToString();
            if (string.IsNullOrWhiteSpace(previous) || previous.Length - previous.TrimStart().Length >= indent) continue;
            if (Regex.IsMatch(previous, @"^\s*(summary|description|url)\s*:\s*\|?\s*$")) return [];
            break;
        }
        if (Regex.IsMatch(line, @"^\s*(summary|description|url|externalDocumentation)\s*:|//|--|\\{2}") ||
            line.Count(c => c == '"') % 2 != 0 || _before.LastIndexOf("/*", StringComparison.Ordinal) > _before.LastIndexOf("*/", StringComparison.Ordinal)) return [];

        var input = Regex.Match(line, @"(?<type>[\w.:]+\??)\s+\w+\s*=\s*(?:(?<qual>[\w.:]+)\.)?\w*$");
        var type = Type(input.Groups["type"].Value);
        if (type?.Kind == 10)
        {
            if (input.Groups["qual"].Success && Type(input.Groups["qual"].Value) != type) return [];
            return _symbols.Where(s => s.Kind == 22 && s.Scope == Qualify(type.Scope, type.Name))
                .Select(s => (object)new { label = s.Name, kind = 20, detail = s.Detail, documentation = s.Documentation }).ToArray();
        }

        if (input.Success && type == null && LibraryType(ExpandAlias(input.Groups["type"].Value), token) is { TypeKind: TypeKind.Enum } external)
        {
            if (input.Groups["qual"].Success && !SymbolEqualityComparer.Default.Equals(LibraryType(ExpandAlias(input.Groups["qual"].Value), token), external)) return [];
            return external.GetMembers().OfType<IFieldSymbol>().Where(field => field.IsConst && field.DeclaredAccessibility == Accessibility.Public)
                .Select(field => (object)new { label = field.Name, kind = 20, detail = external.ToDisplayString() }).ToArray();
        }

        if (input.Success)
            return Items(type?.Name ?? input.Groups["type"].Value, input.Groups["type"].Value.TrimEnd('?') switch
            {
                "bool" => ["true", "false"],
                "datetime" or "DateTime" => ["now", "today", "utcnow"],
                _ => ["default", "null", "new()"]
            });

        var block = Regex.Matches(_before, @"(?m)^\s*(contract|data|enum)\s+\w+").LastOrDefault();
        var scope = block?.Groups[1].Value;
        if (block != null && _before[block.Index..].Count(c => c == '}') >= 1 && _before[block.Index..].Count(c => c == '{') == _before[block.Index..].Count(c => c == '}')) scope = null;
        string[] words = scope switch
        {
            "contract" => ["get", "post", "put", "delete", "patch", "sync", ">"],
            "data" => ["inline", "named", "optional", "required", "id", "datetime", "string", "int", "decimal", "bool"],
            "enum" => [],
            _ => ["namespace", "using", "data", "contract", "enum"]
        };
        var result = Items("Contract DSL", words.Concat(["summary:", "description:", "externalDocumentation:"]));
        if (scope is "data" or "contract")
        {
            var dsl = _symbols.Where(s => s.Kind is 5 or 10 && _imports.Contains(s.Scope)).Select(s => new { label = s.Name, kind = s.Kind == 10 ? 13 : 7, detail = s.Detail });
            var types = ProjectSources.VisibleTypes(this, token).Select(t => new { label = t.Name, kind = 7, detail = t.Namespace });
            return result.Concat(dsl).Concat(types).ToArray();
        }
        return result;
    }

    private static object[] Items(string detail, IEnumerable<string> names) =>
        names.Select(label => (object)new { label, kind = 14, detail, documentation = Keywords.GetValueOrDefault(label) }).ToArray();
}
