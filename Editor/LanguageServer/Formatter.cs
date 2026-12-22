using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Text;

namespace CODE.Framework.Services.Dsl.LanguageServer;

internal static class Formatter
{
    public static object[] Format(Language language, JsonNode parameters, CancellationToken token)
    {
        var file = language.File;
        if (file.Definition == null) return [];
        var text = file.Text;
        var options = parameters["options"];
        var indent = Indentation(file, options);
        var selected = parameters["range"];
        var current = (int?)parameters["position"]?["line"];
        var start = current ?? (int?)selected?["start"]?["line"] ?? 0;
        var end = current ?? (int?)selected?["end"]?["line"] ?? text.Lines.Count - 1;
        if ((int?)selected?["start"]?["character"] > 0) start++;
        if ((int?)selected?["end"]?["character"] < text.Lines[end].Span.Length) end--;
        var changes = new List<TextChange>();
        var depth = 0;
        int? documentationIndent = null;
        var multiline = false;
        foreach (var line in text.Lines)
        {
            token.ThrowIfCancellationRequested();
            var original = line.ToString();
            var value = original.Trim();
            if (value.Length == 0) continue;
            var leading = original.Length - original.TrimStart().Length;
            if (documentationIndent != null && leading > documentationIndent) continue;
            documentationIndent = null;
            if (multiline || value.Contains("/*"))
            {
                multiline = !value.Contains("*/");
                continue;
            }

            if (Regex.IsMatch(value, @"^(summary|description|externalDocumentation|url)\s*:"))
            {
                documentationIndent = leading;
                continue;
            }

            if (value.StartsWith('[') || value.Contains("--") || value.Contains("//") || value.Contains(@"\\") || value.Contains('"') || value.Contains('\'')) continue;
            var close = value.StartsWith('}');
            if (close) depth = Math.Max(0, depth - 1);
            if (line.LineNumber >= start && line.LineNumber <= end)
            {
                var prefix = string.Concat(Enumerable.Repeat(indent, depth));
                var formatted = prefix + Normalize(value);
                if (original != formatted) changes.Add(new TextChange(line.Span, formatted));
            }

            if (value.EndsWith('{')) depth++;
        }

        if (changes.Count == 0) return [];
        try
        {
            var after = ContractParser.Parse(text.WithChanges(changes), token);
            var defaults = DataClassDefaults.Find(language.Files.Select(f => f.Definition).OfType<ContractParser.ContractFile>(), language.Root, token);
            if (ContractEmitter.Emit(after, language.Root, defaults) != ContractEmitter.Emit(file.Definition, language.Root, defaults)) return [];
        }
        catch (ContractParser.ContractSyntaxException)
        {
            return [];
        }

        return changes.Select(change => (object)new { range = file.Range(change.Span), newText = change.NewText }).ToArray();
    }

    private static string Indentation(Document file, JsonNode? options)
    {
        var spaces = (bool?)options?["insertSpaces"] ?? true;
        var size = (int?)options?["tabSize"] ?? 4;
        if (File.Exists(file.Project))
        {
            var config = Path.Combine(Path.GetDirectoryName(file.Project)!, ".editorconfig");
            if (File.Exists(config) && !File.GetAttributes(config).HasFlag(FileAttributes.ReparsePoint))
            {
                var apply = false;
                foreach (var raw in File.ReadLines(config))
                {
                    var line = raw.Trim().ToLowerInvariant();
                    if (line.StartsWith('[')) apply = line is "[*]" or "[*.codecontract]" or "[**/*.codecontract]";
                    if (!apply) continue;
                    var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
                    if (parts.Length != 2) continue;
                    if (parts[0] == "indent_style" && parts[1] is "tab" or "space") spaces = parts[1] == "space";
                    if (parts[0] == "indent_size" && int.TryParse(parts[1], out var width)) size = width;
                }
            }
        }

        return spaces ? new string(' ', Math.Clamp(size, 1, 16)) : "\t";
    }

    private static string Normalize(string value)
    {
        if (value.StartsWith("enum ") || value.Contains("=>") || value.Contains("==")) return value;
        var equal = value.IndexOf('=');
        var declaration = equal < 0 ? value : value[..equal].TrimEnd();
        declaration = Regex.Replace(declaration, @"[ \t]+", " ");
        declaration = Regex.Replace(declaration, @" +;", ";");
        if (declaration.EndsWith('{')) declaration = declaration[..^1].TrimEnd() + (declaration.Length == 1 ? "{" : " {");
        return equal < 0 ? declaration : declaration + " = " + value[(equal + 1)..].TrimStart();
    }
}
