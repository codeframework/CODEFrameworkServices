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

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var contracts = context.AdditionalTextsProvider
            .Where(file => file.Path.EndsWith(".codecontract", StringComparison.OrdinalIgnoreCase))
            .Select(ParseFile)
            .WithTrackingName("ParseContract");
        var project = context.AnalyzerConfigOptionsProvider.Select(static (provider, _) =>
        {
            provider.GlobalOptions.TryGetValue("build_property.RootNamespace", out var rootNamespace);
            provider.GlobalOptions.TryGetValue("build_property.ProjectDir", out var projectDirectory);
            return (RootNamespace: rootNamespace, Directory: projectDirectory);
        });

        context.RegisterSourceOutput(contracts.Combine(project), static (output, input) =>
        {
            var (file, project) = input;
            if (file.Error != null)
            {
                output.ReportDiagnostic(file.Error);
                return;
            }

            output.CancellationToken.ThrowIfCancellationRequested();
            var source = ContractEmitter.Emit(file.Contract!, project.RootNamespace);
            output.AddSource(GetHintName(file.Path, project.Directory), SourceText.From(source, Encoding.UTF8));
        });
    }

    private static (string Path, ContractDefinition? Contract, Diagnostic? Error) ParseFile(AdditionalText file, CancellationToken cancellationToken)
    {
        var source = file.GetText(cancellationToken);
        if (source == null)
            return (file.Path, null, Diagnostic.Create(InvalidContract, Location.None, $"Could not read '{file.Path}'."));

        try
        {
            return (file.Path, Parse(source, cancellationToken), null);
        }
        catch (ContractSyntaxException exception)
        {
            var location = Location.Create(file.Path, exception.Span, source.Lines.GetLinePositionSpan(exception.Span));
            return (file.Path, null, Diagnostic.Create(InvalidContract, location, exception.Message));
        }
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
