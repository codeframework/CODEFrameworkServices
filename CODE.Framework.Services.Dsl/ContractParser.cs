using System;
using System.Collections.Generic;
using System.Globalization;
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
    private const string GuidTypeName = "global::System.Guid";
    private const string DateTimeTypeName = "global::System.DateTime";
    private const string SaveRestPrefix = "Save";
    private static readonly NameSyntax GuidPropertyType = SyntaxFactory.ParseName(GuidTypeName);
    private static readonly NameSyntax DateTimePropertyType = SyntaxFactory.ParseName(DateTimeTypeName);
    private static readonly PredefinedTypeSyntax BooleanPropertyType = SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.BoolKeyword));
    private static readonly PredefinedTypeSyntax StringPropertyType = SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.StringKeyword));
    private static readonly IReadOnlyDictionary<string, string> Bounds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["min"] = "MinValue",
        ["minvalue"] = "MinValue",
        ["max"] = "MaxValue",
        ["maxvalue"] = "MaxValue"
    };
    private static readonly IReadOnlyDictionary<string, string> DateTimeDefaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["now"] = "Now",
        ["utcnow"] = "UtcNow",
        ["today"] = "Today"
    };
    private static readonly IReadOnlyDictionary<string, string> RestVerbs = new[] { "Post", "Get", "Put", "Delete", "Head", "Trace", "Search", "Connect", "PropFind", "PropPatch", "Patch", "Mkcol", "Copy", "Move", "Lock", "Unlock", "Options", "PostOrPut" }.ToDictionary(verb => verb, StringComparer.OrdinalIgnoreCase);

    private static readonly string[] RestPrefixes = RestVerbs.Keys.Append(SaveRestPrefix).OrderByDescending(prefix => prefix.Length).ToArray();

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
        var fileUsings = ReadUsings();
        var declaredNamespace = Accept(SyntaxKind.NamespaceKeyword) ? ReadQualifiedName() : null;
        var namespaceUsings = declaredNamespace != null ? ReadUsings() : [];
        ContractDefinition? contract = null;
        DeclarationMetadata? followingMetadata = null;
        var dataTypes = new List<DataDefinition>();
        var enums = new List<EnumDefinition>();
        do
        {
            var metadata = followingMetadata ?? ReadMetadata();
            followingMetadata = null;
            switch (Current.Text)
            {
                case "contract" when contract == null:
                    contract = ParseContract(metadata, dataTypes, out followingMetadata);
                    break;
                case "data":
                    dataTypes.Add(ParseData(metadata, out followingMetadata));
                    break;
                case "enum":
                    enums.Add(ParseEnum(metadata));
                    break;
                default:
                    throw Error(contract == null ? "Expected 'contract', 'data', or 'enum'." : "Expected 'data', 'enum', or the end of the file.");
            }
        } while (!Current.IsKind(SyntaxKind.EndOfFileToken));

        return new ContractFile(declaredNamespace, fileUsings, namespaceUsings, contract, dataTypes, enums);
    }

    private IReadOnlyList<UsingDirectiveSyntax> ReadUsings()
    {
        if (!Current.IsKind(SyntaxKind.UsingKeyword)) return [];

        var usings = new List<UsingDirectiveSyntax>();
        while (Current.IsKind(SyntaxKind.UsingKeyword))
        {
            var start = Current.SpanStart;
            var firstCommentIndex = _customCommentOffsets.Count;
            Advance();
            while (!Current.IsKind(SyntaxKind.SemicolonToken))
            {
                if (Current.Kind() is SyntaxKind.EndOfFileToken or SyntaxKind.NamespaceKeyword or SyntaxKind.UsingKeyword or SyntaxKind.OpenBraceToken)
                    throw Error("Expected ';' to end the using directive.");

                Advance();
            }

            var declaration = ReadCSharpText(start, Current.Span.End, firstCommentIndex);
            var parsed = SyntaxFactory.ParseCompilationUnit(declaration);
            var diagnostic = parsed.GetDiagnostics().FirstOrDefault(item => item.Severity == DiagnosticSeverity.Error);
            if (diagnostic != null)
            {
                var span = diagnostic.Location.SourceSpan;
                throw new ContractSyntaxException(diagnostic.GetMessage(), new TextSpan(start + span.Start, span.Length));
            }

            if (parsed.Usings.Count != 1 || parsed.Members.Count != 0)
                throw new ContractSyntaxException("Expected a C# using directive.", new TextSpan(start, declaration.Length));

            usings.Add(parsed.Usings[0]);
            Advance();
        }

        return usings;
    }

    private ContractDefinition ParseContract(DeclarationMetadata metadata, List<DataDefinition> dataTypes, out DeclarationMetadata? followingMetadata)
    {
        followingMetadata = null;
        Advance();
        metadata.NameSpan = Current.Span;
        var name = ReadIdentifier("a contract name");
        var hasOpeningBrace = Current.IsKind(SyntaxKind.OpenBraceToken) && !StartsWithInlineResponse();
        if (hasOpeningBrace) Advance();

        var operations = new List<OperationDefinition>();
        while (!Current.IsKind(SyntaxKind.EndOfFileToken) && !Current.IsKind(SyntaxKind.CloseBraceToken))
        {
            var operationMetadata = ReadMetadata();
            if (StartsFollowingDeclaration(insideContract: true))
            {
                if (hasOpeningBrace) throw Error("Expected '}' to close the contract.");
                followingMetadata = operationMetadata;
                break;
            }

            operations.Add(ParseOperation(operationMetadata, dataTypes));
        }

        if (hasOpeningBrace) Expect(SyntaxKind.CloseBraceToken, "'}' to close the contract");
        if (!hasOpeningBrace && Current.IsKind(SyntaxKind.CloseBraceToken)) throw Error("Expected the end of the file.");
        return new ContractDefinition(name, metadata, operations);
    }

    private bool StartsWithInlineResponse()
    {
        var tokens = TokenizeAt(Current.Span.End);
        try
        {
            if (!AdvancePastGroup(ref tokens, SyntaxKind.OpenBraceToken, SyntaxKind.CloseBraceToken)) return false;
            if (tokens.Current.IsKind(SyntaxKind.ColonToken)) return true;
            if (!tokens.Current.IsKind(SyntaxKind.IdentifierToken)) return false;

            Advance(ref tokens, commentOffsets: null);
            return tokens.Current.Kind() is SyntaxKind.OpenParenToken or SyntaxKind.SemicolonToken;
        }
        finally
        {
            tokens.Dispose();
        }
    }

    private bool StartsFollowingDeclaration(bool insideContract)
    {
        if (Current.IsKind(SyntaxKind.EnumKeyword)) return true;
        if (Current.Text != "data" && (insideContract || Current.Text != "contract")) return false;

        var tokens = TokenizeAt(Current.Span.End);
        try
        {
            Advance(ref tokens, commentOffsets: null);
            if (!tokens.Current.IsKind(SyntaxKind.IdentifierToken)) return false;

            Advance(ref tokens, commentOffsets: null);
            // The keyword can also be a C# type in a property or operation signature.
            return tokens.Current.Kind() is not (SyntaxKind.SemicolonToken or SyntaxKind.EqualsToken or SyntaxKind.OpenParenToken);
        }
        finally
        {
            tokens.Dispose();
        }
    }

    private EnumDefinition ParseEnum(DeclarationMetadata metadata)
    {
        var start = Current.SpanStart;
        var firstCommentIndex = _customCommentOffsets.Count;
        Advance();
        metadata.NameSpan = Current.Span;
        ReadIdentifier("an enum name");
        if (Accept(SyntaxKind.ColonToken)) ReadDataType();
        Expect(SyntaxKind.OpenBraceToken, "'{' to open the enum");

        Dictionary<int, (TextSpan Span, ContractDocumentation Documentation)>? memberDocumentation = null;
        var depth = 1;
        var expressionDepth = 0;
        var atMemberStart = true;
        while (!Current.IsKind(SyntaxKind.EndOfFileToken))
        {
            if (atMemberStart && ContractDocumentation.ParseIfPresent(source, Current.SpanStart, Current.Text, cancellationToken, out var resumeAt,
                preserveCSharpDocumentation: true) is { } documentation)
            {
                var frontMatterStart = source.Lines.GetLineFromPosition(Current.SpanStart).Start;
                ResumeTokensAt(resumeAt);
                Advance();
                if (Current.Kind() is not (SyntaxKind.IdentifierToken or SyntaxKind.OpenBracketToken)) throw Error("Expected an enum member after the documentation.");

                memberDocumentation ??= [];
                memberDocumentation[Current.SpanStart - start] = (TextSpan.FromBounds(frontMatterStart - start, resumeAt - start), documentation);
            }

            var kind = Current.Kind();
            if (kind == SyntaxKind.OpenBraceToken) depth++;
            if (kind == SyntaxKind.CloseBraceToken && --depth == 0) break;
            if (kind is SyntaxKind.OpenParenToken or SyntaxKind.OpenBracketToken) expressionDepth++;
            if (kind is SyntaxKind.CloseParenToken or SyntaxKind.CloseBracketToken) expressionDepth--;
            atMemberStart = kind == SyntaxKind.CommaToken && depth == 1 && expressionDepth == 0;
            Advance();
        }

        if (depth != 0) throw Error("Expected '}' to close the enum.");
        var declaration = ReadCSharpText(start, Current.Span.End, firstCommentIndex);
        Advance();
        if (Accept(SyntaxKind.SemicolonToken)) declaration += ";";

        var csharpDeclaration = declaration;
        if (memberDocumentation != null)
        {
            // Keep the original offsets so Roslyn diagnostics and member spans map back to the DSL file.
            var masked = declaration.ToCharArray();
            foreach (var (span, _) in memberDocumentation.Values)
                for (var index = span.Start; index < span.End; index++)
                    if (masked[index] is not ('\r' or '\n')) masked[index] = ' ';
            csharpDeclaration = new string(masked);
        }

        var parsed = SyntaxFactory.ParseMemberDeclaration(csharpDeclaration);
        var diagnostic = parsed?.GetDiagnostics().FirstOrDefault(item => item.Severity == DiagnosticSeverity.Error);
        if (diagnostic != null)
        {
            var span = diagnostic.Location.SourceSpan;
            throw new ContractSyntaxException(diagnostic.GetMessage(), new TextSpan(start + span.Start, span.Length));
        }

        if (parsed is not EnumDeclarationSyntax enumSyntax) throw new ContractSyntaxException("Invalid C# enum declaration.", new TextSpan(start, declaration.Length));
        var documentedMembers = new List<EnumMemberDocumentation>();
        if (memberDocumentation != null)
        {
            foreach (var member in enumSyntax.Members)
            {
                if (!memberDocumentation.TryGetValue(member.SpanStart, out var frontMatter)) continue;

                var line = source.Lines.GetLineFromPosition(start + member.SpanStart);
                var lineText = line.ToString();
                var indent = lineText.Substring(0, lineText.Length - lineText.TrimStart().Length);
                var attributeNames = new HashSet<string>(member.AttributeLists.SelectMany(list => list.Attributes).Select(GetAttributeName), StringComparer.Ordinal);
                var memberMetadata = new DeclarationMetadata(frontMatter.Documentation, null, [], attributeNames, null, null);
                documentedMembers.Add(new EnumMemberDocumentation(frontMatter.Span, member.SpanStart, indent, memberMetadata));
            }
        }

        return new EnumDefinition(enumSyntax.Identifier.ValueText, declaration, new HashSet<string>(enumSyntax.Members.Select(member => member.Identifier.ValueText), StringComparer.Ordinal),
            metadata, documentedMembers, enumSyntax);
    }

    private DataDefinition ParseData(DeclarationMetadata metadata, out DeclarationMetadata? followingMetadata)
    {
        followingMetadata = null;
        Advance();
        metadata.NameSpan = Current.Span;
        var name = ReadIdentifier("a data type name");
        var baseType = Accept(SyntaxKind.ColonToken) ? ReadDataType() : null;
        var hasOpeningBrace = Accept(SyntaxKind.OpenBraceToken);

        var members = new List<DataMemberDefinition>();
        while (!Current.IsKind(SyntaxKind.CloseBraceToken) && !Current.IsKind(SyntaxKind.EndOfFileToken))
        {
            var memberMetadata = ReadMetadata();
            if (StartsFollowingDeclaration(insideContract: false))
            {
                if (hasOpeningBrace) throw Error("Expected '}' to close the data declaration.");
                followingMetadata = memberMetadata;
                break;
            }

            members.Add(ParseDataMember(memberMetadata));
        }

        if (hasOpeningBrace) Expect(SyntaxKind.CloseBraceToken, "'}' to close the data declaration");
        if (!hasOpeningBrace && Current.IsKind(SyntaxKind.CloseBraceToken)) throw Error("Unexpected '}' after a data declaration without an opening brace.");
        ValidateInlineUrlParameters(members);
        return new DataDefinition(name, baseType?.ToString(), GetDataTypeReference(baseType), metadata, members);
    }

    private DataMemberDefinition ParseDataMember(DeclarationMetadata metadata, bool inline = false)
    {
        var (propertyType, isRequired, inlineUrl, addedInVersion) = ReadDataMemberModifiers(metadata, inline);
        string name;
        string type;
        string? collectionType = null;
        string? typeReference = null;
        if (propertyType is IdentifierNameSyntax identifier && AtDataMemberSuffix(inline))
        {
            name = identifier.Identifier.Text;
            propertyType = StringPropertyType;
            type = "string";
        }
        else
        {
            metadata.NameSpan = Current.Span;
            name = ReadIdentifier("a data member name");
            propertyType = NormalizeDataPropertyType(propertyType);
            collectionType = GetCollectionPropertyType(propertyType);
            type = collectionType ?? propertyType.ToString();
            typeReference = GetDataTypeReference(propertyType);
        }

        string? constructedType = null;
        (string Name, int Position)? identifierDefault = null;
        var initializer = Accept(SyntaxKind.EqualsToken)
            ? ReadDataInitializer(ref type, propertyType, typeReference, inline, out constructedType, out identifierDefault)
            : GetImpliedDataInitializer(propertyType, typeReference, collectionType);
        if (!inline) Expect(SyntaxKind.SemicolonToken, "';' after the data member");
        else if (!Accept(SyntaxKind.CommaToken) && !Accept(SyntaxKind.SemicolonToken) && !Current.IsKind(SyntaxKind.CloseBraceToken))
            throw Error("Expected ',', ';', or '}' after the inline data member.");

        return new DataMemberDefinition(type, name, initializer, typeReference, constructedType, identifierDefault, metadata.NameSpan, isRequired, inlineUrl, addedInVersion, metadata);
    }

    private (TypeSyntax Type, bool Required, (int Sequence, TextSpan Span)? InlineUrl, string? AddedInVersion) ReadDataMemberModifiers(DeclarationMetadata metadata, bool inline)
    {
        bool? required = null;
        var hasUrlModifier = false;
        (int Sequence, TextSpan Span)? inlineUrl = null;
        string? addedInVersion = null;
        while (true)
        {
            var span = Current.Span;
            metadata.NameSpan = span;
            var version = ReadDataMemberVersion();
            var type = version == null ? ReadDataType() : null;
            if (type != null && (type is not IdentifierNameSyntax || AtDataMemberSuffix(inline)))
                return (type, required ?? true, inlineUrl, addedInVersion);

            var modifier = (type as IdentifierNameSyntax)?.Identifier.Text;
            if (version != null || modifier is "optional" or "required")
            {
                if (required != null) throw new ContractSyntaxException("Specify only one requiredness modifier.", span);
                if (metadata.HasAttribute("DataMember"))
                    throw new ContractSyntaxException("Use either a property modifier or an explicit DataMember attribute to set requiredness.", span);
                if (version != null && metadata.HasAttribute("AddedInVersion"))
                    throw new ContractSyntaxException("Use either a version modifier or an explicit AddedInVersion attribute.", span);
                if (version != null && GetRestUrlParameterMode(metadata.RestUrlParameter?.ArgumentList) is { Name: "Inline" })
                    throw new ContractSyntaxException("Inline URL parameters cannot be optional.", span);

                required = modifier == "required";
                addedInVersion = version;
            }
            else if (modifier is "named" or "inline")
            {
                if (hasUrlModifier) throw new ContractSyntaxException("Specify only one REST URL parameter modifier.", span);
                if (metadata.HasAttribute("RestUrlParameter"))
                    throw new ContractSyntaxException("Use either a REST URL parameter modifier or an explicit RestUrlParameter attribute.", span);

                hasUrlModifier = true;
                inlineUrl = modifier == "inline" ? ReadInlineUrlSequence(span) : null;
                if (modifier == "named" && Current.IsKind(SyntaxKind.OpenParenToken))
                    throw Error("Only inline URL parameters can specify a sequence.");

                var mode = inlineUrl == null ? "Named" : "Inline";
                var sequence = inlineUrl is { Sequence: > 0 } binding ? ", Sequence = " + binding.Sequence.ToString(CultureInfo.InvariantCulture) : string.Empty;
                metadata.AddAttribute("RestUrlParameter",
                    $"[global::CODE.Framework.Services.Contracts.RestUrlParameterAttribute(Mode = global::CODE.Framework.Services.Contracts.UrlParameterMode.{mode}{sequence})]");
            }
            else return (type!, required ?? true, inlineUrl, addedInVersion);

            if (required == false && inlineUrl != null)
                throw new ContractSyntaxException("Inline URL parameters cannot be optional.", span);
        }
    }

    private string? ReadDataMemberVersion()
    {
        var token = Current;
        if (!token.IsKind(SyntaxKind.IdentifierToken) || token.Text.Length < 2 || token.Text[0] != 'v') return null;
        for (var index = 1; index < token.Text.Length; index++)
            if (token.Text[index] is < '0' or > '9') return null;

        var end = token.Span.End;
        if (end + 1 >= text.Length || text[end] != '.' || text[end + 1] is < '0' or > '9') return null;
        while (end < text.Length && text[end] is '.' or (>= '0' and <= '9')) end++;

        var start = token.SpanStart + 1;
        var version = text.Substring(start, end - start);
        if (!Version.TryParse(version, out var parsed) || parsed.Build < 0 || parsed.Revision >= 0 ||
            end < text.Length && SyntaxFacts.IsIdentifierPartCharacter(text[end]))
            throw new ContractSyntaxException("Expected a member version in the form vMAJOR.MINOR.PATCH, such as v1.0.1.", TextSpan.FromBounds(token.SpanStart, end));

        while (Current.SpanStart < end) Advance();
        return version;
    }

    private (int Sequence, TextSpan Span) ReadInlineUrlSequence(TextSpan modifier)
    {
        if (!Accept(SyntaxKind.OpenParenToken)) return (0, modifier);
        var token = Current;
        if (!token.IsKind(SyntaxKind.NumericLiteralToken) || token.Value is not int sequence || sequence < 0)
            throw Error("Expected a nonnegative integer inline URL sequence.");

        Advance();
        Expect(SyntaxKind.CloseParenToken, "')' after the inline URL sequence");
        return (sequence, token.Span);
    }

    private static void ValidateInlineUrlParameters(List<DataMemberDefinition> members)
    {
        if (!members.Any(static member => member.InlineUrl != null)) return;

        var positions = new List<(int Sequence, TextSpan Span)>();
        var hasUnevaluatedAttribute = false;
        foreach (var member in members)
        {
            if (member.InlineUrl is { } shorthand)
            {
                positions.Add(shorthand);
                continue;
            }

            if (member.Metadata.RestUrlParameter is not { ArgumentList: { } arguments }) continue;
            var (mode, modeName) = GetRestUrlParameterMode(arguments);
            if (mode == null || modeName == "Named") continue;
            var sequence = arguments.Arguments.FirstOrDefault(static argument => argument.NameEquals?.Name.Identifier.ValueText == "Sequence")?.Expression;
            if (modeName != "Inline" || sequence is not (null or LiteralExpressionSyntax { Token.Value: int }))
            {
                hasUnevaluatedAttribute = true;
                continue;
            }

            positions.Add((sequence is LiteralExpressionSyntax { Token.Value: int position } ? position : 0, member.NameSpan));
        }

        var expected = 0;
        var previous = -1;
        foreach (var (sequence, span) in positions.OrderBy(static entry => entry.Sequence))
        {
            if (sequence == previous) throw new ContractSyntaxException($"Inline URL sequence {sequence} is already assigned to another property.", span);
            if (!hasUnevaluatedAttribute && sequence != expected)
                throw new ContractSyntaxException($"Inline URL sequences must start at 0 and have no gaps. Expected {expected} before {sequence}.", span);

            previous = sequence;
            expected++;
        }
    }

    private static (ExpressionSyntax? Expression, string? Name) GetRestUrlParameterMode(AttributeArgumentListSyntax? arguments)
    {
        var mode = arguments?.Arguments.FirstOrDefault(static argument => argument.NameEquals?.Name.Identifier.ValueText == "Mode")?.Expression;
        var name = mode switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            _ => null
        };
        return (mode, name);
    }

    private bool AtDataMemberSuffix(bool inline) => Current.IsKind(SyntaxKind.EqualsToken) || AtDataMemberEnd(inline);

    private bool AtDataMemberEnd(bool inline) => Current.IsKind(SyntaxKind.SemicolonToken) ||
        (inline && Current.Kind() is SyntaxKind.CommaToken or SyntaxKind.CloseBraceToken);

    private TypeSyntax ReadDataType()
    {
        var start = Current.SpanStart;
        var type = SyntaxFactory.ParseTypeName(text, offset: start, consumeFullText: false);
        if (type.ContainsDiagnostics || type.Span.IsEmpty) throw Error("Expected a C# type.");

        var end = start + type.Span.End;
        while (!Current.IsKind(SyntaxKind.EndOfFileToken) && Current.SpanStart < end) Advance();
        return type;
    }

    private static TypeSyntax NormalizeDataPropertyType(TypeSyntax type)
    {
        var aliases = type.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
            .Where(static name => name.Parent is not (QualifiedNameSyntax or AliasQualifiedNameSyntax) && GetDataPropertyAlias(name.Identifier.Text) != null);
        return type.ReplaceNodes(aliases, static (name, _) => GetDataPropertyAlias(name.Identifier.Text)!.WithTriviaFrom(name));
    }

    private static TypeSyntax? GetDataPropertyAlias(string name) => name switch
    {
        "Guid" or "guid" or "uid" or "id" => GuidPropertyType,
        "boolean" or "bit" => BooleanPropertyType,
        "datetime" => DateTimePropertyType,
        _ => null
    };

    private static string? GetCollectionPropertyType(TypeSyntax type)
    {
        var nullable = type as NullableTypeSyntax;
        if ((nullable?.ElementType ?? type) is not ArrayTypeSyntax array ||
            array.RankSpecifiers.Any(static rank => rank.Rank != 1 || rank.Sizes[0] is not OmittedArraySizeExpressionSyntax)) return null;

        var listRanks = array.RankSpecifiers.Count;
        var elementType = array.ElementType.ToString();
        if (array.ElementType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.ByteKeyword } ||
            (array.ElementType is QualifiedNameSyntax && GetDataTypeReference(array.ElementType) is "System.Byte" or "global::System.Byte"))
        {
            listRanks--;
            if (listRanks == 0) return type.ToString();
            elementType += "[]";
        }

        var listType = new StringBuilder();
        for (var index = 0; index < listRanks; index++) listType.Append("global::System.Collections.Generic.List<");
        listType.Append(elementType).Append('>', listRanks);
        if (nullable != null) listType.Append('?');
        return listType.ToString();
    }

    private static string? GetImpliedDataInitializer(TypeSyntax type, string? typeReference, string? collectionType)
    {
        if (type is NullableTypeSyntax) return "null";
        if (collectionType != null) return "[]";

        if (type is PredefinedTypeSyntax predefined)
            return predefined.Keyword.Kind() switch
            {
                SyntaxKind.StringKeyword => "string.Empty",
                SyntaxKind.FloatKeyword => "0f",
                SyntaxKind.DoubleKeyword => "0d",
                SyntaxKind.DecimalKeyword => "0m",
                SyntaxKind.ByteKeyword or SyntaxKind.SByteKeyword or SyntaxKind.ShortKeyword or SyntaxKind.UShortKeyword or
                    SyntaxKind.IntKeyword or SyntaxKind.UIntKeyword or SyntaxKind.LongKeyword or SyntaxKind.ULongKeyword => "0",
                _ => null
            };

        if (type is IdentifierNameSyntax { Identifier.Text: "nint" or "nuint" }) return "0";
        if (typeReference?.StartsWith("global::", StringComparison.Ordinal) == true) typeReference = typeReference.Substring("global::".Length);
        return typeReference switch
        {
            "System.String" => "string.Empty",
            "System.Guid" => GuidTypeName + ".Empty",
            "System.Single" => "0f",
            "System.Double" => "0d",
            "System.Decimal" => "0m",
            "System.Byte" or "System.SByte" or "System.Int16" or "System.UInt16" or "System.Int32" or "System.UInt32" or "System.Int64" or "System.UInt64" => "0",
            "System.IntPtr" or "System.UIntPtr" or "System.Int128" or "System.UInt128" or "System.Half" or "System.Numerics.BigInteger" or "System.Numerics.Complex" => "default",
            _ => null
        };
    }

    internal static string? GetDataTypeReference(TypeSyntax? type)
    {
        if (type is NullableTypeSyntax nullable) type = nullable.ElementType;
        if (type is IdentifierNameSyntax identifier) return identifier.Identifier.ValueText;
        if (type is not NameSyntax name) return null;

        var reference = new StringBuilder();
        foreach (var token in name.DescendantTokens())
        {
            if (token.Kind() is not (SyntaxKind.IdentifierToken or SyntaxKind.DotToken or SyntaxKind.ColonColonToken or SyntaxKind.GlobalKeyword)) return null;
            reference.Append(token.ValueText);
        }

        return reference.ToString();
    }

    private string ReadDataInitializer(ref string type, TypeSyntax propertyType, string? typeReference, bool inline, out string? constructedType,
        out (string Name, int Position)? identifierDefault)
    {
        constructedType = null;
        identifierDefault = null;
        if (Current.IsKind(SyntaxKind.CharacterLiteralToken) && Current.Text == "''") return ReadEmptyDataInitializer(ref type, inline);

        var start = Current.SpanStart;
        var firstCommentIndex = _customCommentOffsets.Count;
        int? expressionEnd = null;
        var mayContainTypeArguments = false;
        var probedCustomComments = false;
        var depth = 0;
        while (!Current.IsKind(SyntaxKind.EndOfFileToken))
        {
            if (depth == 0 && Current.Kind() is SyntaxKind.SemicolonToken or SyntaxKind.CloseBraceToken) break;
            if (inline && depth == 0)
            {
                if (Current.IsKind(SyntaxKind.LessThanToken)) mayContainTypeArguments = true;
                if (Current.IsKind(SyntaxKind.CommaToken))
                {
                    // Roslyn distinguishes generic argument commas from property separators.
                    expressionEnd ??= start + SyntaxFactory.ParseExpression(text, offset: start, consumeFullText: false).Span.End;
                    if (Current.SpanStart >= expressionEnd && mayContainTypeArguments && !probedCustomComments)
                    {
                        expressionEnd = ReadInlineExpressionEnd(start, expressionEnd.Value);
                        probedCustomComments = true;
                    }

                    if (Current.SpanStart >= expressionEnd) break;
                }
            }

            if (Current.IsKind(SyntaxKind.OpenBraceToken)) depth++;
            if (Current.IsKind(SyntaxKind.CloseBraceToken)) depth--;
            if (inline && Current.Kind() is SyntaxKind.OpenParenToken or SyntaxKind.OpenBracketToken) depth++;
            if (inline && Current.Kind() is SyntaxKind.CloseParenToken or SyntaxKind.CloseBracketToken) depth--;
            Advance();
        }

        if (start == Current.SpanStart) throw Error("Expected a C# initializer expression.");
        if (!AtDataMemberEnd(inline)) throw Error(inline ? "Expected ',', ';', or '}' after the inline data member." : "Expected ';' after the data member.");

        var initializer = ReadCSharpText(start, Current.SpanStart, firstCommentIndex);
        var expression = SyntaxFactory.ParseExpression(initializer);
        var diagnostic = expression.GetDiagnostics().FirstOrDefault(item => item.Severity == DiagnosticSeverity.Error);
        if (diagnostic != null)
        {
            var span = diagnostic.Location.SourceSpan;
            throw new ContractSyntaxException(diagnostic.GetMessage(), new TextSpan(start + span.Start, span.Length));
        }

        while (expression is ParenthesizedExpressionSyntax parenthesized) expression = parenthesized.Expression;
        if (expression is IdentifierNameSyntax identifier)
        {
            string? memberReference = null;
            if (Bounds.TryGetValue(identifier.Identifier.Text, out var bound) && GetBoundedType(propertyType, typeReference) is { } boundedType)
                memberReference = $"{boundedType}.{bound}";
            else if (DateTimeDefaults.TryGetValue(identifier.Identifier.Text, out var dateTimeDefault) && typeReference is "DateTime" or "System.DateTime" or DateTimeTypeName &&
                (propertyType is NullableTypeSyntax nullable ? nullable.ElementType : propertyType) is not IdentifierNameSyntax { Identifier.Text: "@DateTime" })
                memberReference = $"{DateTimeTypeName}.{dateTimeDefault}";

            if (memberReference != null) return initializer.Substring(0, identifier.SpanStart) + memberReference + initializer.Substring(identifier.Span.End);

            identifierDefault = (identifier.Identifier.ValueText, identifier.SpanStart);
        }
        constructedType = expression switch
        {
            ImplicitObjectCreationExpressionSyntax => typeReference,
            ObjectCreationExpressionSyntax creation => GetDataTypeReference(creation.Type),
            _ => null
        };
        return initializer;
    }

    private int ReadInlineExpressionEnd(int start, int originalEnd)
    {
        var commentOffsets = new List<int>();
        var tokens = TokenizeAt(start);
        var depth = 0;
        try
        {
            while (true)
            {
                Advance(ref tokens, commentOffsets);
                var kind = tokens.Current.Kind();
                if (kind == SyntaxKind.EndOfFileToken || (depth == 0 && kind is SyntaxKind.SemicolonToken or SyntaxKind.CloseBraceToken)) break;
                if (kind == SyntaxKind.OpenBraceToken) depth++;
                if (kind == SyntaxKind.CloseBraceToken) depth--;
            }

            if (commentOffsets.Count == 0) return originalEnd;
            var normalized = ReadCSharpText(start, tokens.Current.SpanStart, commentOffsets, 0);
            return start + SyntaxFactory.ParseExpression(normalized, consumeFullText: false).Span.End;
        }
        finally
        {
            tokens.Dispose();
        }
    }

    private static TypeSyntax? GetBoundedType(TypeSyntax propertyType, string? typeReference)
    {
        var type = propertyType is NullableTypeSyntax nullable ? nullable.ElementType : propertyType;
        if (type is PredefinedTypeSyntax predefined)
            return predefined.Keyword.Kind() is SyntaxKind.ByteKeyword or SyntaxKind.SByteKeyword or SyntaxKind.ShortKeyword or SyntaxKind.UShortKeyword or
                SyntaxKind.IntKeyword or SyntaxKind.UIntKeyword or SyntaxKind.LongKeyword or SyntaxKind.ULongKeyword or SyntaxKind.FloatKeyword or
                SyntaxKind.DoubleKeyword or SyntaxKind.DecimalKeyword or SyntaxKind.CharKeyword ? type : null;

        if (type is IdentifierNameSyntax { Identifier.Text: "nint" or "nuint" }) return type;
        if (type is IdentifierNameSyntax identifier && identifier.Identifier.Text.StartsWith("@", StringComparison.Ordinal)) return null;
        if (typeReference?.StartsWith("global::", StringComparison.Ordinal) == true) typeReference = typeReference.Substring("global::".Length);

        var name = typeReference?.StartsWith("System.", StringComparison.Ordinal) == true ? typeReference.Substring("System.".Length) : typeReference;
        return name switch
        {
            "Byte" or "SByte" or "Int16" or "UInt16" or "Int32" or "UInt32" or "Int64" or "UInt64" or "IntPtr" or "UIntPtr" or
                "Int128" or "UInt128" or "Half" or "Single" or "Double" or "Decimal" or "Char" or "DateTime" or "DateTimeOffset" or "DateOnly" or "TimeOnly" or "TimeSpan" or
                "NFloat" or "Runtime.InteropServices.NFloat" or
                "SqlByte" or "SqlInt16" or "SqlInt32" or "SqlInt64" or "SqlDecimal" or "SqlDouble" or "SqlSingle" or "SqlMoney" or "SqlDateTime" or
                "Data.SqlTypes.SqlByte" or "Data.SqlTypes.SqlInt16" or "Data.SqlTypes.SqlInt32" or "Data.SqlTypes.SqlInt64" or "Data.SqlTypes.SqlDecimal" or
                "Data.SqlTypes.SqlDouble" or "Data.SqlTypes.SqlSingle" or "Data.SqlTypes.SqlMoney" or "Data.SqlTypes.SqlDateTime" => type,
            _ => null
        };
    }

    private string ReadEmptyDataInitializer(ref string type, bool inline)
    {
        var span = Current.Span;
        Advance();
        if (!AtDataMemberEnd(inline))
            throw new ContractSyntaxException("The empty default '' must be the whole property initializer.", span);

        var spelling = string.Concat(SyntaxFactory.ParseTokens(type).Select(token => token.Text));
        var nullable = spelling.EndsWith("?", StringComparison.Ordinal);
        var underlyingType = nullable ? spelling.Substring(0, spelling.Length - 1) : spelling;
        switch (underlyingType)
        {
            case "string" or "String" or "System.String" or "global::System.String":
                type = nullable ? "string?" : "string";
                return "string.Empty";
            case "System.Guid" or GuidTypeName:
                type = nullable ? GuidTypeName + "?" : GuidTypeName;
                return GuidTypeName + ".Empty";
            default:
                throw new ContractSyntaxException("The empty default '' is only supported for string and Guid properties.", span);
        }
    }

    private OperationDefinition ParseOperation(DeclarationMetadata metadata, List<DataDefinition> dataTypes)
    {
        var isAsync = true;
        var hasExecutionModifier = false;
        string? explicitVerb = null;
        while (true)
        {
            var modifier = Current.Text;
            if (modifier is "async" or "sync" or ">")
            {
                if (hasExecutionModifier) throw Error("Specify only one execution modifier.");
                isAsync = modifier == "async";
                hasExecutionModifier = true;
            }
            else if (RestVerbs.TryGetValue(modifier, out var verb) && IsRestVerbModifier())
            {
                if (explicitVerb != null) throw Error("Specify only one REST verb keyword.");
                explicitVerb = verb;
            }
            else break;

            Advance();
        }

        var wrappedResponse = Accept(SyntaxKind.OpenParenToken);
        var responseMetadata = wrappedResponse ? ReadMetadata() : null;
        var nameToken = Current;
        var firstName = AtInlineDataStart() ? null : ReadQualifiedName();
        string name;
        string response;
        var implicitResponse = firstName == null;
        if (wrappedResponse || AtInlineDataStart())
        {
            var declaration = ParseInlineData(firstName, TextSpan.FromBounds(nameToken.SpanStart, Current.SpanStart), responseMetadata ?? ReadMetadata(), "response");
            if (wrappedResponse) Expect(SyntaxKind.CloseParenToken, "')' after the inline response type");

            nameToken = Current;
            name = ReadIdentifier("an operation name");
            var responseType = declaration.ToDataDefinition($"{name}Response");
            dataTypes.Add(responseType);
            response = responseType.Name;
        }
        else if (Current.Kind() is SyntaxKind.OpenParenToken or SyntaxKind.SemicolonToken)
        {
            name = firstName!;
            if (name.Contains("."))
                throw new ContractSyntaxException("An operation name must be a single identifier.", TextSpan.FromBounds(nameToken.SpanStart, Current.SpanStart));
            response = $"{name}Response";
            implicitResponse = true;
        }
        else
        {
            response = firstName!;
            nameToken = Current;
            name = ReadIdentifier("an operation name");
        }

        var request = $"{name}Request";
        var implicitRequest = true;
        if (Accept(SyntaxKind.OpenParenToken))
        {
            implicitRequest = Current.IsKind(SyntaxKind.CloseParenToken) || AtInlineDataStart();
            if (!Current.IsKind(SyntaxKind.CloseParenToken)) request = ParseOperationRequest(request, dataTypes);
            if (Current.IsKind(SyntaxKind.CommaToken)) throw Error("An operation takes exactly one request type.");
            Expect(SyntaxKind.CloseParenToken, "')' after the request type");
        }

        Expect(SyntaxKind.SemicolonToken, "';'");

        var operationName = nameToken.ValueText;
        var prefix = FindRestPrefix(operationName);
        var restName = prefix != null && operationName.Length > prefix.Length ? operationName.Substring(prefix.Length) : null;
        var inferredVerb = prefix == SaveRestPrefix ? "PostOrPut" : prefix ?? "Post";
        metadata.ApplyRestDefaults(explicitVerb ?? inferredVerb, restName);

        metadata.NameSpan = nameToken.Span;
        return new OperationDefinition(name, isAsync, request, response, metadata, implicitRequest, implicitResponse);
    }

    private string ParseOperationRequest(string defaultName, List<DataDefinition> dataTypes)
    {
        var start = Current.SpanStart;
        var metadata = ReadMetadata();
        var hasMetadata = Current.SpanStart != start;
        var nameStart = Current.SpanStart;
        var name = AtInlineDataStart() ? null : ReadQualifiedName();
        if (!AtInlineDataStart())
        {
            if (hasMetadata) throw Error("Expected '{' to open the inline request type.");
            return name!;
        }

        var declaration = ParseInlineData(name, TextSpan.FromBounds(nameStart, Current.SpanStart), metadata, "request").ToDataDefinition(defaultName);
        dataTypes.Add(declaration);
        return declaration.Name;
    }

    private bool AtInlineDataStart() => Current.Kind() is SyntaxKind.OpenBraceToken or SyntaxKind.ColonToken;

    private InlineDataDefinition ParseInlineData(string? name, TextSpan nameSpan, DeclarationMetadata metadata, string role)
    {
        if (name?.IndexOf('.') >= 0)
            throw new ContractSyntaxException($"An inline {role} type name must be a single identifier.", nameSpan);

        var baseType = Accept(SyntaxKind.ColonToken) ? ReadDataType() : null;
        Expect(SyntaxKind.OpenBraceToken, $"'{{' to open the inline {role} type");
        var members = new List<DataMemberDefinition>();
        while (Current.Kind() is not (SyntaxKind.CloseBraceToken or SyntaxKind.EndOfFileToken))
            members.Add(ParseDataMember(ReadMetadata(), inline: true));

        Expect(SyntaxKind.CloseBraceToken, $"'}}' to close the inline {role} type");
        if (Current.IsKind(SyntaxKind.ColonToken))
        {
            if (baseType != null) throw Error($"Specify the inline {role} base type only once.");
            Advance();
            baseType = ReadDataType();
        }

        ValidateInlineUrlParameters(members);
        return new InlineDataDefinition(name, baseType, metadata, members);
    }

    private bool IsRestVerbModifier()
    {
        var tokens = TokenizeAt(Current.Span.End);
        try
        {
            Advance(ref tokens, commentOffsets: null);
            if (!tokens.Current.IsKind(SyntaxKind.OpenParenToken))
                return tokens.Current.Kind() is SyntaxKind.IdentifierToken or SyntaxKind.GreaterThanToken or SyntaxKind.OpenBraceToken or SyntaxKind.ColonToken;

            // A verb can also be an operation name followed by its own request parentheses.
            return AdvancePastGroup(ref tokens, SyntaxKind.OpenParenToken, SyntaxKind.CloseParenToken) && tokens.Current.IsKind(SyntaxKind.IdentifierToken);
        }
        finally
        {
            tokens.Dispose();
        }
    }

    private DeclarationMetadata ReadMetadata()
    {
        var documentation = ContractDocumentation.ParseIfPresent(source, Current.SpanStart, Current.Text, cancellationToken, out var resumeAt);
        if (documentation != null)
        {
            ResumeTokensAt(resumeAt);
            Advance();
        }

        documentation ??= new ContractDocumentation();
        var leadingTrivia = Current.LeadingTrivia;
        var attributes = new List<string>();
        var attributeNames = new HashSet<string>(StringComparer.Ordinal);
        (int Index, AttributeSyntax Attribute)? rest = null;
        AttributeSyntax? restUrlParameter = null;
        while (Current.IsKind(SyntaxKind.OpenBracketToken))
        {
            var attribute = ReadAttributeList(attributeNames, out var restAttribute, ref restUrlParameter);
            if (restAttribute != null && rest == null) rest = (attributes.Count, restAttribute);
            attributes.Add(attribute);
        }

        string? csharpDocumentation = null;
        if (Current.IsKind(SyntaxKind.EnumKeyword))
            foreach (var trivia in leadingTrivia)
                if (trivia.Kind() is SyntaxKind.SingleLineDocumentationCommentTrivia or SyntaxKind.MultiLineDocumentationCommentTrivia)
                    csharpDocumentation += trivia.ToFullString();

        return new DeclarationMetadata(documentation, csharpDocumentation, attributes, attributeNames, rest, restUrlParameter);
    }

    private string ReadAttributeList(HashSet<string> attributeNames, out AttributeSyntax? restAttribute, ref AttributeSyntax? restUrlParameter)
    {
        restAttribute = null;
        var start = Current.SpanStart;
        var firstCommentIndex = _customCommentOffsets.Count;
        Advance();
        var depth = 1;
        while (true)
        {
            if (Current.IsKind(SyntaxKind.EndOfFileToken)) throw Error("Expected ']' to close the attribute list.");
            if (Current.IsKind(SyntaxKind.OpenBracketToken)) depth++;
            if (Current.IsKind(SyntaxKind.CloseBracketToken) && --depth == 0) break;
            Advance();
        }

        var attributeText = ReadCSharpText(start, Current.Span.End, firstCommentIndex);
        Advance();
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
                var name = GetAttributeName(attribute);
                attributeNames.Add(name);
                if (name == "Rest") restAttribute ??= attribute;
                if (name == "RestUrlParameter") restUrlParameter = attribute;
            }
        }

        return attributeText;
    }

    private static string GetAttributeName(AttributeSyntax attribute)
    {
        const string suffix = "Attribute";
        var name = attribute.Name.GetLastToken().ValueText;
        return name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal) ? name.Substring(0, name.Length - suffix.Length) : name;
    }

    private string ReadCSharpText(int start, int end, int firstCommentIndex) => ReadCSharpText(start, end, _customCommentOffsets, firstCommentIndex);

    private string ReadCSharpText(int start, int end, List<int> commentOffsets, int firstCommentIndex)
    {
        var fragment = text.Substring(start, end - start);
        if (firstCommentIndex == commentOffsets.Count) return fragment;

        var converted = new StringBuilder(fragment);
        for (var index = firstCommentIndex; index < commentOffsets.Count; index++)
        {
            var offset = commentOffsets[index] - start;
            converted[offset] = '/';
            converted[offset + 1] = '/';
        }

        return converted.ToString();
    }

    private static string FormatRestAttribute(string verb, string? name) => $"[global::CODE.Framework.Services.Contracts.RestAttribute({FormatRestArguments(verb, name)})]";

    private static string FormatRestArguments(string? verb, string? name)
    {
        var method = verb == null ? string.Empty : $"Method = global::CODE.Framework.Services.Contracts.RestMethods.{verb}";
        if (name == null) return method;
        var nameArgument = "Name = " + SymbolDisplay.FormatLiteral(name, quote: true);
        return verb == null ? nameArgument : method + ", " + nameArgument;
    }

    private static string? FindRestPrefix(string operationName)
    {
        foreach (var prefix in RestPrefixes)
            if (operationName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return prefix;

        return null;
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

    private void Advance() => Advance(ref _tokens, _customCommentOffsets);

    private bool AdvancePastGroup(ref IEnumerator<SyntaxToken> tokens, SyntaxKind opening, SyntaxKind closing)
    {
        var depth = 1;
        while (depth > 0)
        {
            Advance(ref tokens, commentOffsets: null);
            var token = tokens.Current;
            if (ContractDocumentation.ParseIfPresent(source, token.SpanStart, token.Text, cancellationToken, out var resumeAt) != null)
            {
                tokens.Dispose();
                tokens = TokenizeAt(resumeAt);
                continue;
            }

            var kind = token.Kind();
            if (kind == SyntaxKind.EndOfFileToken) return false;
            if (kind == opening) depth++;
            if (kind == closing) depth--;
        }

        Advance(ref tokens, commentOffsets: null);
        return true;
    }

    private void Advance(ref IEnumerator<SyntaxToken> tokens, List<int>? commentOffsets)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            tokens.MoveNext();
            var token = tokens.Current;
            if (!StartsCustomComment(token)) return;

            var line = source.Lines.GetLineFromPosition(token.SpanStart);
            commentOffsets?.Add(token.SpanStart);
            tokens.Dispose();
            tokens = TokenizeAt(line.EndIncludingLineBreak);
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
        _tokens = TokenizeAt(position);
    }

    private IEnumerator<SyntaxToken> TokenizeAt(int position) => SyntaxFactory.ParseTokens(text, offset: position, initialTokenPosition: position).GetEnumerator();

    private ContractSyntaxException Error(string message) => new(message, Current.Span);

    internal sealed class ContractFile(string? declaredNamespace, IReadOnlyList<UsingDirectiveSyntax> fileUsings, IReadOnlyList<UsingDirectiveSyntax> namespaceUsings,
        ContractDefinition? contract, IReadOnlyList<DataDefinition> dataTypes, IReadOnlyList<EnumDefinition> enums)
    {
        internal string? DeclaredNamespace { get; } = declaredNamespace;
        internal IReadOnlyList<UsingDirectiveSyntax> FileUsings { get; } = fileUsings;
        internal IReadOnlyList<UsingDirectiveSyntax> NamespaceUsings { get; } = namespaceUsings;
        internal ContractDefinition? Contract { get; } = contract;
        internal IReadOnlyList<DataDefinition> DataTypes { get; } = dataTypes;
        internal IReadOnlyList<EnumDefinition> Enums { get; } = enums;
    }

    internal sealed class ContractDefinition(string name, DeclarationMetadata metadata, IReadOnlyList<OperationDefinition> operations)
    {
        internal string Name { get; } = name;
        internal DeclarationMetadata Metadata { get; } = metadata;
        internal IReadOnlyList<OperationDefinition> Operations { get; } = operations;
    }

    private sealed class InlineDataDefinition(string? name, TypeSyntax? baseType, DeclarationMetadata metadata, IReadOnlyList<DataMemberDefinition> members)
    {
        internal DataDefinition ToDataDefinition(string defaultName) => new(name ?? defaultName, baseType?.ToString(), GetDataTypeReference(baseType), metadata, members);
    }

    internal sealed class DataDefinition(string name, string? baseType, string? baseTypeReference, DeclarationMetadata metadata, IReadOnlyList<DataMemberDefinition> members)
    {
        internal string Name { get; } = name;
        internal string? BaseType { get; } = baseType;
        internal string? BaseTypeReference { get; } = baseTypeReference;
        internal DeclarationMetadata Metadata { get; } = metadata;
        internal IReadOnlyList<DataMemberDefinition> Members { get; } = members;
    }

    internal sealed class EnumDefinition(string name, string declaration, HashSet<string> members, DeclarationMetadata metadata,
        IReadOnlyList<EnumMemberDocumentation> documentedMembers, EnumDeclarationSyntax syntax)
    {
        internal EnumDeclarationSyntax Syntax { get; } = syntax;
        internal string Name { get; } = name;
        internal string Declaration { get; } = declaration;
        internal DeclarationMetadata Metadata { get; } = metadata;
        internal IReadOnlyList<EnumMemberDocumentation> DocumentedMembers { get; } = documentedMembers;

        internal bool HasMember(string memberName) => members.Contains(memberName);
    }

    internal sealed class EnumMemberDocumentation(TextSpan frontMatter, int memberStart, string indent, DeclarationMetadata metadata)
    {
        internal TextSpan FrontMatter { get; } = frontMatter;
        internal int MemberStart { get; } = memberStart;
        internal string Indent { get; } = indent;
        internal DeclarationMetadata Metadata { get; } = metadata;
    }

    internal sealed class DataMemberDefinition(string type, string name, string? initializer, string? typeReference, string? constructedType,
        (string Name, int Position)? identifierDefault, TextSpan nameSpan, bool isRequired, (int Sequence, TextSpan Span)? inlineUrl, string? addedInVersion, DeclarationMetadata metadata)
    {
        internal string Type { get; } = type;
        internal string Name { get; } = name;
        internal string? Initializer { get; } = initializer;
        internal string? TypeReference { get; } = typeReference;
        internal string? ConstructedType { get; } = constructedType;
        internal (string Name, int Position)? IdentifierDefault { get; } = identifierDefault;
        internal TextSpan NameSpan { get; } = nameSpan;
        internal bool IsRequired { get; } = isRequired;
        internal (int Sequence, TextSpan Span)? InlineUrl { get; } = inlineUrl;
        internal string? AddedInVersion { get; } = addedInVersion;
        internal DeclarationMetadata Metadata { get; } = metadata;
    }

    internal sealed class OperationDefinition(string name, bool isAsync, string request, string response, DeclarationMetadata metadata, bool implicitRequest, bool implicitResponse)
    {
        internal bool ImplicitRequest { get; } = implicitRequest;
        internal bool ImplicitResponse { get; } = implicitResponse;
        internal string Name { get; } = name;
        internal bool IsAsync { get; } = isAsync;
        internal string Request { get; } = request;
        internal string Response { get; } = response;
        internal DeclarationMetadata Metadata { get; } = metadata;
    }

    internal sealed class DeclarationMetadata(ContractDocumentation documentation, string? csharpDocumentation, List<string> attributes, HashSet<string> attributeNames,
        (int Index, AttributeSyntax Attribute)? rest, AttributeSyntax? restUrlParameter)
    {
        internal TextSpan NameSpan { get; set; }
        internal ContractDocumentation Documentation { get; } = documentation;
        internal string? CSharpDocumentation { get; } = csharpDocumentation;
        internal IReadOnlyList<string> Attributes => attributes;
        internal AttributeSyntax? RestUrlParameter { get; } = restUrlParameter;

        internal bool HasAttribute(string name) => attributeNames.Contains(name);

        internal void ApplyRestDefaults(string verb, string? name)
        {
            if (rest is { } explicitRest)
            {
                var arguments = explicitRest.Attribute.ArgumentList;
                var hasMethod = arguments?.Arguments.Any(static argument => argument.NameEquals?.Name.Identifier.ValueText == "Method") == true;
                var hasName = arguments?.Arguments.Any(static argument => argument.NameEquals?.Name.Identifier.ValueText == "Name") == true;
                var defaults = FormatRestArguments(hasMethod ? null : verb, hasName ? null : name);
                if (defaults.Length > 0)
                    attributes[explicitRest.Index] = arguments == null
                        ? attributes[explicitRest.Index].Insert(explicitRest.Attribute.Name.Span.End, "(" + defaults + ")")
                        : attributes[explicitRest.Index].Insert(arguments.CloseParenToken.SpanStart, (arguments.Arguments.Count > 0 ? ", " : string.Empty) + defaults);
            }
            else AddAttribute("Rest", FormatRestAttribute(verb, name));
        }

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
