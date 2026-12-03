using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis.Text;
using static CODE.Framework.Services.Dsl.ContractParser;

namespace CODE.Framework.Services.Dsl;

internal sealed class ContractDocumentation
{
    internal string? Summary { get; private set; }
    internal string? Description { get; private set; }
    internal string? ExternalDescription { get; private set; }
    internal string? ExternalUrl { get; private set; }

    internal static ContractDocumentation? ParseIfPresent(SourceText source, int position, string token, CancellationToken cancellationToken, out int resumeAt,
        bool preserveCSharpDocumentation = false)
    {
        resumeAt = position;
        if (!IsDocumentationKey(token)) return null;

        var opening = source.Lines.GetLineFromPosition(position);
        var line = opening.ToString();
        var indent = Indent(line);
        if (position != opening.Start + indent || ReadKey(line, indent) != token) return null;

        return new FrontMatterReader(source, opening.LineNumber, indent, cancellationToken, preserveCSharpDocumentation).Read(out resumeAt);
    }

    private static int Indent(string line) => line.Length - line.TrimStart().Length;

    private static bool IsDocumentationKey(string? key) => key is "summary" or "description" or "externalDocumentation";

    private static bool IsLineComment(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.StartsWith("--", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith("\\\\", StringComparison.Ordinal);
    }

    private static string? ReadKey(string line, int expectedIndent)
    {
        if (Indent(line) != expectedIndent) return null;
        var separator = line.IndexOf(':');
        return separator > expectedIndent ? line.Substring(expectedIndent, separator - expectedIndent).TrimEnd() : null;
    }

    private sealed class FrontMatterReader(SourceText source, int first, int indent, CancellationToken cancellationToken, bool preserveCSharpDocumentation)
    {
        private int _lineNumber = first;

        private string Current => source.Lines[_lineNumber].ToString();

        internal ContractDocumentation Read(out int resumeAt)
        {
            var documentation = new ContractDocumentation();
            while (SkipTriviaLines() && IsDocumentationKey(ReadKey(Current, indent)))
            {
                var (key, value, span) = ReadEntry(indent);
                switch (key)
                {
                    case "summary":
                        documentation.Summary = ReadUniqueValue(documentation.Summary, key, value, indent, span);
                        break;
                    case "description":
                        documentation.Description = ReadUniqueValue(documentation.Description, key, value, indent, span);
                        break;
                    case "externalDocumentation":
                        ReadExternalDocumentation(documentation, value, span);
                        break;
                }
            }

            resumeAt = _lineNumber < source.Lines.Count ? source.Lines[_lineNumber].Start : source.Length;
            return documentation;
        }

        private void ReadExternalDocumentation(ContractDocumentation documentation, string value, TextSpan span)
        {
            if (documentation.ExternalUrl != null) throw new ContractSyntaxException("Duplicate documentation key 'externalDocumentation'.", span);
            if (value.Length > 0) throw new ContractSyntaxException("Expected nested entries for 'externalDocumentation'.", span);
            if (!SkipTriviaLines() || Indent(Current) <= indent) throw new ContractSyntaxException("Expected an external documentation URL.", span);

            var nestedIndent = Indent(Current);
            while (SkipTriviaLines() && Indent(Current) > indent)
            {
                var (key, nestedValue, nestedSpan) = ReadEntry(nestedIndent);
                switch (key)
                {
                    case "description":
                        documentation.ExternalDescription = ReadUniqueValue(documentation.ExternalDescription, key, nestedValue, nestedIndent, nestedSpan);
                        break;
                    case "url":
                        documentation.ExternalUrl = ReadUniqueValue(documentation.ExternalUrl, key, nestedValue, nestedIndent, nestedSpan);
                        break;
                    default:
                        throw new ContractSyntaxException($"Unknown external documentation key '{key}'.", nestedSpan);
                }
            }

            if (string.IsNullOrWhiteSpace(documentation.ExternalUrl)) throw new ContractSyntaxException("Expected an external documentation URL.", span);
        }

        private (string Key, string Value, TextSpan Span) ReadEntry(int expectedIndent)
        {
            var line = source.Lines[_lineNumber++];
            var text = line.ToString();
            var separator = text.IndexOf(':');
            if (Indent(text) != expectedIndent || separator <= expectedIndent)
                throw new ContractSyntaxException("Expected a documentation key followed by ':'.", line.Span);

            var key = text.Substring(expectedIndent, separator - expectedIndent).TrimEnd();
            return (key, text.Substring(separator + 1).Trim(), new TextSpan(line.Start + expectedIndent, key.Length));
        }

        private string ReadUniqueValue(string? previous, string key, string value, int keyIndent, TextSpan span)
        {
            if (previous != null) throw new ContractSyntaxException($"Duplicate documentation key '{key}'.", span);
            var explicitLiteral = value == "|";
            if (!explicitLiteral && value.Length > 0) return value;

            var lines = new List<string>();
            int? contentIndent = null;
            while (_lineNumber < source.Lines.Count)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = Current;
                if (string.IsNullOrWhiteSpace(line))
                {
                    lines.Add(string.Empty);
                    _lineNumber++;
                    continue;
                }

                var lineIndent = Indent(line);
                if (lineIndent <= keyIndent) break;
                if (!explicitLiteral && ReadKey(line, lineIndent) is "summary" or "description" or "externalDocumentation" or "url") break;
                contentIndent ??= lineIndent;
                if (lineIndent < contentIndent) throw new ContractSyntaxException("Inconsistent indentation in multiline documentation.", source.Lines[_lineNumber].Span);
                lines.Add(line.Substring(contentIndent.Value));
                _lineNumber++;
            }

            return string.Join("\n", lines).TrimEnd('\n');
        }

        private bool SkipTriviaLines()
        {
            while (_lineNumber < source.Lines.Count)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = Current;
                if (preserveCSharpDocumentation && line.TrimStart().StartsWith("///", StringComparison.Ordinal)) return true;
                if (!string.IsNullOrWhiteSpace(line) && !IsLineComment(line)) return true;
                _lineNumber++;
            }

            return false;
        }
    }
}
