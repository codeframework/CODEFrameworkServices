using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using static CODE.Framework.Services.Dsl.ContractParser;

namespace CODE.Framework.Services.Dsl;

[Generator(LanguageNames.CSharp)]
public sealed class ContractGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor InvalidContract = new("CODESVC001", "Invalid service contract", "{0}", "CODE Framework Services", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor CircularDefault = new("CODESVC002", "Recursive data initializer",
        "The implicit initializer of '{0}.{1}' would recursively construct data instances. Set a property in the cycle explicitly to null.",
        "CODE Framework Services", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var contracts = context.AdditionalTextsProvider
            .Where(file => file.Path.EndsWith(".codecontract", StringComparison.OrdinalIgnoreCase))
            .Select(ParseFile)
            .WithTrackingName("ParseContract");

        // Only package builds requesting verification supply this additional file.
        var verification = context.AdditionalTextsProvider
            .Where(static file => file.Path.EndsWith("/VerifyCodeDsl.cs.txt", StringComparison.OrdinalIgnoreCase)
                || file.Path.EndsWith("\\VerifyCodeDsl.cs.txt", StringComparison.OrdinalIgnoreCase))
            .Collect().Select(static (files, _) => !files.IsEmpty);
        context.RegisterSourceOutput(verification.Combine(contracts.Select(static (_, _) => true).Collect()), static (output, input) =>
        {
            if (input.Left && !input.Right.IsEmpty)
                output.AddSource("VerifyCodeDsl.g.cs", "internal static class CODEDSL006_GeneratorDidNotRun_CheckCompilerWarningsAndRestoreDslPackage { }");
        });

        var project = context.AnalyzerConfigOptionsProvider.Select(static (provider, _) =>
        {
            provider.GlobalOptions.TryGetValue("build_property.RootNamespace", out var rootNamespace);
            provider.GlobalOptions.TryGetValue("build_property.ProjectDir", out var projectDirectory);
            provider.GlobalOptions.TryGetValue("build_property.MapCodeContractDiagnostics", out var mapping);
            return (RootNamespace: rootNamespace, Directory: projectDirectory, Map: !string.Equals(mapping, "false", StringComparison.OrdinalIgnoreCase));
        });

        var defaults = contracts.Where(static file => file.Definition != null)
            .Select(static (file, _) => file.Definition!)
            .Collect()
            .Combine(project.Select(static (options, _) => options.RootNamespace))
            .Select(static (input, cancellationToken) => DataClassDefaults.Find(input.Left, input.Right, cancellationToken))
            .WithTrackingName("DataClassDefaults");

        context.RegisterSourceOutput(contracts.Combine(project).Combine(defaults), static (output, input) =>
        {
            var ((file, project), defaults) = input;
            if (file.Error != null)
            {
                output.ReportDiagnostic(file.Error);
                return;
            }

            output.CancellationToken.ThrowIfCancellationRequested();
            if (defaults.HasCircularDefaults)
            {
                var namespaceName = DataClassDefaults.NormalizeNamespace(file.Definition!.DeclaredNamespace ?? project.RootNamespace);
                foreach (var data in file.Definition.DataTypes)
                {
                    var type = DataClassDefaults.Qualify(namespaceName, data.Name);
                    foreach (var member in data.Members)
                    {
                        if (!defaults.IsCircular(type, member.Name)) continue;
                        var location = Location.Create(file.Path, member.NameSpan, file.Source!.Lines.GetLinePositionSpan(member.NameSpan));
                        output.ReportDiagnostic(Diagnostic.Create(CircularDefault, location, data.Name, member.Name));
                    }
                }
            }

            var path = project.Map ? GetSourcePath(file.Path, project.Directory) : null;
            var source = ContractEmitter.Emit(file.Definition!, project.RootNamespace, defaults, file.Source, path);
            output.AddSource(GetHintName(file.Path, project.Directory), SourceText.From(source, Encoding.UTF8));
        });
    }

    private static (string Path, SourceText? Source, ContractFile? Definition, Diagnostic? Error) ParseFile(AdditionalText file, CancellationToken cancellationToken)
    {
        var source = file.GetText(cancellationToken);
        if (source == null)
            return (file.Path, null, null, Diagnostic.Create(InvalidContract, Location.None, $"Could not read '{file.Path}'."));

        try
        {
            return (file.Path, source, Parse(source, cancellationToken), null);
        }
        catch (ContractSyntaxException exception)
        {
            var location = Location.Create(file.Path, exception.Span, source.Lines.GetLinePositionSpan(exception.Span));
            return (file.Path, null, null, Diagnostic.Create(InvalidContract, location, exception.Message));
        }
    }

    private static string? GetSourcePath(string path, string? directory)
    {
        if (string.IsNullOrEmpty(directory) || path.IndexOfAny(['"', '\r', '\n', '\u0085', '\u2028', '\u2029']) >= 0) return null;
        // Roslyn resolves a relative #line path against the generated syntax tree under obj.
        return System.IO.Path.IsPathRooted(path) ? path : null;
    }

    private static string GetHintName(string path, string? projectDirectory)
    {
        var relativePath = path.Replace('\\', '/');
        if (!string.IsNullOrEmpty(projectDirectory))
        {
            var prefix = projectDirectory!.Replace('\\', '/').TrimEnd('/') + "/";
            if (relativePath.StartsWith(prefix, StringComparison.Ordinal)) relativePath = relativePath.Substring(prefix.Length);
        }

        using var sha256 = SHA256.Create();
        var id = BitConverter.ToString(sha256.ComputeHash(Encoding.UTF8.GetBytes(relativePath))).Replace("-", string.Empty);
        return $"Contract.{id}.g.cs";
    }
}
