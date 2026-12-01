using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace CODE.Framework.Services.Dsl;

internal sealed class ContractParser(SourceText source, string text, CancellationToken cancellationToken) : IDisposable
{
    private static readonly IReadOnlyDictionary<string, string> RestVerbs = new[] { "Post", "Get", "Put", "Delete", "Head", "Trace", "Search", "Connect", "PropFind", "PropPatch", "Patch", "Mkcol", "Copy", "Move", "Lock", "Unlock", "Options", "PostOrPut" }.ToDictionary(verb => verb, StringComparer.OrdinalIgnoreCase);

    private static readonly string[] RestPrefixes = RestVerbs.Keys.OrderByDescending(verb => verb.Length).ToArray();

    private readonly List<int> _customCommentOffsets = [];
    private IEnumerator<SyntaxToken> _tokens = SyntaxFactory.ParseTokens(text).GetEnumerator();

    private SyntaxToken Current => _tokens.Current;

    internal static ContractFile Parse(SourceText source, CancellationToken cancellationToken)
    {
        using var parser = new ContractParser(source, source.ToString(), cancellationToken);
        parser.Advance();
        return parser.ParseFile();
    }

    public void Dispose() => _tokens.Dispose();

    private ContractFile ParseFile()
    {
        var declaredNamespace = Accept(SyntaxKind.NamespaceKeyword) ? ReadQualifiedName() : null;
        ContractDefinition? contract = null;
        var dataTypes = new List<DataDefinition>();
        do
        {
            var metadata = ReadMetadata(isOperation: false);
            switch (Current.Text)
            {
                case "contract" when contract == null:
                    contract = ParseContract(metadata);
                    break;
                case "data":
                    dataTypes.Add(ParseData(metadata));
                    break;
                default:
                    throw Error(contract == null ? "Expected 'contract' or 'data'." : "Expected 'data' or the end of the file.");
            }
        } while (!Current.IsKind(SyntaxKind.EndOfFileToken));

        return new ContractFile(declaredNamespace, contract, dataTypes);
    }

    private ContractDefinition ParseContract(DeclarationMetadata metadata)
    {
        Advance();
        var name = ReadIdentifier("a contract name");
        var hasOpeningBrace = Accept(SyntaxKind.OpenBraceToken);

        var operations = new List<OperationDefinition>();
        while (!Current.IsKind(SyntaxKind.EndOfFileToken) && !Current.IsKind(SyntaxKind.CloseBraceToken))
            operations.Add(ParseOperation());

        if (hasOpeningBrace) Expect(SyntaxKind.CloseBraceToken, "'}' to close the contract");
        if (!hasOpeningBrace && !Current.IsKind(SyntaxKind.EndOfFileToken)) throw Error("Expected the end of the file.");
        return new ContractDefinition(name, metadata, operations);
    }

    private DataDefinition ParseData(DeclarationMetadata metadata)
    {
        Advance();
        var name = ReadIdentifier("a data type name");
        var baseType = Accept(SyntaxKind.ColonToken) ? ReadDataType() : null;
        Expect(SyntaxKind.OpenBraceToken, "'{' to open the data declaration");

        var members = new List<DataMemberDefinition>();
        while (!Current.IsKind(SyntaxKind.CloseBraceToken) && !Current.IsKind(SyntaxKind.EndOfFileToken))
        {
            var memberMetadata = ReadMetadata(isOperation: false);
            var type = ReadDataType();
            var memberName = ReadIdentifier("a data member name");
            var initializer = Accept(SyntaxKind.EqualsToken) ? ReadDataInitializer() : null;
            Expect(SyntaxKind.SemicolonToken, "';' after the data member");
            members.Add(new DataMemberDefinition(type, memberName, initializer, memberMetadata));
        }

        Expect(SyntaxKind.CloseBraceToken, "'}' to close the data declaration");
        return new DataDefinition(name, baseType, metadata, members);
    }

    private string ReadDataType()
    {
        var start = Current.SpanStart;
        var type = SyntaxFactory.ParseTypeName(text, offset: start, consumeFullText: false);
        if (type.ContainsDiagnostics || type.Span.IsEmpty) throw Error("Expected a C# type.");

        var end = start + type.Span.End;
        while (!Current.IsKind(SyntaxKind.EndOfFileToken) && Current.SpanStart < end) Advance();
        return type.ToString();
    }

    private string ReadDataInitializer()
    {
        var start = Current.SpanStart;
        var firstCommentIndex = _customCommentOffsets.Count;
        var depth = 0;
        while (!Current.IsKind(SyntaxKind.EndOfFileToken))
        {
            if (depth == 0 && Current.Kind() is SyntaxKind.SemicolonToken or SyntaxKind.CloseBraceToken) break;
            if (Current.IsKind(SyntaxKind.OpenBraceToken)) depth++;
            if (Current.IsKind(SyntaxKind.CloseBraceToken)) depth--;
            Advance();
        }

        if (start == Current.SpanStart) throw Error("Expected a C# initializer expression.");
        if (!Current.IsKind(SyntaxKind.SemicolonToken)) throw Error("Expected ';' after the data member.");

        var initializer = ReadCSharpText(start, Current.SpanStart, firstCommentIndex);
        var diagnostic = SyntaxFactory.ParseExpression(initializer).GetDiagnostics().FirstOrDefault(item => item.Severity == DiagnosticSeverity.Error);
        if (diagnostic != null)
        {
            var span = diagnostic.Location.SourceSpan;
            throw new ContractSyntaxException(diagnostic.GetMessage(), new TextSpan(start + span.Start, span.Length));
        }

        return initializer;
    }

    private OperationDefinition ParseOperation()
    {
        var metadata = ReadMetadata(isOperation: true);
        var isAsync = true;
        var modifier = Current.Text;
        if (modifier is "async" or "sync" or ">")
        {
            isAsync = modifier == "async";
            Advance();
            if (Current.Text is "async" or "sync" or ">") throw Error("Specify only one operation modifier.");
        }

        var nameToken = Current;
        var firstName = ReadQualifiedName();
        string name;
        string response;
        if (Current.Kind() is SyntaxKind.OpenParenToken or SyntaxKind.SemicolonToken)
        {
            if (firstName.Contains("."))
                throw new ContractSyntaxException("An operation name must be a single identifier.", TextSpan.FromBounds(nameToken.SpanStart, Current.SpanStart));
            name = firstName;
            response = $"{name}Response";
        }
        else
        {
            response = firstName;
            nameToken = Current;
            name = ReadIdentifier("an operation name");
        }

        string? request = null;
        if (Accept(SyntaxKind.OpenParenToken))
        {
            if (!Current.IsKind(SyntaxKind.CloseParenToken)) request = ReadQualifiedName();
            if (Current.IsKind(SyntaxKind.CommaToken)) throw Error("An operation takes exactly one request type.");
            Expect(SyntaxKind.CloseParenToken, "')' after the request type");
        }

        Expect(SyntaxKind.SemicolonToken, "';'");

        if (!metadata.HasAttribute("Rest"))
            metadata.AddAttribute("Rest", FormatRestAttribute(InferRestVerb(nameToken.ValueText)));

        return new OperationDefinition(name, isAsync, request ?? $"{name}Request", response, metadata);
    }

    private DeclarationMetadata ReadMetadata(bool isOperation)
    {
        var documentation = ContractDocumentation.ParseIfPresent(source, Current.SpanStart, Current.Text, cancellationToken, out var resumeAt);
        if (documentation != null)
        {
            ResumeTokensAt(resumeAt);
            Advance();
        }

        documentation ??= new ContractDocumentation();
        var attributes = new List<string>();
        var attributeNames = new HashSet<string>(StringComparer.Ordinal);
        while (Current.IsKind(SyntaxKind.OpenBracketToken))
            attributes.Add(ReadAttributeList(isOperation, attributeNames));

        return new DeclarationMetadata(documentation, attributes, attributeNames);
    }

    private string ReadAttributeList(bool allowRestShortcut, HashSet<string> attributeNames)
    {
        var start = Current.SpanStart;
        var firstCommentIndex = _customCommentOffsets.Count;
        Advance();
        var first = Current.Text;
        var depth = 1;
        var tokenCount = 0;
        while (true)
        {
            if (Current.IsKind(SyntaxKind.EndOfFileToken)) throw Error("Expected ']' to close the attribute list.");
            if (Current.IsKind(SyntaxKind.OpenBracketToken)) depth++;
            if (Current.IsKind(SyntaxKind.CloseBracketToken) && --depth == 0) break;
            tokenCount++;
            Advance();
        }

        var attributeText = ReadCSharpText(start, Current.Span.End, firstCommentIndex);
        Advance();
        if (allowRestShortcut && tokenCount == 1 && RestVerbs.TryGetValue(first, out var verb))
        {
            attributeNames.Add("Rest");
            return FormatRestAttribute(verb);
        }

        var parsed = SyntaxFactory.ParseMemberDeclaration(attributeText + " interface IContract { }");
        var diagnostic = parsed?.GetDiagnostics().FirstOrDefault(item => item.Severity == DiagnosticSeverity.Error);
        if (diagnostic != null)
        {
            var span = diagnostic.Location.SourceSpan;
            var offset = Math.Min(span.Start, attributeText.Length);
            throw new ContractSyntaxException(diagnostic.GetMessage(), new TextSpan(start + offset, Math.Min(span.Length, attributeText.Length - offset)));
        }

        if (parsed is not InterfaceDeclarationSyntax declaration)
            throw new ContractSyntaxException("Invalid C# attribute list.", new TextSpan(start, attributeText.Length));

        foreach (var list in declaration.AttributeLists)
        {
            if (list.Target?.Identifier.ValueText == "return") continue;
            foreach (var attribute in list.Attributes)
            {
                var name = attribute.Name.GetLastToken().ValueText;
                var suffix = "Attribute";
                attributeNames.Add(name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal) ? name.Substring(0, name.Length - suffix.Length) : name);
            }
        }

        return attributeText;
    }

    private string ReadCSharpText(int start, int end, int firstCommentIndex)
    {
        var fragment = text.Substring(start, end - start);
        if (firstCommentIndex == _customCommentOffsets.Count) return fragment;

        var converted = new StringBuilder(fragment);
        for (var index = firstCommentIndex; index < _customCommentOffsets.Count; index++)
        {
            var offset = _customCommentOffsets[index] - start;
            converted[offset] = '/';
            converted[offset + 1] = '/';
        }

        return converted.ToString();
    }

    private static string FormatRestAttribute(string verb) => $"[global::CODE.Framework.Services.Contracts.RestAttribute(Method = global::CODE.Framework.Services.Contracts.RestMethods.{verb})]";

    private static string InferRestVerb(string operationName)
    {
        foreach (var prefix in RestPrefixes)
            if (operationName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return prefix;

        return "Post";
    }

    private string ReadQualifiedName()
    {
        var first = ReadIdentifier("a name");
        if (!Current.IsKind(SyntaxKind.DotToken)) return first;

        var name = new StringBuilder(first);
        while (Accept(SyntaxKind.DotToken))
            name.Append('.').Append(ReadIdentifier("a name after '.'"));
        return name.ToString();
    }

    private string ReadIdentifier(string expected)
    {
        if (!Current.IsKind(SyntaxKind.IdentifierToken)) throw Error($"Expected {expected}.");
        var name = Current.Text;
        Advance();
        return name;
    }

    private void Expect(SyntaxKind kind, string expected)
    {
        if (!Accept(kind)) throw Error($"Expected {expected}.");
    }

    private bool Accept(SyntaxKind kind)
    {
        if (!Current.IsKind(kind)) return false;
        Advance();
        return true;
    }

    private void Advance()
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _tokens.MoveNext();
            var token = Current;
            if (!StartsCustomComment(token)) return;

            var line = source.Lines.GetLineFromPosition(token.SpanStart);
            _customCommentOffsets.Add(token.SpanStart);
            ResumeTokensAt(line.EndIncludingLineBreak);
        }
    }

    private bool StartsCustomComment(SyntaxToken token)
    {
        if (token.IsKind(SyntaxKind.MinusMinusToken)) return true;
        var position = token.SpanStart;
        return token.IsKind(SyntaxKind.BadToken) && position + 1 < text.Length && text[position] == '\\' && text[position + 1] == '\\';
    }

    private void ResumeTokensAt(int position)
    {
        _tokens.Dispose();
        _tokens = SyntaxFactory.ParseTokens(text, offset: position, initialTokenPosition: position).GetEnumerator();
    }

    private ContractSyntaxException Error(string message) => new(message, Current.Span);

    internal sealed class ContractFile(string? declaredNamespace, ContractDefinition? contract, IReadOnlyList<DataDefinition> dataTypes)
    {
        internal string? DeclaredNamespace { get; } = declaredNamespace;
        internal ContractDefinition? Contract { get; } = contract;
        internal IReadOnlyList<DataDefinition> DataTypes { get; } = dataTypes;
    }

    internal sealed class ContractDefinition(string name, DeclarationMetadata metadata, IReadOnlyList<OperationDefinition> operations)
    {
        internal string Name { get; } = name;
        internal DeclarationMetadata Metadata { get; } = metadata;
        internal IReadOnlyList<OperationDefinition> Operations { get; } = operations;
    }

    internal sealed class DataDefinition(string name, string? baseType, DeclarationMetadata metadata, IReadOnlyList<DataMemberDefinition> members)
    {
        internal string Name { get; } = name;
        internal string? BaseType { get; } = baseType;
        internal DeclarationMetadata Metadata { get; } = metadata;
        internal IReadOnlyList<DataMemberDefinition> Members { get; } = members;
    }

    internal sealed class DataMemberDefinition(string type, string name, string? initializer, DeclarationMetadata metadata)
    {
        internal string Type { get; } = type;
        internal string Name { get; } = name;
        internal string? Initializer { get; } = initializer;
        internal DeclarationMetadata Metadata { get; } = metadata;
    }

    internal sealed class OperationDefinition(string name, bool isAsync, string request, string response, DeclarationMetadata metadata)
    {
        internal string Name { get; } = name;
        internal bool IsAsync { get; } = isAsync;
        internal string Request { get; } = request;
        internal string Response { get; } = response;
        internal DeclarationMetadata Metadata { get; } = metadata;
    }

    internal sealed class DeclarationMetadata(ContractDocumentation documentation, List<string> attributes, HashSet<string> attributeNames)
    {
        internal ContractDocumentation Documentation { get; } = documentation;
        internal IReadOnlyList<string> Attributes => attributes;

        internal bool HasAttribute(string name) => attributeNames.Contains(name);

        internal void AddAttribute(string name, string attribute)
        {
            attributeNames.Add(name);
            attributes.Add(attribute);
        }
    }

    internal sealed class ContractSyntaxException(string message, TextSpan span) : Exception(message)
    {
        internal TextSpan Span { get; } = span;
    }
}
