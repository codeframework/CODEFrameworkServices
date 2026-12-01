using System.Reflection;
using System.Runtime.Serialization;
using System.ServiceModel;
using System.Xml.Linq;
using CODE.Framework.Services.Contracts;
using CODE.Framework.Services.Dsl;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace CODE.Framework.Services.Tests;

public class ContractGeneratorTests
{
    private const string SurveyNamespace = "EPS.Thessaly.SurveyService.Contract";

    private const string SurveyContract = """
        contract ISurveyService
        {
            description: Checks service availability and returns the running build version.
            [Get]
            sync PingResponse Ping(PingRequest);

            description: Lists survey templates that match the supplied search and lifecycle criteria.
            [Post]
            GetSurveyTemplatesResponse GetSurveyTemplates(GetSurveyTemplatesRequest);
        }
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GeneratesTheSurveyContractWithTheExpectedSignaturesAndMetadata(bool explicitNamespace)
    {
        var text = explicitNamespace ? $"namespace {SurveyNamespace}\n\n{SurveyContract}" : SurveyContract;
        var input = new ContractText("Survey.codecontract", text);
        var compilation = CreateCompilation($$"""
            global using CODE.Framework.Services.Contracts;
            namespace {{SurveyNamespace}};
            public class GetSurveyTemplatesRequest { }
            public class GetSurveyTemplatesResponse { }
            """);
        var driver = CreateDriver(input, explicitNamespace ? "Other.Project.Root" : SurveyNamespace);

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var assemblyStream = new MemoryStream();
        using var documentationStream = new MemoryStream();
        var result = generated.Emit(assemblyStream, xmlDocumentationStream: documentationStream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(assemblyStream.ToArray());
        var contract = assembly.GetType($"{SurveyNamespace}.ISurveyService", throwOnError: true);
        Assert.True(contract.IsPublic && contract.IsInterface);
        Assert.NotNull(contract.GetCustomAttribute<ServiceContractAttribute>());

        var ping = contract.GetMethod("Ping");
        Assert.Equal(typeof(PingResponse), ping.ReturnType);
        var pingRequest = Assert.Single(ping.GetParameters());
        Assert.Equal(typeof(PingRequest), pingRequest.ParameterType);
        Assert.Equal("request", pingRequest.Name);
        Assert.NotNull(ping.GetCustomAttribute<OperationContractAttribute>());
        Assert.Equal(RestMethods.Get, ping.GetCustomAttribute<RestAttribute>().Method);

        var getTemplates = contract.GetMethod("GetSurveyTemplates");
        Assert.Equal(typeof(Task<>), getTemplates.ReturnType.GetGenericTypeDefinition());
        Assert.Equal(assembly.GetType($"{SurveyNamespace}.GetSurveyTemplatesResponse"), Assert.Single(getTemplates.ReturnType.GenericTypeArguments));
        Assert.Equal(assembly.GetType($"{SurveyNamespace}.GetSurveyTemplatesRequest"), Assert.Single(getTemplates.GetParameters()).ParameterType);
        Assert.NotNull(getTemplates.GetCustomAttribute<OperationContractAttribute>());
        Assert.Equal(RestMethods.Post, getTemplates.GetCustomAttribute<RestAttribute>().Method);

        const string description = "Checks service availability and returns the running build version.";
        Assert.Equal(description, ping.GetCustomAttribute<DescriptionAttribute>().Description);
        documentationStream.Position = 0;
        var xml = XDocument.Load(documentationStream);
        var documentedPing = Assert.Single(xml.Descendants("member"), member => member.Attribute("name").Value.Contains(".Ping("));
        Assert.Equal(description, documentedPing.Element("description").Value);
    }

    [Fact]
    public void GeneratesEveryRestMethodFromCaseInsensitiveShortcutsAndPrefixes()
    {
        var methods = Enum.GetValues<RestMethods>();
        var operations = methods.SelectMany(method => new[] { method.ToString().ToLowerInvariant(), method.ToString().ToUpperInvariant() }
            .Select((spelling, index) => $"[{spelling}] PingResponse {method}{index}(PingRequest);"));
        var inferredOperations = methods.Select(method => $"PingResponse {method.ToString().ToLowerInvariant()}Items(PingRequest);");
        var input = new ContractText("Methods.codecontract", $"contract IRestMethods\n{{\n{string.Join("\n", operations.Concat(inferredOperations))}\n}}");
        var compilation = CreateCompilation("global using CODE.Framework.Services.Contracts;");
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics);

        Assert.Empty(diagnostics);
        using var assemblyStream = new MemoryStream();
        var result = generated.Emit(assemblyStream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var contract = Assembly.Load(assemblyStream.ToArray()).GetType($"{SurveyNamespace}.IRestMethods", throwOnError: true);
        Assert.Equal(methods.Length * 3, contract.GetMethods().Length);
        foreach (var method in methods)
        {
            Assert.Equal(method, contract.GetMethod($"{method}0").GetCustomAttribute<RestAttribute>().Method);
            Assert.Equal(method, contract.GetMethod($"{method}1").GetCustomAttribute<RestAttribute>().Method);
            Assert.Equal(method, contract.GetMethod($"{method.ToString().ToLowerInvariant()}Items").GetCustomAttribute<RestAttribute>().Method);
        }
    }

    [Theory]
    [InlineData("Ping;", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("Ping();", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("PingResponse Ping(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("[post] Ping();", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("[get] Ping();", "PingResponse", "PingRequest", true, RestMethods.Get, null)]
    [InlineData("async Ping();", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("sync Ping();", "PingResponse", "PingRequest", false, RestMethods.Post, null)]
    [InlineData("[get] >Ping();", "PingResponse", "PingRequest", false, RestMethods.Get, null)]
    [InlineData("[get] >Ping; -- Synchronous health check.", "PingResponse", "PingRequest", false, RestMethods.Get, null)]
    [InlineData("> OtherResponse Ping(OtherRequest);", "OtherResponse", "OtherRequest", false, RestMethods.Post, null)]
    [InlineData("OtherResponse Ping();", "OtherResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("OtherResponse Ping;", "OtherResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("Ping(OtherRequest);", "PingResponse", "OtherRequest", true, RestMethods.Post, null)]
    [InlineData("[Summary(\"Health check\")] Ping();", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("[Rest(Name = \"health\")] Ping();", "PingResponse", "PingRequest", true, RestMethods.Post, "health")]
    [InlineData("[Rest(Method = RestMethods.Put, Name = \"health\")] Ping();", "PingResponse", "PingRequest", true, RestMethods.Put, "health")]
    [InlineData("PingResponse GetCustomers(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Get, null)]
    [InlineData("PingResponse PutCustomer(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Put, null)]
    [InlineData("PingResponse @getCustomers(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Get, null)]
    [InlineData("[Post] PingResponse GetCustomers(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("[Rest(Name = \"customers\")] PingResponse GetCustomers(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Post, "customers")]
    [InlineData("[Rest(Method = RestMethods.Patch)] PingResponse PutCustomer(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Patch, null)]
    public void InfersOmittedOperationTypesAndSelectsTheRestMethod(string declaration, string responseType, string requestType, bool isAsync, RestMethods restMethod, string restName)
    {
        var input = new ContractText("Shortcuts.codecontract", $"contract IHealthService\n{{\n    {declaration}\n}}");
        var compilation = CreateCompilation($$"""
            namespace {{SurveyNamespace}};
            public class OtherRequest { }
            public class OtherResponse { }
            """);
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics);

        Assert.Empty(diagnostics);
        using var assemblyStream = new MemoryStream();
        var result = generated.Emit(assemblyStream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var contract = Assembly.Load(assemblyStream.ToArray()).GetType($"{SurveyNamespace}.IHealthService", throwOnError: true);
        var operation = Assert.Single(contract.GetMethods());
        var request = Assert.Single(operation.GetParameters());
        Assert.Equal("request", request.Name);
        Assert.Equal(requestType, request.ParameterType.Name);
        if (isAsync) Assert.Equal(typeof(Task<>), operation.ReturnType.GetGenericTypeDefinition());
        Assert.Equal(responseType, isAsync ? Assert.Single(operation.ReturnType.GenericTypeArguments).Name : operation.ReturnType.Name);
        var rest = operation.GetCustomAttribute<RestAttribute>();
        Assert.Equal(restMethod, rest.Method);
        Assert.Equal(restName, rest.Name);
    }

    [Theory]
    [InlineData("[Get] Response Ping(Request, OtherRequest);", ",")]
    [InlineData("[Get] Health.Ping();", "Health.Ping")]
    [InlineData("[Get] Health.Ping;", "Health.Ping")]
    [InlineData("[Get] sync >Ping();", ">")]
    [InlineData("[Get] >async Ping();", "async")]
    [InlineData("[1] Response Ping(Request);", "[1]")]
    [InlineData("[Get] Response Ping(Request)", "}")]
    public void ReportsInvalidSyntaxInTheContractFile(string operation, string offendingToken)
    {
        var input = new ContractText("Invalid.codecontract", $"contract Invalid\n{{\n    {operation}\n}}");
        var result = CreateDriver(input, SurveyNamespace).RunGenerators(CreateCompilation()).GetRunResult();

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CODESVC001", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(input.Path, diagnostic.Location.GetLineSpan().Path);
        Assert.Equal(offendingToken, input.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.Empty(result.GeneratedTrees);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void GeneratesPlainDocumentationAttributesAndPreservesExplicitAttributes(bool withComments, bool braced, bool explicitLiteral)
    {
        const string source = """
            namespace EPS.Thessaly.SurveyService.Contract

            --- CONTRACT METADATA
            summary: Review **survey** templates.
            description: |
              Uses `Id` & template names.

              Note: See the [compatibility guide](https://example.com/compatibility).
            externalDocumentation:
              description: |
                Read the **guide**.
              url: https://example.com/docs?a=1&b=2
            // Keep the standard framework attributes on the contract.
            [ServiceContract(Name = "Survey"), StandardExceptionHandling]
            contract ISurveyMetadata
            {
                -----------
                description: |
                  Checks for `success`.

                  - First condition
                  - Second condition
                [OperationContract, Rest(Method = RestMethods.Get,
                    -- The health operation uses the root route.
                    Name = "health", Route = "")]
                [AiTool(Description = "Keep **this** markup.")]
                [global::System.ObsoleteAttribute("Use a health check.")]
                PingResponse Ping(PingRequest);
            }
            """;
        var lines = source.Split('\n').Where(line => braced || line is not ("{" or "}"));
        if (!withComments) lines = lines.Where(line => !line.TrimStart().StartsWith("--") && !line.TrimStart().StartsWith("//"));
        var text = string.Join("\n", lines);
        if (!explicitLiteral) text = text.Replace("description: |", "description:");
        var input = new ContractText("Metadata.codecontract", text);
        var driver = CreateDriver(input, "Other.Project.Root");
        driver.RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);

        Assert.Empty(diagnostics);
        using var assemblyStream = new MemoryStream();
        using var documentationStream = new MemoryStream();
        var result = generated.Emit(assemblyStream, xmlDocumentationStream: documentationStream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var contract = Assembly.Load(assemblyStream.ToArray()).GetType($"{SurveyNamespace}.ISurveyMetadata", throwOnError: true);
        Assert.Equal("Survey", contract.GetCustomAttribute<ServiceContractAttribute>().Name);
        Assert.NotNull(contract.GetCustomAttribute<StandardExceptionHandlingAttribute>());
        Assert.Equal("Review survey templates.", contract.GetCustomAttribute<SummaryAttribute>().Summary);
        var description = contract.GetCustomAttribute<DescriptionAttribute>().Description;
        Assert.Contains("Uses Id & template names.", description);
        Assert.Contains("Note: See the compatibility guide.", description);
        var external = contract.GetCustomAttribute<ExternalDocumentationAttribute>();
        Assert.Equal("Read the guide.", external.Description);
        Assert.Equal("https://example.com/docs?a=1&b=2", external.Url);

        var ping = contract.GetMethod("Ping");
        var rest = ping.GetCustomAttribute<RestAttribute>();
        Assert.Equal(RestMethods.Get, rest.Method);
        Assert.Equal("health", rest.Name);
        Assert.Equal("", rest.Route);
        Assert.Equal("Keep **this** markup.", ping.GetCustomAttribute<AiToolAttribute>().Description);
        Assert.Equal("Use a health check.", ping.GetCustomAttribute<ObsoleteAttribute>().Message);
        Assert.Contains("Checks for success.", ping.GetCustomAttribute<DescriptionAttribute>().Description);

        documentationStream.Position = 0;
        var xml = XDocument.Load(documentationStream, LoadOptions.PreserveWhitespace);
        Assert.Equal(external.Url, Assert.Single(xml.Descendants("seealso")).Attribute("href").Value);
        var documentedPing = Assert.Single(xml.Descendants("member"), member => member.Attribute("name").Value.Contains(".Ping("));
        var markdown = documentedPing.Element("description").Value;
        Assert.Contains("Checks for `success`.", markdown);
        Assert.Matches(@"(?m)^\s*- First condition\s*\n\s*- Second condition", markdown);
    }

    [Theory]
    [InlineData("---\nunknown: Syncs entries.\n---\ncontract IInvalid { }", "unknown")]
    [InlineData("contract IInvalid\n{\n    ---\n    description: Text\n    ---\n    [Get] Response Ping(Request, OtherRequest);\n}", ",")]
    [InlineData("contract IInvalid\n{\n    description: Text\n    [Get] Response Ping(Request, OtherRequest);\n}", ",")]
    [InlineData("contract IInvalid\n{\n    description:\n      Text\n    [Get] Response Ping(Request, OtherRequest);\n}", ",")]
    public void MapsDocumentationAndFollowingSyntaxErrorsBackToTheDsl(string text, string offendingToken)
    {
        var input = new ContractText("InvalidDocumentation.codecontract", text);
        var result = CreateDriver(input, SurveyNamespace).RunGenerators(CreateCompilation()).GetRunResult();

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CODESVC001", diagnostic.Id);
        Assert.Equal(input.Path, diagnostic.Location.GetLineSpan().Path);
        Assert.Equal(offendingToken, input.GetText().ToString(diagnostic.Location.SourceSpan));
    }

    [Fact]
    public void IgnoresCommentsOutsideDocumentationAndAttributeStrings()
    {
        var input = new ContractText("Comments.codecontract", """
            -- Header
            contract ICommentService -- The contract is unbraced.
            // Internal comment about the operation.
            [Get]
              ------ Nothing to close.
            >Ping(); -- synchronous!

            description: Checks service availability and returns the --running-- build version.
            \\ This line is separate from the description.
            PingResponse CheckInline(PingRequest);

            description:
              First line.
              -- Documentation with dashes.
              // Documentation with slashes.
              \\ Documentation with backslashes.
              Second line.
            [Rest(Method = RestMethods.Get, -- This comment contains a closing bracket ].
              \\ The route options continue below.
              Name = "health")]
            [AiTool(Description = @"https://example.com/a--b\\c")]
            PingResponse Check(PingRequest);\\Backslashes can immediately follow code.

            description: |
              Use this separator in Markdown.
              ---
            PingResponse CheckMarkdown(PingRequest);
            -- Trailing comment at end of file.
            """);
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);

        Assert.Empty(diagnostics);
        using var assemblyStream = new MemoryStream();
        using var documentationStream = new MemoryStream();
        var result = generated.Emit(assemblyStream, xmlDocumentationStream: documentationStream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var contract = Assembly.Load(assemblyStream.ToArray()).GetType($"{SurveyNamespace}.ICommentService", throwOnError: true);
        Assert.Null(contract.GetCustomAttribute<DescriptionAttribute>());
        var ping = contract.GetMethod("Ping");
        Assert.Null(ping.GetCustomAttribute<DescriptionAttribute>());
        Assert.Equal(typeof(PingResponse), ping.ReturnType);
        Assert.Equal(RestMethods.Get, ping.GetCustomAttribute<RestAttribute>().Method);
        var inline = contract.GetMethod("CheckInline").GetCustomAttribute<DescriptionAttribute>().Description;
        Assert.Equal("Checks service availability and returns the --running-- build version.", inline);

        var check = contract.GetMethod("Check");
        Assert.Equal("health", check.GetCustomAttribute<RestAttribute>().Name);
        Assert.Equal(@"https://example.com/a--b\\c", check.GetCustomAttribute<AiToolAttribute>().Description);

        documentationStream.Position = 0;
        var xml = XDocument.Load(documentationStream);
        var documentedCheck = Assert.Single(xml.Descendants("member"), member => member.Attribute("name").Value.Contains(".Check("));
        var description = documentedCheck.Element("description").Value;
        Assert.Contains("-- Documentation with dashes.", description);
        Assert.Contains("// Documentation with slashes.", description);
        Assert.Contains(@"\\ Documentation with backslashes.", description);
        Assert.Contains("Second line.", description);
        var markdown = Assert.Single(xml.Descendants("member"), member => member.Attribute("name").Value.Contains(".CheckMarkdown("));
        Assert.Contains("---", markdown.Element("description").Value);
    }

    [Theory]
    [InlineData("contract IInvalid\n{\n    Ping();", "Expected '}' to close the contract.")]
    [InlineData("contract IInvalid\n    Ping();\n}", "Expected the end of the file.")]
    public void RejectsUnpairedContractBraces(string text, string message)
    {
        var input = new ContractText("InvalidBraces.codecontract", text);
        var result = CreateDriver(input, SurveyNamespace).RunGenerators(CreateCompilation()).GetRunResult();

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CODESVC001", diagnostic.Id);
        Assert.Equal(message, diagnostic.GetMessage());
    }

    [Fact]
    public void GeneratesDataClassesWithDefaultsDocumentationAndSerializationMetadata()
    {
        var input = new ContractText("Survey.codecontract", """
            namespace Sample.Generated
            contract ISurveyService { GetSurveyTemplates; }

            description: Filters the authoring list.
            data GetSurveyTemplatesRequest
            {
                description: The number of matches to skip.
                int Offset = 0;
                int PageSize = 50;
                [DataMember(IsRequired = false, Name = "searchText")]
                string Search = ""; -- Older callers can omit this member.
                string? Status = null;
                global::System.Collections.Generic.List<string> Tags = new() { "--any--", "//literal" };
            }

            [DataContract(Name = "templates")]
            data GetSurveyTemplatesResponse : BaseServiceResponse { }
            """);
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var assemblyStream = new MemoryStream();
        using var documentationStream = new MemoryStream();
        var result = generated.Emit(assemblyStream, xmlDocumentationStream: documentationStream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(assemblyStream.ToArray());
        var operation = assembly.GetType("Sample.Generated.ISurveyService").GetMethod("GetSurveyTemplates");
        var request = Assert.Single(operation.GetParameters()).ParameterType;
        var response = Assert.Single(operation.ReturnType.GetGenericArguments());
        Assert.True(request.IsPublic && request.IsClass);
        Assert.NotNull(request.GetCustomAttribute<DataContractAttribute>());
        Assert.Equal("Filters the authoring list.", request.GetCustomAttribute<DescriptionAttribute>().Description);
        Assert.Equal(typeof(BaseServiceResponse), response.BaseType);
        Assert.Equal("templates", response.GetCustomAttribute<DataContractAttribute>().Name);

        var instance = Activator.CreateInstance(request);
        var pageSize = request.GetProperty("PageSize");
        Assert.Equal(50, pageSize.GetValue(instance));
        Assert.True(pageSize.GetCustomAttribute<DataMemberAttribute>().IsRequired);
        var search = request.GetProperty("Search");
        Assert.Equal(string.Empty, search.GetValue(instance));
        var searchMetadata = search.GetCustomAttribute<DataMemberAttribute>();
        Assert.False(searchMetadata.IsRequired);
        Assert.Equal("searchText", searchMetadata.Name);
        Assert.Null(request.GetProperty("Status").GetValue(instance));
        Assert.Equal(new[] { "--any--", "//literal" }, (List<string>)request.GetProperty("Tags").GetValue(instance));

        var serializer = new DataContractSerializer(request);
        using var messageStream = new MemoryStream();
        serializer.WriteObject(messageStream, instance);
        messageStream.Position = 0;
        var message = XElement.Load(messageStream);
        var wireNamespace = message.Name.Namespace;
        message.Element(wireNamespace + "searchText").Remove();
        using var olderMessage = message.CreateReader();
        Assert.Equal(50, pageSize.GetValue(serializer.ReadObject(olderMessage)));
        message.Element(wireNamespace + "PageSize").Remove();
        using var incompleteMessage = message.CreateReader();
        Assert.Throws<SerializationException>(() => serializer.ReadObject(incompleteMessage));

        documentationStream.Position = 0;
        var xml = XDocument.Load(documentationStream);
        var offset = Assert.Single(xml.Descendants("member"), member => member.Attribute("name").Value.EndsWith(".Offset", StringComparison.Ordinal));
        Assert.Equal("The number of matches to skip.", offset.Element("description").Value);
    }

    [Fact]
    public void GeneratesStandaloneDataInTheProjectNamespace()
    {
        var input = new ContractText("Requests.codecontract", "data PingRequest { int Sequence; }\ndata OtherRequest { }");
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);

        Assert.Empty(diagnostics);
        Assert.Empty(generated.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var request = generated.GetTypeByMetadataName($"{SurveyNamespace}.PingRequest");
        Assert.Equal(SpecialType.System_Int32, Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(request.GetMembers("Sequence"))).Type.SpecialType);
        Assert.NotNull(generated.GetTypeByMetadataName($"{SurveyNamespace}.OtherRequest"));
    }

    [Theory]
    [InlineData("data Request { int Value = ; }", ";")]
    [InlineData("data Request { int Value = 1 }", "}")]
    [InlineData("data Request { string Value }", "}")]
    public void ReportsInvalidDataMembersAtTheDslLocation(string source, string invalidToken)
    {
        var input = new ContractText("InvalidData.codecontract", source);
        var result = CreateDriver(input, SurveyNamespace).RunGenerators(CreateCompilation()).GetRunResult();

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CODESVC001", diagnostic.Id);
        Assert.Equal(input.Path, diagnostic.Location.GetLineSpan().Path);
        Assert.Equal(invalidToken, input.GetText().ToString(diagnostic.Location.SourceSpan));
    }

    [Fact]
    public void ReusesParsingWhenOnlyCSharpChanges()
    {
        var input = new ContractText("Survey.codecontract", SurveyContract);
        var driver = CreateDriver(input, SurveyNamespace).RunGenerators(CreateCompilation());

        var updated = driver.RunGenerators(CreateCompilation("internal class Unrelated { }")).GetRunResult();
        var parseStep = Assert.Single(Assert.Single(updated.Results).TrackedSteps["ParseContract"]);

        Assert.Equal(IncrementalStepRunReason.Cached, Assert.Single(parseStep.Outputs).Reason);
    }

    private static GeneratorDriver CreateDriver(ContractText input, string rootNamespace) =>
        CSharpGeneratorDriver.Create(
            generators: [new ContractGenerator().AsSourceGenerator()],
            additionalTexts: [input],
            optionsProvider: new ProjectOptionsProvider(rootNamespace),
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    private static CSharpCompilation CreateCompilation(string source = "")
    {
        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        MetadataReference[] references =
        [
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDirectory, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDirectory, "netstandard.dll")),
            MetadataReference.CreateFromFile(typeof(DataContractAttribute).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(RestAttribute).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(ServiceContractAttribute).Assembly.Location)
        ];
        return CSharpCompilation.Create("SurveyContract", [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private sealed class ContractText(string path, string text) : AdditionalText
    {
        private readonly SourceText _text = SourceText.From(text);

        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }

    private sealed class ProjectOptionsProvider(string rootNamespace) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new ProjectOptions(rootNamespace);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
    }

    private sealed class ProjectOptions(string rootNamespace) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value)
        {
            value = key == "build_property.RootNamespace" ? rootNamespace : null;
            return value != null;
        }
    }
}
