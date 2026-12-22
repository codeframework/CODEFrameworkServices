using System.Data.SqlTypes;
using System.Reflection;
using System.Runtime.Serialization;
using System.ServiceModel;
using System.Text.Json;
using System.Xml.Linq;
using CODE.Framework.Services.Contracts;
using CODE.Framework.Services.Dsl;
using CODE.Framework.Services.Server.AspNetCore;
using CODE.Framework.Services.Server.AspNetCore.Configuration;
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
            get sync PingResponse Ping(PingRequest);

            description: Lists survey templates that match the supplied search and lifecycle criteria.
            post GetSurveyTemplatesResponse GetSurveyTemplates(GetSurveyTemplatesRequest);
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
    public void PublishesVersionedMembersAsOptionalWithXmlAndOpenApiDocumentation()
    {
        var input = new ContractText("SurveyVersion.codecontract", """
            contract ISurveyVersions
            {
                { v2.0.0 SurveyDetails Details } GetSurvey(GetSurveyRequest);
                { v1.0.1 Name } GetRevision({ named v1.0.1 id RevisionId });
            }

            data GetSurveyRequest
            {
                inline id SurveyId;
                description: Selects the survey revision.
                v1.0.1 named id VersionId;
            }

            data SurveyDetails { Name; }
            """);
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var assemblyStream = new MemoryStream();
        using var documentationStream = new MemoryStream();
        var result = generated.Emit(assemblyStream, xmlDocumentationStream: documentationStream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(assemblyStream.ToArray());
        var contract = assembly.GetType(SurveyNamespace + ".ISurveyVersions", throwOnError: true);
        var method = contract.GetMethod("GetSurvey");
        var request = Assert.Single(method.GetParameters()).ParameterType;
        var response = Assert.Single(method.ReturnType.GetGenericArguments());
        var version = request.GetProperty("VersionId");
        Assert.Equal(typeof(Guid), version.PropertyType);
        Assert.Equal(Guid.Empty, version.GetValue(Activator.CreateInstance(request)));
        Assert.Equal("1.0.1", version.GetCustomAttribute<AddedInVersionAttribute>().Version);
        Assert.False(version.GetCustomAttribute<DataMemberAttribute>().IsRequired);
        Assert.True(request.GetProperty("SurveyId").GetCustomAttribute<DataMemberAttribute>().IsRequired);
        Assert.Equal("Selects the survey revision.", version.GetCustomAttribute<DescriptionAttribute>().Description);

        var revision = contract.GetMethod("GetRevision");
        var revisionId = Assert.Single(revision.GetParameters()).ParameterType.GetProperty("RevisionId");
        var revisionName = Assert.Single(revision.ReturnType.GetGenericArguments()).GetProperty("Name");
        Assert.False(revisionId.GetCustomAttribute<DataMemberAttribute>().IsRequired);
        Assert.False(revisionName.GetCustomAttribute<DataMemberAttribute>().IsRequired);
        Assert.Equal("1.0.1", revisionId.GetCustomAttribute<AddedInVersionAttribute>().Version);
        Assert.Equal("1.0.1", revisionName.GetCustomAttribute<AddedInVersionAttribute>().Version);

        documentationStream.Position = 0;
        var xml = XDocument.Load(documentationStream);
        var documentedVersion = Assert.Single(xml.Descendants("member"), member => member.Attribute("name").Value.EndsWith(".GetSurveyRequest.VersionId", StringComparison.Ordinal));
        Assert.Contains("Added in v1.0.1.", documentedVersion.Element("summary").Value);
        Assert.Contains("Selects the survey revision.", documentedVersion.Element("summary").Value);
        Assert.Equal("Selects the survey revision.", documentedVersion.Element("description").Value);

        var path = new OpenApiPathInfo("/surveys", "get", method: method) { ReturnType = response };
        OpenApiHelper.ExtractOpenApiParameters(method, path, [], isGet: true);

        var api = new OpenApiInformation();
        api.Paths["get::/surveys"] = path;
        OpenApiHelper.AddTypeToComponents(api, request, false, string.Empty, [], JsonFormatModes.CamelCase);
        OpenApiHelper.AddTypeToComponents(api, response, false, string.Empty, [], JsonFormatModes.CamelCase);
        var json = JsonSerializer.SerializeToElement(api, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var parameters = json.GetProperty("paths").GetProperty("/surveys/{SurveyId}").GetProperty("get").GetProperty("parameters");
        var parameter = Assert.Single(parameters.EnumerateArray(), item => item.GetProperty("in").GetString() == "query");
        Assert.False(parameter.GetProperty("required").GetBoolean());
        Assert.Equal("Selects the survey revision.\n\nAdded in v1.0.1.", parameter.GetProperty("description").GetString());

        var schemas = json.GetProperty("components").GetProperty("schemas");
        var versionSchema = schemas.GetProperty(request.FullName).GetProperty("properties").GetProperty("versionId");
        Assert.Equal("Selects the survey revision.\n\nAdded in v1.0.1.", versionSchema.GetProperty("description").GetString());
        var detailsSchema = schemas.GetProperty(response.FullName).GetProperty("properties").GetProperty("details");
        Assert.Equal("Added in v2.0.0.", detailsSchema.GetProperty("description").GetString());
        var reference = Assert.Single(detailsSchema.GetProperty("allOf").EnumerateArray());
        Assert.Equal("#/components/schemas/" + SurveyNamespace + ".SurveyDetails", reference.GetProperty("$ref").GetString());
    }

    [Theory]
    [InlineData("v1.0 id VersionId;", "vMAJOR.MINOR.PATCH")]
    [InlineData("v1.0.1.2 id VersionId;", "vMAJOR.MINOR.PATCH")]
    [InlineData("v1.0.1id VersionId;", "vMAJOR.MINOR.PATCH")]
    [InlineData("v1.0.1 required id VersionId;", "only one requiredness modifier")]
    [InlineData("optional v1.0.1 id VersionId;", "only one requiredness modifier")]
    [InlineData("v1.0.1 v2.0.0 id VersionId;", "only one requiredness modifier")]
    [InlineData("inline v1.0.1 id VersionId;", "Inline URL parameters cannot be optional")]
    [InlineData("v1.0.1 inline id VersionId;", "Inline URL parameters cannot be optional")]
    [InlineData("[DataMember(IsRequired = true)] v1.0.1 id VersionId;", "explicit DataMember")]
    [InlineData("[RestUrlParameter(Mode = UrlParameterMode.Inline)] v1.0.1 id VersionId;", "Inline URL parameters cannot be optional")]
    [InlineData("[AddedInVersion(\"2.0.0\")] v1.0.1 id VersionId;", "explicit AddedInVersion")]
    public void RejectsInvalidVersionModifiers(string member, string expectedMessage)
    {
        var input = new ContractText("BadVersion.codecontract", $"data Message {{ {member} }}");
        var result = CreateDriver(input, SurveyNamespace).RunGenerators(CreateCompilation()).GetRunResult();

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CODESVC001", diagnostic.Id);
        Assert.Contains(expectedMessage, diagnostic.GetMessage());
    }

    [Fact]
    public void GeneratesEveryRestMethodFromCaseInsensitiveKeywordsAndPrefixes()
    {
        var methods = Enum.GetValues<RestMethods>();
        var operations = methods.SelectMany(method => new[] { method.ToString().ToLowerInvariant(), method.ToString().ToUpperInvariant() }
            .Select((spelling, index) => $"{spelling} PingResponse {method}{index}(PingRequest);"));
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
            var lowerShortcut = contract.GetMethod($"{method}0").GetCustomAttribute<RestAttribute>();
            var upperShortcut = contract.GetMethod($"{method}1").GetCustomAttribute<RestAttribute>();
            var inferred = contract.GetMethod($"{method.ToString().ToLowerInvariant()}Items").GetCustomAttribute<RestAttribute>();
            Assert.Equal((method, "0"), (lowerShortcut.Method, lowerShortcut.Name));
            Assert.Equal((method, "1"), (upperShortcut.Method, upperShortcut.Name));
            Assert.Equal((method, "Items"), (inferred.Method, inferred.Name));
        }
    }

    [Theory]
    [InlineData("Ping;", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("Ping();", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("PingResponse Ping(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("post Ping();", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("gEt Ping();", "PingResponse", "PingRequest", true, RestMethods.Get, null)]
    [InlineData("async Ping();", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("sync Ping();", "PingResponse", "PingRequest", false, RestMethods.Post, null)]
    [InlineData("GET >Ping();", "PingResponse", "PingRequest", false, RestMethods.Get, null)]
    [InlineData("sync GeT Ping; -- Synchronous health check.", "PingResponse", "PingRequest", false, RestMethods.Get, null)]
    [InlineData("> OtherResponse Ping(OtherRequest);", "OtherResponse", "OtherRequest", false, RestMethods.Post, null)]
    [InlineData("OtherResponse Ping();", "OtherResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("OtherResponse Ping;", "OtherResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("Ping(OtherRequest);", "PingResponse", "OtherRequest", true, RestMethods.Post, null)]
    [InlineData("[Summary(\"Health check\")] Ping();", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("[Rest(Name = \"health\")] Ping();", "PingResponse", "PingRequest", true, RestMethods.Post, "health")]
    [InlineData("[Rest(Method = RestMethods.Put, Name = \"health\")] Ping();", "PingResponse", "PingRequest", true, RestMethods.Put, "health")]
    [InlineData("PingResponse Get(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Get, null)]
    [InlineData("PingResponse GetCustomers(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Get, "Customers")]
    [InlineData("PingResponse PutCustomer(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Put, "Customer")]
    [InlineData("PingResponse SaveCustomer(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.PostOrPut, "Customer")]
    [InlineData("PingResponse sAvECustomer(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.PostOrPut, "Customer")]
    [InlineData("PingResponse Save(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.PostOrPut, null)]
    [InlineData("PingResponse TrySaveCustomer(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("post PingResponse SaveCustomer(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Post, "Customer")]
    [InlineData("[Rest(Method = RestMethods.Patch)] PingResponse SaveCustomer(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Patch, "Customer")]
    [InlineData("[Rest(Name = \"CustomerProfile\")] PingResponse SaveCustomer(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.PostOrPut, "CustomerProfile")]
    [InlineData("PingResponse @getCustomers(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Get, "Customers")]
    [InlineData("post PingResponse GetCustomers(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Post, "Customers")]
    [InlineData("[Rest(Name = \"ListAllCustomers\")] PingResponse GetCustomers(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Get, "ListAllCustomers")]
    [InlineData("[Rest(Name = null)] PingResponse GetCustomers(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Get, null)]
    [InlineData("[Rest(Name = \"\")] PingResponse GetCustomers(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Get, "")]
    [InlineData("[Rest] PingResponse GetCustomers(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Get, "Customers")]
    [InlineData("[Rest()] PingResponse GetCustomers(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Get, "Customers")]
    [InlineData("[Rest(Method = RestMethods.Patch)] PingResponse PutCustomer(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Patch, "Customer")]
    [InlineData("[Rest(Name = \"health\")] get Ping();", "PingResponse", "PingRequest", true, RestMethods.Get, "health")]
    [InlineData("[Rest(Name = \"health\", Method = RestMethods.Head)] GET Ping();", "PingResponse", "PingRequest", true, RestMethods.Head, "health")]
    [InlineData("[Get] Ping();", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("post PingResponse get(PingRequest);", "PingResponse", "PingRequest", true, RestMethods.Post, null)]
    [InlineData("get();", "getResponse", "getRequest", true, RestMethods.Get, null)]
    [InlineData("@get Ping(PingRequest);", "get", "PingRequest", true, RestMethods.Post, null)]
    public void InfersOmittedOperationTypesAndSelectsTheRestMethod(string declaration, string responseType, string requestType, bool isAsync, RestMethods restMethod, string restName)
    {
        var input = new ContractText("Shortcuts.codecontract", $"contract IHealthService\n{{\n    {declaration}\n}}");
        var compilation = CreateCompilation($$"""
            using System;

            namespace {{SurveyNamespace}};
            public class OtherRequest { }
            public class OtherResponse { }
            public class GetAttribute : Attribute { }
            public class get { }
            public class getRequest { }
            public class getResponse { }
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

    [Fact]
    public void CompletesGroupedRestAttributesAndPreservesRouteAndAuthorization()
    {
        var input = new ContractText("Catalog.codecontract", """
            description: Lists items in a catalog.
            contract ICatalog
            {
                description: Returns the catalog.
                [OperationContract, global::CODE.Framework.Services.Contracts.RestAttribute(
                    Route = "catalog/{Page}", AuthorizationPolicy = "ReadCatalog" -- Existing route and policy.
                ), Obsolete("Use the inventory API.")]
                PingResponse GetCatalog(PingRequest);
            }
            """);

        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var assemblyStream = new MemoryStream();
        var result = generated.Emit(assemblyStream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var contract = Assembly.Load(assemblyStream.ToArray()).GetType($"{SurveyNamespace}.ICatalog", throwOnError: true);
        var operation = Assert.Single(contract.GetMethods());
        var rest = operation.GetCustomAttribute<RestAttribute>();
        Assert.Equal("GetCatalog", operation.Name);
        Assert.Equal((RestMethods.Get, "Catalog"), (rest.Method, rest.Name));
        Assert.Equal("catalog/{Page}", rest.Route);
        Assert.Equal("ReadCatalog", rest.AuthorizationPolicy);
        Assert.NotNull(operation.GetCustomAttribute<OperationContractAttribute>());
        Assert.Equal("Use the inventory API.", operation.GetCustomAttribute<ObsoleteAttribute>().Message);
    }

    [Theory]
    [InlineData("get Response Ping(Request, OtherRequest);", ",")]
    [InlineData("get Health.Ping();", "Health.Ping")]
    [InlineData("get Health.Ping;", "Health.Ping")]
    [InlineData("get sync >Ping();", ">")]
    [InlineData("get >async Ping();", "async")]
    [InlineData("get PuT Ping();", "PuT")]
    [InlineData("[1] Response Ping(Request);", "[1]")]
    [InlineData("get Response Ping(Request)", "}")]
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
    [InlineData("contract IInvalid\n{\n    ---\n    description: Text\n    ---\n    get Response Ping(Request, OtherRequest);\n}", ",")]
    [InlineData("contract IInvalid\n{\n    description: Text\n    get Response Ping(Request, OtherRequest);\n}", ",")]
    [InlineData("contract IInvalid\n{\n    description:\n      Text\n    get Response Ping(Request, OtherRequest);\n}", ",")]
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
            get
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
    [InlineData("contract IInvalid { Ping();\ndata Request { }", "Expected '}' to close the contract.")]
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
                required int PageSize = 50;
                optional Search = ''; -- Older callers can omit this member.
                required Title = "Survey";
                Category = "General";
                Notes;
                [DataMember(IsRequired = false, Name = "searchText")]
                string LegacySearch = "";
                string? Status = null;
                Guid CustomerId = '';
                global::System.Guid? PreviousCustomerId = '' /* An empty value */;
                System.String? Region = '';
                char Separator = '|';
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
        Assert.True(request.GetProperty("Offset").GetCustomAttribute<DataMemberAttribute>().IsRequired);
        var search = request.GetProperty("Search");
        Assert.Equal(typeof(string), search.PropertyType);
        Assert.Equal(string.Empty, search.GetValue(instance));
        Assert.False(search.GetCustomAttribute<DataMemberAttribute>().IsRequired);
        var title = request.GetProperty("Title");
        Assert.Equal(typeof(string), title.PropertyType);
        Assert.True(title.GetCustomAttribute<DataMemberAttribute>().IsRequired);
        Assert.Equal("Survey", title.GetValue(instance));
        Assert.Equal("General", request.GetProperty("Category").GetValue(instance));
        Assert.Equal(typeof(string), request.GetProperty("Notes").PropertyType);
        var legacyMetadata = request.GetProperty("LegacySearch").GetCustomAttribute<DataMemberAttribute>();
        Assert.False(legacyMetadata.IsRequired);
        Assert.Equal("searchText", legacyMetadata.Name);
        Assert.Null(request.GetProperty("Status").GetValue(instance));
        Assert.Equal(Guid.Empty, request.GetProperty("CustomerId").GetValue(instance));
        var previousCustomerId = request.GetProperty("PreviousCustomerId");
        Assert.Equal(typeof(Guid?), previousCustomerId.PropertyType);
        Assert.Equal(Guid.Empty, previousCustomerId.GetValue(instance));
        Assert.Equal(string.Empty, request.GetProperty("Region").GetValue(instance));
        Assert.Equal('|', request.GetProperty("Separator").GetValue(instance));
        Assert.Equal(new[] { "--any--", "//literal" }, (List<string>)request.GetProperty("Tags").GetValue(instance));

        var serializer = new DataContractSerializer(request);
        using var messageStream = new MemoryStream();
        serializer.WriteObject(messageStream, instance);
        messageStream.Position = 0;
        var message = XElement.Load(messageStream);
        var wireNamespace = message.Name.Namespace;
        message.Element(wireNamespace + "Search").Remove();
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
    public void GeneratesIdenticalContractsForInlineAndStandaloneRequests()
    {
        var inline = new ContractText("Survey.codecontract", """
            contract ISurveyService
            {
                GetSurvey({ inline id SurveyId, optional id VersionId });
            }

            data GetSurveyResponse : BaseServiceResponse { }
            """);
        var standalone = new ContractText("Survey.codecontract", """
            contract ISurveyService
            {
                GetSurvey;
            }

            data GetSurveyRequest
            {
                inline id SurveyId;
                optional id VersionId;
            }

            data GetSurveyResponse : BaseServiceResponse { }
            """);
        var compilation = CreateCompilation();
        var inlineResult = CreateDriver(inline, SurveyNamespace).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics).GetRunResult();
        var standaloneResult = CreateDriver(standalone, SurveyNamespace).RunGenerators(compilation).GetRunResult();

        Assert.Empty(diagnostics);
        Assert.Empty(standaloneResult.Diagnostics);
        Assert.DoesNotContain(generated.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal(Assert.Single(standaloneResult.GeneratedTrees).GetText().ToString(), Assert.Single(inlineResult.GeneratedTrees).GetText().ToString());
    }

    [Theory]
    [InlineData("{", "}")]
    [InlineData("", "")]
    public void GeneratesIdenticalContractsForInlineAndStandaloneResponses(string contractOpen, string contractClose)
    {
        var inline = new ContractText("Customer.codecontract", $$"""
            contract ICustomerService
            {{contractOpen}}
                { id Id, FirstName, LastName } GetCustomer({ inline id Id });
            {{contractClose}}
            """);
        var standalone = new ContractText("Customer.codecontract", """
            contract ICustomerService
            {
                GetCustomer;
            }

            data GetCustomerResponse
            {
                id Id;
                FirstName;
                LastName;
            }

            data GetCustomerRequest
            {
                inline id Id;
            }
            """);
        var compilation = CreateCompilation();
        var inlineResult = CreateDriver(inline, SurveyNamespace).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics).GetRunResult();
        var standaloneResult = CreateDriver(standalone, SurveyNamespace).RunGenerators(compilation).GetRunResult();

        Assert.Empty(diagnostics);
        Assert.Empty(standaloneResult.Diagnostics);
        Assert.DoesNotContain(generated.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal(Assert.Single(standaloneResult.GeneratedTrees).GetText().ToString(), Assert.Single(inlineResult.GeneratedTrees).GetText().ToString());
    }

    [Theory]
    [InlineData("{ id Id, FirstName, LastName } : BaseServiceResponse GetCustomer({ inline id Id } : RequestBase<int>);")]
    [InlineData("CustomerResult { id Id, FirstName, LastName } : BaseServiceResponse GetCustomer(CustomerQuery { inline id Id } : RequestBase<int>);")]
    [InlineData("({ id Id, FirstName, LastName } : BaseServiceResponse) GetCustomer({ inline id Id } : RequestBase<int>);")]
    [InlineData(": BaseServiceResponse { id Id, FirstName, LastName } GetCustomer(: RequestBase<int> { inline id Id });")]
    public void SupportsBaseTypesOnBothInlineMessages(string operation)
    {
        var input = new ContractText("Customer.codecontract", $"contract ICustomerService\n{operation}");
        var compilation = CreateCompilation($"namespace {SurveyNamespace}; public class RequestBase<T> {{ }}");
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        var result = generated.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var contract = assembly.GetType($"{SurveyNamespace}.ICustomerService", throwOnError: true);
        var method = contract.GetMethod("GetCustomer");
        var response = Assert.Single(method.ReturnType.GetGenericArguments());
        var request = Assert.Single(method.GetParameters()).ParameterType;
        Assert.Equal(typeof(BaseServiceResponse), response.BaseType);
        Assert.Equal(assembly.GetType(SurveyNamespace + ".RequestBase`1").MakeGenericType(typeof(int)), request.BaseType);
        Assert.Equal(UrlParameterMode.Inline, request.GetProperty("Id").GetCustomAttribute<RestUrlParameterAttribute>().Mode);
    }

    [Fact]
    public void GeneratesNamedInlineResponseWithClassMetadataAndBaseType()
    {
        var input = new ContractText("Customer.codecontract", """
            contract ICustomerService
            {
                description: Finds a customer.
                get sync (
                    description: Contains the customer record (including its display name).
                    [DataContract(Name = "customer")]
                    CustomerDetails : BaseServiceResponse {
                        description: The customer identifier.
                        [DataMember(Name = "customer_id")]
                        id Id,

                        description: The name shown to users.
                        DisplayName = "Guest";

                        description: Holds a list of tags.
                        string[] Tags = ["a", "b"]
                    }
                ) Lookup({ inline id Id });
            }
            """);
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        var result = generated.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var contract = Assembly.Load(stream.ToArray()).GetType($"{SurveyNamespace}.ICustomerService", throwOnError: true);
        var operation = Assert.Single(contract.GetMethods());
        var response = operation.ReturnType;
        var instance = Activator.CreateInstance(response);
        Assert.Equal("CustomerDetails", response.Name);
        Assert.Equal(typeof(BaseServiceResponse), response.BaseType);
        Assert.Equal("customer", response.GetCustomAttribute<DataContractAttribute>().Name);
        Assert.Equal("Contains the customer record (including its display name).", response.GetCustomAttribute<DescriptionAttribute>().Description);
        Assert.Equal("Finds a customer.", operation.GetCustomAttribute<DescriptionAttribute>().Description);
        Assert.Equal(RestMethods.Get, operation.GetCustomAttribute<RestAttribute>().Method);
        Assert.Equal("customer_id", response.GetProperty("Id").GetCustomAttribute<DataMemberAttribute>().Name);
        Assert.Equal("Guest", response.GetProperty("DisplayName").GetValue(instance));
        Assert.Equal(new[] { "a", "b" }, Assert.IsType<List<string>>(response.GetProperty("Tags").GetValue(instance)));
    }

    [Theory]
    [InlineData("get { Name } Lookup();", "LookupResponse", "LookupRequest")]
    [InlineData("get ({ Name }) Lookup();", "LookupResponse", "LookupRequest")]
    [InlineData("LookupResult { Name } Lookup();", "LookupResult", "LookupRequest")]
    [InlineData("{ Name } get({ id Id });", "getResponse", "getRequest")]
    [InlineData("get({ id Id });", "getResponse", "getRequest")]
    [InlineData("get (\n description: Contains a literal closing parenthesis ).\n { Name }) Lookup();", "LookupResponse", "LookupRequest")]
    public void DistinguishesVerbKeywordsFromOperationNamesAroundInlineTypes(string operation, string response, string request)
    {
        var input = new ContractText("Customer.codecontract", $"contract ICustomerService {{ {operation} }}");
        var result = CreateDriver(input, SurveyNamespace).RunGenerators(CreateCompilation()).GetRunResult();

        Assert.Empty(result.Diagnostics);
        Assert.Contains($"Task<{response}> ", Assert.Single(result.GeneratedTrees).GetText().ToString());
        Assert.Contains($"({request} request)", Assert.Single(result.GeneratedTrees).GetText().ToString());
    }

    [Theory]
    [InlineData("Outer.Response { Name } Lookup();", "must be a single identifier")]
    [InlineData("(Response) Lookup();", "open the inline response type")]
    [InlineData("{ inline(1) id Id } Lookup();", "Expected 0")]
    [InlineData(": FirstBase { Name } : SecondBase Lookup();", "response base type only once")]
    [InlineData("Lookup(: FirstBase { Name } : SecondBase);", "request base type only once")]
    public void ReportsInvalidInlineResponseSyntax(string operation, string message)
    {
        var input = new ContractText("Customer.codecontract", $"contract ICustomerService {{ {operation} }}");
        var result = CreateDriver(input, SurveyNamespace).RunGenerators(CreateCompilation()).GetRunResult();

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CODESVC001", diagnostic.Id);
        Assert.Equal(input.Path, diagnostic.Location.GetLineSpan().Path);
        Assert.Contains(message, diagnostic.GetMessage());
    }

    [Fact]
    public void GeneratesNamedInlineRequestsWithDataAndPropertyMetadata()
    {
        var input = new ContractText("Survey.codecontract", """
            contract ISurveyService
            {
                PingResponse GetSurvey(
                    summary: Selects a survey.
                    description: Selects a survey and an optional revision.
                    [DataContract(Name = "survey")]
                    SurveySelection : SurveyDefaults {
                        description: The identifier of the survey.
                        inline id SurveyId,

                        description: An empty identifier selects the latest revision.
                        optional id VersionId,

                        description: Includes **draft** revisions.
                        [DataMember(Name = "include_drafts", IsRequired = false)]
                        bool IncludeDrafts = true;

                        description: Sets the current lifecycle state.
                        SurveyStatus Status = Draft,

                        description: Sets the earliest date.
                        datetime Earliest = min,

                        description: Records optional tags.
                        string[] Tags = ["one", "two"],

                        description: Records page counts.
                        System.Collections.Generic.Dictionary<string, int> Counts = new System.Collections.Generic.Dictionary<string, int> { ["a"] = 1, ["b"] = 2 },

                        description: Holds related information.
                        SurveyDetails Details,

                        description: A missing comment is represented by an empty string.
                        Comment = ''
                    });
            }

            data SurveyDefaults { }
            data SurveyDetails { }
            enum SurveyStatus { Draft, Published }
            """);

        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        var result = generated.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var contract = assembly.GetType($"{SurveyNamespace}.ISurveyService", throwOnError: true);
        var request = Assert.Single(Assert.Single(contract.GetMethods()).GetParameters()).ParameterType;
        var instance = Activator.CreateInstance(request);
        Assert.Equal("SurveySelection", request.Name);
        Assert.Equal("SurveyDefaults", request.BaseType.Name);
        Assert.Equal("survey", request.GetCustomAttribute<DataContractAttribute>().Name);
        Assert.Equal("Selects a survey.", request.GetCustomAttribute<SummaryAttribute>().Summary);
        Assert.Equal("An empty identifier selects the latest revision.", request.GetProperty("VersionId").GetCustomAttribute<DescriptionAttribute>().Description);
        Assert.False(request.GetProperty("VersionId").GetCustomAttribute<DataMemberAttribute>().IsRequired);
        var binding = request.GetProperty("SurveyId").GetCustomAttribute<RestUrlParameterAttribute>();
        Assert.Equal((UrlParameterMode.Inline, 0), (binding.Mode, binding.Sequence));
        var draft = request.GetProperty("IncludeDrafts");
        Assert.Equal("include_drafts", draft.GetCustomAttribute<DataMemberAttribute>().Name);
        Assert.Equal("Includes draft revisions.", draft.GetCustomAttribute<DescriptionAttribute>().Description);
        Assert.True(Assert.IsType<bool>(draft.GetValue(instance)));
        Assert.Equal("Draft", request.GetProperty("Status").GetValue(instance).ToString());
        Assert.Equal(DateTime.MinValue, request.GetProperty("Earliest").GetValue(instance));
        Assert.Equal(new[] { "one", "two" }, Assert.IsType<List<string>>(request.GetProperty("Tags").GetValue(instance)));
        Assert.Equal(2, Assert.IsType<Dictionary<string, int>>(request.GetProperty("Counts").GetValue(instance))["b"]);
        Assert.NotNull(request.GetProperty("Details").GetValue(instance));
        Assert.Equal(string.Empty, request.GetProperty("Comment").GetValue(instance));
    }

    [Theory]
    [InlineData("System.Tuple<int, int> Pair = System.Tuple.Create<int, int>(2, 5),")]
    [InlineData("System.Tuple<int, int> Pair = System.Tuple.Create<int, -- The second item is also an integer.\n int>(2, 5),")]
    [InlineData("System.Tuple<int, int> Pair = new(2, 5);")]
    public void HandlesDelimitersInsideInlineRequestInitializers(string property)
    {
        var input = new ContractText("Survey.codecontract", $"contract ISurveyService {{ PingResponse Ping({{ {property} named int Offset }}); }}");
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        var result = generated.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var request = Assembly.Load(stream.ToArray()).GetType($"{SurveyNamespace}.PingRequest", throwOnError: true);
        var instance = Activator.CreateInstance(request);
        Assert.Equal(Tuple.Create(2, 5), request.GetProperty("Pair").GetValue(instance));
        Assert.Equal(UrlParameterMode.Named, request.GetProperty("Offset").GetCustomAttribute<RestUrlParameterAttribute>().Mode);
    }

    [Theory]
    [InlineData("GetSurvey({ inline(1) id SurveyId });", "Expected 0")]
    [InlineData("GetSurvey({ optional inline id SurveyId });", "cannot be optional")]
    [InlineData("GetSurvey({ int Offset int PageSize });", "after the inline data member")]
    [InlineData("GetSurvey(Other.Request { id SurveyId });", "must be a single identifier")]
    [InlineData("GetSurvey([DataContract] GetSurveyRequest);", "open the inline request type")]
    [InlineData("GetSurvey({ id SurveyId }, OtherRequest);", "exactly one request type")]
    public void ReportsInvalidInlineRequestSyntax(string operation, string message)
    {
        var input = new ContractText("Survey.codecontract", $"contract ISurveyService {{ {operation} }}");
        var result = CreateDriver(input, SurveyNamespace).RunGenerators(CreateCompilation()).GetRunResult();

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CODESVC001", diagnostic.Id);
        Assert.Equal(input.Path, diagnostic.Location.GetLineSpan().Path);
        Assert.Contains(message, diagnostic.GetMessage());
    }

    [Fact]
    public void GeneratesNamedAndInlineRestUrlParameterAttributes()
    {
        var input = new ContractText("Surveys.codecontract", """
            description: Selects surveys.
            data GetSurveysRequest
            {
                description: Skips matching surveys.
                optional named int Offset;

                description: Limits the page size.
                named optional int PageSize = 50;

                description: Selects a lifecycle state.
                inline(1) required SurveyStatus Status = Unspecified;

                description: Matches part of a name.
                inline Search;

                description: Identifies the linked entity.
                named id EntityId;

                description: Carries content for body-based operations.
                Content;
            }

            description: Identifies a survey lifecycle state.
            enum SurveyStatus { Unspecified, Active }
            """);

        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        var result = generated.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var request = assembly.GetType($"{SurveyNamespace}.GetSurveysRequest");
        var instance = Activator.CreateInstance(request);
        Assert.Equal(50, request.GetProperty("PageSize").GetValue(instance));
        Assert.Equal("Unspecified", request.GetProperty("Status").GetValue(instance).ToString());
        Assert.Equal(Guid.Empty, request.GetProperty("EntityId").GetValue(instance));
        Assert.Null(request.GetProperty("Content").GetCustomAttribute<RestUrlParameterAttribute>());
        Assert.True(request.GetProperty("EntityId").GetCustomAttribute<DataMemberAttribute>().IsRequired);
        Assert.True(request.GetProperty("Search").GetCustomAttribute<DataMemberAttribute>().IsRequired);
        Assert.True(request.GetProperty("Status").GetCustomAttribute<DataMemberAttribute>().IsRequired);
        foreach (var name in new[] { "Offset", "PageSize" })
            Assert.False(request.GetProperty(name).GetCustomAttribute<DataMemberAttribute>().IsRequired);

        Assert.Equal(UrlParameterMode.Named, request.GetProperty("Offset").GetCustomAttribute<RestUrlParameterAttribute>().Mode);
        Assert.Equal(UrlParameterMode.Named, request.GetProperty("PageSize").GetCustomAttribute<RestUrlParameterAttribute>().Mode);
        var search = request.GetProperty("Search").GetCustomAttribute<RestUrlParameterAttribute>();
        var status = request.GetProperty("Status").GetCustomAttribute<RestUrlParameterAttribute>();
        Assert.Equal((UrlParameterMode.Inline, 0), (search.Mode, search.Sequence));
        Assert.Equal((UrlParameterMode.Inline, 1), (status.Mode, status.Sequence));
    }

    [Theory]
    [InlineData("inline(0) Query; inline(1) Scope;")]
    [InlineData("inline(2) Last; inline First; inline(1) Middle;")]
    [InlineData("[RestUrlParameter(Mode = UrlParameterMode.Inline)] Query; inline(1) Scope;")]
    [InlineData("inline Query; [RestUrlParameter(Mode = UrlParameterMode.Inline, Sequence = 1)] Scope;")]
    [InlineData("[RestUrlParameter(Mode = UrlParameterMode.Inline, Sequence = 3)] Legacy;")]
    [InlineData("optional named; inline; optional @named Value;")]
    public void AcceptsContiguousInlineSequencesAndPreservesLegacyDeclarations(string properties)
    {
        var input = new ContractText("Surveys.codecontract", $"data Request {{ {properties} }}");
        var result = CreateDriver(input, SurveyNamespace).RunGenerators(CreateCompilation()).GetRunResult();

        Assert.Empty(result.Diagnostics);
    }

    [Theory]
    [InlineData("inline(1) Query;", "1", "Expected 0")]
    [InlineData("inline Query; inline(3) Scope;", "3", "Expected 1")]
    [InlineData("inline Query; inline Scope;", "inline", "already assigned")]
    [InlineData("inline Query; inline(0) Scope;", "0", "already assigned")]
    [InlineData("[RestUrlParameter(Mode = UrlParameterMode.Inline)] Query; inline Scope;", "inline", "already assigned")]
    [InlineData("inline(-1) Query;", "-", "nonnegative integer")]
    [InlineData("inline(1.5) Query;", "1.5", "nonnegative integer")]
    [InlineData("inline(2147483648) Query;", "2147483648", "nonnegative integer")]
    [InlineData("named(1) Query;", "(", "Only inline")]
    [InlineData("named inline Query;", "inline", "one REST URL")]
    [InlineData("[RestUrlParameter] named Query;", "named", "explicit RestUrlParameter")]
    [InlineData("named optional required Query;", "required", "one requiredness")]
    [InlineData("optional inline Search;", "inline", "Inline URL parameters cannot be optional")]
    [InlineData("inline optional Search;", "optional", "Inline URL parameters cannot be optional")]
    [InlineData("optional inline(0) int Id;", "inline", "Inline URL parameters cannot be optional")]
    [InlineData("inline Search; inline(1) optional int Id;", "optional", "Inline URL parameters cannot be optional")]
    public void ReportsInvalidInlineUrlSequencesAndConflictingModifiers(string properties, string token, string message)
    {
        var input = new ContractText("Surveys.codecontract", $"data Request {{ {properties} }}");
        var result = CreateDriver(input, SurveyNamespace).RunGenerators(CreateCompilation()).GetRunResult();

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CODESVC001", diagnostic.Id);
        Assert.Equal(input.Path, diagnostic.Location.GetLineSpan().Path);
        Assert.Equal(token, input.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.Contains(message, diagnostic.GetMessage());
    }

    [Fact]
    public void GeneratesPublicCSharpEnumsAndPreservesEnumMetadata()
    {
        var input = new ContractText("Survey.codecontract", """
            contract ISurveyService
            Submit;

            enum SurveyStatus { Unspecified, Draft, Published, };

            data SubmitRequest
            SurveyStatus Status = Draft;
            SurveyFilter Filter = SurveyFilter.Published;

            /// <summary>Specifies the survey states to include.</summary>
            [System.Flags]
            enum SurveyFilter : ushort
            {
                None,
                Draft = 1 << 2, -- Preserve the assigned wire value.
                /// <summary>Includes published surveys.</summary>
                [System.Obsolete("Use All instead.")]
                Published = 0x10,
                All = Draft | Published,
            }

            data SubmitResponse : BaseServiceResponse { }
            """);
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        using var documentationStream = new MemoryStream();
        var result = generated.Emit(stream, xmlDocumentationStream: documentationStream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var status = assembly.GetType($"{SurveyNamespace}.SurveyStatus");
        var filter = assembly.GetType($"{SurveyNamespace}.SurveyFilter");
        Assert.True(status.IsPublic && status.IsEnum);
        Assert.True(filter.IsPublic && filter.IsEnum);
        Assert.Equal(new[] { "Unspecified", "Draft", "Published" }, Enum.GetNames(status));
        Assert.Equal(new[] { 0, 1, 2 }, Enum.GetValues(status).Cast<object>().Select(Convert.ToInt32));
        Assert.Null(status.GetCustomAttribute<DataContractAttribute>());
        Assert.Equal(typeof(ushort), Enum.GetUnderlyingType(filter));
        Assert.NotNull(filter.GetCustomAttribute<FlagsAttribute>());
        Assert.Equal((ushort)20, filter.GetField("All").GetRawConstantValue());
        Assert.Equal("Use All instead.", filter.GetField("Published").GetCustomAttribute<ObsoleteAttribute>().Message);

        var service = assembly.GetType($"{SurveyNamespace}.ISurveyService");
        var request = Assert.Single(service.GetMethod("Submit").GetParameters()).ParameterType;
        var instance = Activator.CreateInstance(request);
        Assert.Equal(Enum.Parse(status, "Draft"), request.GetProperty("Status").GetValue(instance));
        Assert.Equal(Enum.Parse(filter, "Published"), request.GetProperty("Filter").GetValue(instance));
        documentationStream.Position = 0;
        var xml = XDocument.Load(documentationStream);
        var documentedEnum = Assert.Single(xml.Descendants("member"), member => member.Attribute("name").Value == $"T:{SurveyNamespace}.SurveyFilter");
        Assert.Equal("Specifies the survey states to include.", documentedEnum.Element("summary").Value);
        var documentedMember = Assert.Single(xml.Descendants("member"), member => member.Attribute("name").Value == $"F:{SurveyNamespace}.SurveyFilter.Published");
        Assert.Equal("Includes published surveys.", documentedMember.Element("summary").Value);
    }

    [Fact]
    public void GeneratesEnumMemberFrontMatterAndPreservesCSharpMetadata()
    {
        var input = new ContractText("Roles.codecontract", """
            enum ProductNameRoles
            {
                description: Can view product details.
                ReadOnly,

                description: Can fully edit the product.
                ReadWrite
            }

            [Flags]
            enum ProductPermissions : ushort
            {
                summary: View access.
                description: |
                  Can view **product** details.
                  The example contains `}` and --punctuation--.
                externalDocumentation:
                  description: View permission guide.
                  url: https://example.com/roles#view
                /// <remarks>Existing C# documentation.</remarks>
                [Description("Explicit description.")]
                View = 1 << 2,

                description: Can edit **product** details.
                /* Existing comment ending on the attribute line.
                */ [Obsolete("Use View instead.")]
                Edit = 0x10,
            }

            data Product
            {
                ProductNameRoles Role = ReadWrite;
            }
            """);
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        using var documentationStream = new MemoryStream();
        var result = generated.Emit(stream, xmlDocumentationStream: documentationStream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var roles = assembly.GetType($"{SurveyNamespace}.ProductNameRoles");
        Assert.Equal(0, roles.GetField("ReadOnly").GetRawConstantValue());
        Assert.Equal(1, roles.GetField("ReadWrite").GetRawConstantValue());
        Assert.Equal("Can view product details.", roles.GetField("ReadOnly").GetCustomAttribute<DescriptionAttribute>().Description);
        Assert.Equal("Can fully edit the product.", roles.GetField("ReadWrite").GetCustomAttribute<DescriptionAttribute>().Description);
        var product = Activator.CreateInstance(assembly.GetType($"{SurveyNamespace}.Product"));
        Assert.Equal(Enum.Parse(roles, "ReadWrite"), product.GetType().GetProperty("Role").GetValue(product));

        var permissions = assembly.GetType($"{SurveyNamespace}.ProductPermissions");
        var view = permissions.GetField("View");
        var edit = permissions.GetField("Edit");
        Assert.Equal((ushort)4, view.GetRawConstantValue());
        Assert.Equal((ushort)16, edit.GetRawConstantValue());
        Assert.Equal("View access.", view.GetCustomAttribute<SummaryAttribute>().Summary);
        Assert.Equal("Explicit description.", view.GetCustomAttribute<DescriptionAttribute>().Description);
        Assert.Equal("https://example.com/roles#view", view.GetCustomAttribute<ExternalDocumentationAttribute>().Url);
        Assert.Equal("Can edit product details.", edit.GetCustomAttribute<DescriptionAttribute>().Description);
        Assert.Equal("Use View instead.", edit.GetCustomAttribute<ObsoleteAttribute>().Message);

        documentationStream.Position = 0;
        var xml = XDocument.Load(documentationStream);
        var documentedView = Assert.Single(xml.Descendants("member"), member => member.Attribute("name").Value == $"F:{SurveyNamespace}.ProductPermissions.View");
        Assert.Equal("View access.", documentedView.Element("summary").Value);
        Assert.Contains("Can view **product** details.", documentedView.Element("description").Value);
        Assert.Contains("The example contains `}` and --punctuation--.", documentedView.Element("description").Value);
        Assert.Equal("Existing C# documentation.", documentedView.Element("remarks").Value);
        Assert.Equal("https://example.com/roles#view", documentedView.Element("seealso").Attribute("href").Value);
    }

    [Theory]
    [InlineData("enum SurveyStatus", "Expected '{' to open the enum.")]
    [InlineData("enum SurveyStatus { Draft,", "Expected '}' to close the enum.")]
    [InlineData("enum SurveyStatus {\n    description: Missing member.\n}", "Expected an enum member after the documentation.")]
    [InlineData("public enum SurveyStatus { Draft }", "Expected 'contract', 'data', or 'enum'.")]
    public void ReportsInvalidEnumDeclarationsInTheDslFile(string source, string message)
    {
        var input = new ContractText("InvalidEnum.codecontract", source);
        var result = CreateDriver(input, SurveyNamespace).RunGenerators(CreateCompilation()).GetRunResult();

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CODESVC001", diagnostic.Id);
        Assert.Equal(input.Path, diagnostic.Location.GetLineSpan().Path);
        Assert.Equal(message, diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("", "using System;")]
    [InlineData("using System;", "using System;")]
    [InlineData("using global::System;", "using global::System;")]
    public void ImportsSystemOnceAtFileScope(string explicitUsing, string expectedUsing)
    {
        var input = new ContractText("Schedule.codecontract", $$"""
            {{explicitUsing}}

            description: Defines a schedule entry.
            data Schedule
            {
                description: The time when the schedule starts.
                DateTime StartsAt = DateTime.MinValue;
            }
            """);

        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.DoesNotContain(generated.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error || diagnostic.Id == "CS0105");

        var source = Assert.Single(generated.SyntaxTrees, tree => tree.GetText().ToString().Contains("class Schedule"));
        var document = source.GetCompilationUnitRoot();
        var import = Assert.Single(document.Usings, directive => directive.Name?.ToString() is "System" or "global::System");
        Assert.Equal(expectedUsing, import.ToString());
    }

    [Fact]
    public void EmitsUsingDirectivesInTheirCSharpScopesAndResolvesImportedDataDefaults()
    {
        var input = new ContractText("Survey.codecontract", """
            using System;
            using CODE.Framework.Services.Contracts;
            using static System.DateTime;
            using External;
            using SharedModels = External; -- The alias is scoped to this file.

            namespace Survey.Messages
            using Models;
            using SortOrder = Models.SortOrder;

            data SurveyResponse : BaseServiceResponse
            DateTime CreatedUtc = MinValue;
            Address Address;
            Record Record;
            SharedModels::Record AliasRecord;
            SortOrder SortOrder = NewestFirst;
            """);
        var models = new ContractText("Models.codecontract", """
            namespace Survey.Messages.Models
            data Address { }
            enum SortOrder { OldestFirst, NewestFirst }
            """);
        var external = new ContractText("Record.codecontract", "namespace External\ndata Record { }");
        CreateDriver(input, SurveyNamespace, models, external).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.DoesNotContain(generated.GetDiagnostics(), diagnostic => diagnostic.Id == "CS0105");
        using var stream = new MemoryStream();
        var result = generated.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var response = assembly.GetType("Survey.Messages.SurveyResponse");
        var instance = Activator.CreateInstance(response);
        Assert.Equal(DateTime.MinValue, response.GetProperty("CreatedUtc").GetValue(instance));
        Assert.IsType(assembly.GetType("Survey.Messages.Models.Address"), response.GetProperty("Address").GetValue(instance));
        Assert.IsType(assembly.GetType("External.Record"), response.GetProperty("Record").GetValue(instance));
        Assert.IsType(assembly.GetType("External.Record"), response.GetProperty("AliasRecord").GetValue(instance));
        Assert.Equal("NewestFirst", response.GetProperty("SortOrder").GetValue(instance).ToString());
        var recordSource = Assert.Single(generated.SyntaxTrees, tree => tree.GetText().ToString().Contains("class Record"));
        Assert.DoesNotContain("using External;", recordSource.GetText().ToString());
    }

    [Theory]
    [InlineData("using System\nnamespace Example\ndata Request { }", "Expected ';' to end the using directive.")]
    [InlineData("using System", "Expected ';' to end the using directive.")]
    public void ReportsMissingUsingSemicolonsInTheDslFile(string declaration, string message)
    {
        var input = new ContractText("InvalidUsing.codecontract", declaration);
        var result = CreateDriver(input, SurveyNamespace).RunGenerators(CreateCompilation()).GetRunResult();

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CODESVC001", diagnostic.Id);
        Assert.Equal(input.Path, diagnostic.Location.GetLineSpan().Path);
        Assert.Equal(message, diagnostic.GetMessage());
    }

    [Fact]
    public void QualifiesSingleEnumMembersFromAnotherDslFile()
    {
        var input = new ContractText("Survey.codecontract", """
            data SurveyRequest : SurveyDefaults
            global::Survey.Models.Status Status = Draft;
            global::Survey.Models.Status? PreviousStatus = ( /* keep the default */ @event );
            global::Survey.Models.Status Fallback = DefaultStatus;
            global::Survey.Models.Status Qualified = global::Survey.Models.Status.Published;
            int Limit = DefaultLimit;
            """);
        var states = new ContractText("Status.codecontract", """
            namespace Survey.Models
            enum Status { Draft, Published, @event }
            """);
        var compilation = CreateCompilation($$"""
            namespace {{SurveyNamespace}};
            public class SurveyDefaults
            {
                protected const global::Survey.Models.Status DefaultStatus = global::Survey.Models.Status.Published;
                protected const int DefaultLimit = 10;
            }
            """);
        CreateDriver(input, SurveyNamespace, states).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics);

        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        var result = generated.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var assembly = Assembly.Load(stream.ToArray());
        var request = assembly.GetType($"{SurveyNamespace}.SurveyRequest");
        var statusType = assembly.GetType("Survey.Models.Status");
        var instance = Activator.CreateInstance(request);

        Assert.Equal(Enum.Parse(statusType, "Draft"), request.GetProperty("Status").GetValue(instance));
        Assert.Equal(Enum.Parse(statusType, "event"), request.GetProperty("PreviousStatus").GetValue(instance));
        Assert.Equal(Enum.Parse(statusType, "Published"), request.GetProperty("Fallback").GetValue(instance));
        Assert.Equal(Enum.Parse(statusType, "Published"), request.GetProperty("Qualified").GetValue(instance));
        Assert.Equal(10, request.GetProperty("Limit").GetValue(instance));
    }

    [Fact]
    public void RechecksEnumDefaultsWhenAMemberIsAddedToAnotherDslFile()
    {
        var input = new ContractText("Survey.codecontract", "data SurveyRequest { SurveyStatus Status = Pending; }");
        var states = new ContractText("Status.codecontract", "enum SurveyStatus { Active }");
        var compilation = CreateCompilation();
        var driver = CreateDriver(input, SurveyNamespace, states).RunGenerators(compilation);
        var initial = Assert.Single(driver.GetRunResult().GeneratedTrees, tree => tree.GetText().ToString().Contains("class SurveyRequest"));
        Assert.Contains("= Pending;", initial.GetText().ToString());

        var updated = driver.ReplaceAdditionalText(states, new ContractText(states.Path, "enum SurveyStatus { Active, Pending }")).RunGenerators(compilation).GetRunResult();
        var generated = Assert.Single(updated.GeneratedTrees, tree => tree.GetText().ToString().Contains("class SurveyRequest"));
        Assert.Contains("= SurveyStatus.Pending;", generated.GetText().ToString());
    }

    [Fact]
    public void ResolvesGuidAliasesInPropertyTypes()
    {
        var input = new ContractText("Identifiers.codecontract", """
            data Request
            Guid PrimaryId = '';
            guid SecondaryId;
            optional uid? PreviousId = '';
            id[] RelatedIds = [];
            global::System.Collections.Generic.List<id> AssignedIds = [];
            id = '';
            @id CustomId;
            Other.id QualifiedId;
            """);
        var compilation = CreateCompilation($$"""
            namespace {{SurveyNamespace}};
            public class id { }
            public class Other { public class id { } }
            """);
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics);

        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        var result = generated.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var request = assembly.GetType($"{SurveyNamespace}.Request");
        var instance = Activator.CreateInstance(request);
        Assert.Equal(Guid.Empty, request.GetProperty("PrimaryId").GetValue(instance));
        Assert.Equal(typeof(Guid), request.GetProperty("SecondaryId").PropertyType);
        Assert.Equal(typeof(Guid?), request.GetProperty("PreviousId").PropertyType);
        Assert.Equal(Guid.Empty, request.GetProperty("PreviousId").GetValue(instance));
        Assert.Equal(typeof(List<Guid>), request.GetProperty("RelatedIds").PropertyType);
        Assert.Equal(typeof(List<Guid>), request.GetProperty("AssignedIds").PropertyType);
        Assert.Equal(typeof(string), request.GetProperty("id").PropertyType);
        Assert.Equal(assembly.GetType($"{SurveyNamespace}.id"), request.GetProperty("CustomId").PropertyType);
        Assert.Equal(assembly.GetType($"{SurveyNamespace}.Other+id"), request.GetProperty("QualifiedId").PropertyType);
    }

    [Fact]
    public void ResolvesBooleanAndDateTimeAliasesInPropertyTypes()
    {
        var input = new ContractText("ScheduleOptions.codecontract", """
            description: Controls the schedule.
            data ScheduleOptions
            {
                description: Enables the schedule.
                boolean Enabled;

                description: Controls whether to save a copy.
                bit KeepCopy = true;

                description: Overrides the schedule's enabled state.
                optional boolean? EnabledOverride = null;

                description: Records the start time.
                datetime StartsAt = DateTime.MinValue;

                description: Records the end time when available.
                optional datetime? EndsAt = null;

                description: Stores the selected flags.
                bit[] Flags;

                description: Stores the previous start times.
                global::System.Collections.Generic.List<datetime> PreviousStarts = [];

                description: Preserves the custom flag type.
                @bit CustomFlag;

                description: Preserves the custom time type.
                CustomTypes.datetime CustomTime;
            }
            """);
        var compilation = CreateCompilation($$"""
            namespace {{SurveyNamespace}};
            public class bit { }
            public class CustomTypes
            {
                public class datetime { }
            }
            """);

        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        var result = generated.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var options = assembly.GetType($"{SurveyNamespace}.ScheduleOptions");
        var instance = Activator.CreateInstance(options);
        Assert.Equal(false, options.GetProperty("Enabled").GetValue(instance));
        Assert.Equal(true, options.GetProperty("KeepCopy").GetValue(instance));
        Assert.Equal(typeof(bool?), options.GetProperty("EnabledOverride").PropertyType);
        Assert.Equal(DateTime.MinValue, options.GetProperty("StartsAt").GetValue(instance));
        Assert.Equal(typeof(DateTime?), options.GetProperty("EndsAt").PropertyType);
        Assert.Equal(typeof(List<bool>), options.GetProperty("Flags").PropertyType);
        Assert.Equal(typeof(List<DateTime>), options.GetProperty("PreviousStarts").PropertyType);
        Assert.Equal(assembly.GetType($"{SurveyNamespace}.bit"), options.GetProperty("CustomFlag").PropertyType);
        Assert.Equal(assembly.GetType($"{SurveyNamespace}.CustomTypes+datetime"), options.GetProperty("CustomTime").PropertyType);
    }

    [Fact]
    public void EndsABraceFreeContractAtTheNextDataDeclaration()
    {
        var input = new ContractText("Search.codecontract", """
            contract ISearchService
            get data Find(FindRequest);
            post Update;

            description: Filters matching items.
            [Get]
            data -- Request for the find operation.
            FindRequest
            optional string Search = "";

            data UpdateRequest
            data UpdateResponse : BaseServiceResponse
            """);
        var compilation = CreateCompilation($$"""
            namespace {{SurveyNamespace}};
            public class GetAttribute : System.Attribute { }
            public class data { }
            """);
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics);

        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        var result = generated.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var contract = assembly.GetType($"{SurveyNamespace}.ISearchService");
        Assert.Equal(2, contract.GetMethods().Length);
        var find = contract.GetMethod("Find");
        Assert.Equal("data", Assert.Single(find.ReturnType.GenericTypeArguments).Name);
        Assert.Equal(RestMethods.Get, find.GetCustomAttribute<RestAttribute>().Method);
        Assert.Equal(RestMethods.Post, contract.GetMethod("Update").GetCustomAttribute<RestAttribute>().Method);
        var request = Assert.Single(find.GetParameters()).ParameterType;
        Assert.Equal("Filters matching items.", request.GetCustomAttribute<DescriptionAttribute>().Description);
        Assert.NotNull(request.GetCustomAttribute(assembly.GetType($"{SurveyNamespace}.GetAttribute")));
        Assert.False(request.GetProperty("Search").GetCustomAttribute<DataMemberAttribute>().IsRequired);
        Assert.Equal(typeof(BaseServiceResponse), assembly.GetType($"{SurveyNamespace}.UpdateResponse").BaseType);
    }

    [Fact]
    public void EndsBraceFreeDataAtTheNextContractAndPreservesContextualTypeNames()
    {
        var input = new ContractText("Search.codecontract", """
            data FindRequest
            data Details;
            contract Filter = new();

            description: Provides the search operation.
            [System.Obsolete]
            contract ISearchService
            Find;

            data FindResponse
            """);
        var compilation = CreateCompilation($$"""
            namespace {{SurveyNamespace}};
            public class data { }
            public class contract { }
            """);
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics);

        Assert.Empty(diagnostics);
        Assert.Empty(generated.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var request = generated.GetTypeByMetadataName($"{SurveyNamespace}.FindRequest");
        Assert.Equal("data", Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(request.GetMembers("Details"))).Type.Name);
        Assert.Equal("contract", Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(request.GetMembers("Filter"))).Type.Name);
        var service = generated.GetTypeByMetadataName($"{SurveyNamespace}.ISearchService");
        Assert.Single(service.GetMembers("Find"));
        Assert.Contains(service.GetAttributes(), attribute => attribute.AttributeClass.Name == "ObsoleteAttribute");
        Assert.Contains(service.GetAttributes(), attribute => attribute.AttributeClass.Name == "DescriptionAttribute" && (string)attribute.ConstructorArguments[0].Value == "Provides the search operation.");
    }

    [Fact]
    public void GeneratesStandaloneDataInTheProjectNamespace()
    {
        var input = new ContractText("Requests.codecontract", "data PingRequest { int Sequence; @optional Custom; }\ndata optional { }");
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);

        Assert.Empty(diagnostics);
        Assert.Empty(generated.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var request = generated.GetTypeByMetadataName($"{SurveyNamespace}.PingRequest");
        Assert.Equal(SpecialType.System_Int32, Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(request.GetMembers("Sequence"))).Type.SpecialType);
        var customType = generated.GetTypeByMetadataName($"{SurveyNamespace}.optional");
        Assert.NotNull(customType);
        var custom = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(request.GetMembers("Custom")));
        Assert.Equal(customType, custom.Type, SymbolEqualityComparer.Default);
    }

    [Theory]
    [InlineData("data Request { int Value = ; }", ";")]
    [InlineData("data Request { int Value = 1 }", "}")]
    [InlineData("data Request { string Value }", "}")]
    [InlineData("data Request { [DataMember] optional string Value; }", "optional")]
    [InlineData("data Request { int Value = ''; }", "''")]
    [InlineData("data Request { string Value = '' + \"\"; }", "''")]
    [InlineData("data Request { int Value;\ndata Next", "data")]
    [InlineData("data Request\n}", "}")]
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
    public void ConstructsNestedDataClassesAndHonorsNullableAndExplicitDefaults()
    {
        var customer = new ContractText("Customer.codecontract", """
            data CustomerInformation
            AddressInformation Address;
            AddressInformation? BackupAddress;
            AddressInformation BillingAddress = null;
            AddressInformation CustomAddress = new() { Street = "Provided" };
            global::Postal.DeliveryInstructions Instructions;
            AddressInformation[] PreviousAddresses;
            """);
        var address = new ContractText("Address.codecontract", """
            data AddressInformation
            Street = '';
            CustomerInformation? Owner;
            """);
        var shipping = new ContractText("Delivery.codecontract", "namespace Postal\ndata DeliveryInstructions { }");
        CreateDriver(customer, SurveyNamespace, address, shipping).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        var result = generated.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var customerType = assembly.GetType($"{SurveyNamespace}.CustomerInformation");
        var instance = Activator.CreateInstance(customerType);
        var defaultAddress = customerType.GetProperty("Address").GetValue(instance);
        Assert.NotNull(defaultAddress);
        Assert.Equal(string.Empty, defaultAddress.GetType().GetProperty("Street").GetValue(defaultAddress));
        Assert.Null(defaultAddress.GetType().GetProperty("Owner").GetValue(defaultAddress));
        Assert.Null(customerType.GetProperty("BackupAddress").GetValue(instance));
        Assert.NotSame(defaultAddress, customerType.GetProperty("Address").GetValue(Activator.CreateInstance(customerType)));
        Assert.Null(customerType.GetProperty("BillingAddress").GetValue(instance));
        Assert.Empty(Assert.IsAssignableFrom<System.Collections.IEnumerable>(customerType.GetProperty("PreviousAddresses").GetValue(instance)));
        var customAddress = customerType.GetProperty("CustomAddress").GetValue(instance);
        Assert.Equal("Provided", customAddress.GetType().GetProperty("Street").GetValue(customAddress));
        Assert.IsType(assembly.GetType("Postal.DeliveryInstructions"), customerType.GetProperty("Instructions").GetValue(instance));
    }

    [Theory]
    [InlineData("Name;", "string.Empty")]
    [InlineData("string Name;", "string.Empty")]
    [InlineData("global::System.String Name;", "string.Empty")]
    [InlineData("id Name;", "global::System.Guid.Empty")]
    [InlineData("guid Name;", "global::System.Guid.Empty")]
    [InlineData("System.Guid Name;", "global::System.Guid.Empty")]
    [InlineData("sbyte Name;", "0")]
    [InlineData("byte Name;", "0")]
    [InlineData("short Name;", "0")]
    [InlineData("ushort Name;", "0")]
    [InlineData("int Name;", "0")]
    [InlineData("uint Name;", "0")]
    [InlineData("long Name;", "0")]
    [InlineData("ulong Name;", "0")]
    [InlineData("nint Name;", "0")]
    [InlineData("nuint Name;", "0")]
    [InlineData("float Name;", "0f")]
    [InlineData("double Name;", "0d")]
    [InlineData("decimal Name;", "0m")]
    [InlineData("global::System.Decimal Name;", "0m")]
    [InlineData("global::System.Half Name;", "default")]
    [InlineData("string? Name;", "null")]
    [InlineData("id? Name;", "null")]
    [InlineData("int? Name;", "null")]
    [InlineData("datetime? Name;", "null")]
    [InlineData("int[]? Name;", "null")]
    [InlineData("string?[] Name;", "[]")]
    [InlineData("string? Name = '';", "string.Empty")]
    [InlineData("id? Name = '';", "global::System.Guid.Empty")]
    [InlineData("int? Name = 42;", "42")]
    [InlineData("int[]? Name = [];", "[]")]
    public void EmitsImpliedDefaultsAndPreservesExplicitValues(string declaration, string expectedInitializer)
    {
        var input = new ContractText("Defaults.codecontract", $"data Request {{ {declaration} }}");
        var result = CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics).GetRunResult();

        Assert.Empty(diagnostics);
        Assert.DoesNotContain(generated.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var tree = Assert.Single(result.GeneratedTrees);
        Assert.Contains($"Name {{ get; set; }} = {expectedInitializer};", tree.GetText().ToString());
    }

    [Theory]
    [InlineData("int Name = MaxValue;", "int.MaxValue")]
    [InlineData("decimal Name = min;", "decimal.MinValue")]
    [InlineData("double Name = minvalue;", "double.MinValue")]
    [InlineData("float Name = mAx;", "float.MaxValue")]
    [InlineData("ulong Name = MAX;", "ulong.MaxValue")]
    [InlineData("nint Name = Min;", "nint.MinValue")]
    [InlineData("char Name = max;", "char.MaxValue")]
    [InlineData("datetime Name = min;", "global::System.DateTime.MinValue")]
    [InlineData("datetime Name = MaxValue;", "global::System.DateTime.MaxValue")]
    [InlineData("DateTime Name = DateTime.MaxValue;", "DateTime.MaxValue")]
    [InlineData("DateTimeOffset Name = MAXVALUE;", "DateTimeOffset.MaxValue")]
    [InlineData("DateOnly Name = max;", "DateOnly.MaxValue")]
    [InlineData("TimeOnly Name = min;", "TimeOnly.MinValue")]
    [InlineData("TimeSpan Name = min;", "TimeSpan.MinValue")]
    [InlineData("global::System.Int128 Name = max;", "global::System.Int128.MaxValue")]
    [InlineData("System.Half Name = max;", "System.Half.MaxValue")]
    [InlineData("System.Runtime.InteropServices.NFloat Name = max;", "System.Runtime.InteropServices.NFloat.MaxValue")]
    [InlineData("System.Data.SqlTypes.SqlDecimal Name = max;", "System.Data.SqlTypes.SqlDecimal.MaxValue")]
    [InlineData("int? Name = (/* lower bound */ MIN);", "(/* lower bound */ int.MinValue)")]
    [InlineData("int Name = int.MaxValue - 1;", "int.MaxValue - 1")]
    public void ConvertsBoundsOnStandardDataPropertyTypes(string declaration, string expectedInitializer)
    {
        var input = new ContractText("Limits.codecontract", $"data Limits {{ {declaration} }}");
        var compilation = CreateCompilation().AddReferences(MetadataReference.CreateFromFile(typeof(SqlDecimal).Assembly.Location));
        var result = CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics).GetRunResult();

        Assert.Empty(diagnostics);
        Assert.DoesNotContain(generated.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains($"Name {{ get; set; }} = {expectedInitializer};", Assert.Single(result.GeneratedTrees).GetText().ToString());
    }

    [Fact]
    public void ConvertsDateTimeDefaultsAndPreservesOtherInitializerExpressions()
    {
        var input = new ContractText("Dates.codecontract", """
            contract IClock
            {
                { datetime Date = tOdAy } GetClock({ datetime? StartedAt = UTCNOW });
            }

            data Dates : DateDefaults
            {
                datetime Local = Now;
                datetime Lowercase = now;
                DateTime Utc = UtcNow;
                System.DateTime ShortUtc = utcnow;
                global::System.DateTime? Day = (/* midnight */ today);
                datetime NextDay = DateTime.Today.AddDays(1);
                datetime Custom = @now;
                Mode Schedule = Now;
            }

            enum Mode { Now }
            """);
        var compilation = CreateCompilation($"using System; namespace {SurveyNamespace}; public class DateDefaults {{ protected static DateTime now = DateTime.MinValue; }}");
        var result = CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics).GetRunResult();

        Assert.Empty(diagnostics);
        Assert.DoesNotContain(generated.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var source = Assert.Single(result.GeneratedTrees).GetText().ToString();
        Assert.Contains("Local { get; set; } = global::System.DateTime.Now;", source);
        Assert.Contains("Lowercase { get; set; } = global::System.DateTime.Now;", source);
        Assert.Contains("Utc { get; set; } = global::System.DateTime.UtcNow;", source);
        Assert.Contains("ShortUtc { get; set; } = global::System.DateTime.UtcNow;", source);
        Assert.Contains("Day { get; set; } = (/* midnight */ global::System.DateTime.Today);", source);
        Assert.Matches(@"Date \{ get; set; \} = global::System\.DateTime\.Today\s*;", source);
        Assert.Matches(@"StartedAt \{ get; set; \} = global::System\.DateTime\.UtcNow\s*;", source);
        Assert.Contains("NextDay { get; set; } = DateTime.Today.AddDays(1);", source);
        Assert.Contains("Custom { get; set; } = @now;", source);
        Assert.Contains("Schedule { get; set; } = Mode.Now;", source);
    }

    [Fact]
    public void KeepsExistingIdentifierInitializersThatUseBoundNames()
    {
        var input = new ContractText("Limits.codecontract", """
            description: Describes the supported modes.
            enum Mode { MaxValue }

            description: Configures the limits.
            data Limits : Defaults
            {
                description: Identifies the mode.
                Mode Setting = MaxValue;

                description: Selects the inherited label.
                Label = min;

                description: Selects the inherited count.
                int Count = @MaxValue;
            }
            """);
        var compilation = CreateCompilation($$"""
            namespace {{SurveyNamespace}};
            public class Defaults
            {
                protected const string min = "Minimum";
                protected const int MaxValue = 10;
            }
            """);
        var result = CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics).GetRunResult();

        Assert.Empty(diagnostics);
        Assert.DoesNotContain(generated.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var source = Assert.Single(result.GeneratedTrees).GetText().ToString();
        Assert.Contains("Setting { get; set; } = Mode.MaxValue;", source);
        Assert.Contains("Label { get; set; } = min;", source);
        Assert.Contains("Count { get; set; } = @MaxValue;", source);
    }

    [Theory]
    [InlineData("string[] Name = null;", "System.Collections.Generic.List<string>")]
    [InlineData("string[]? Name = null;", "System.Collections.Generic.List<string>?")]
    [InlineData("Name = null;", "string")]
    [InlineData("string Name = (null);", "string")]
    [InlineData("string? Name = null;", "string?")]
    [InlineData("int? Name = null;", "int?")]
    [InlineData("global::System.Nullable<int> Name = null;", "int?")]
    [InlineData("id? Name = null;", "System.Guid?")]
    [InlineData("Name = \"null\";", "string")]
    public void PreservesDeclaredNullabilityWithExplicitInitializers(string declaration, string expectedType)
    {
        var input = new ContractText("Search.codecontract", $"data Request {{ {declaration} }}");
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);

        Assert.Empty(diagnostics);
        Assert.Empty(generated.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var request = generated.GetTypeByMetadataName($"{SurveyNamespace}.Request");
        var property = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(request.GetMembers("Name")));
        Assert.Equal(expectedType, property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat
            .WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted)
            .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier)));
        var member = Assert.Single(property.GetAttributes(), attribute => attribute.AttributeClass.Name == "DataMemberAttribute");
        Assert.True(Assert.IsType<bool>(Assert.Single(member.NamedArguments, argument => argument.Key == "IsRequired").Value.Value));
    }

    [Fact]
    public void GeneratesListPropertiesWithFreshDefaultsAndPreservesExplicitInitializers()
    {
        var input = new ContractText("Customers.codecontract", """
            data CustomerResponse : BaseServiceResponse
            CustomerInformation[] Customers;
            optional CustomerInformation[] ArchivedCustomers = null;
            CustomerInformation[] SelectedCustomers = [new() { Name = "Ada" }];
            uid[] CustomerIds;
            int[][] Groups;
            int[,] Grid;

            data CustomerInformation
            Name = '';
            CustomerInformation[] Contacts;
            """);
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        var result = generated.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var response = assembly.GetType($"{SurveyNamespace}.CustomerResponse");
        var customer = assembly.GetType($"{SurveyNamespace}.CustomerInformation");
        Assert.Equal(typeof(BaseServiceResponse), response.BaseType);
        var instance = Activator.CreateInstance(response);
        var customers = response.GetProperty("Customers");
        var customerList = typeof(List<>).MakeGenericType(customer);
        Assert.Equal(customerList, customers.PropertyType);
        Assert.True(customers.GetCustomAttribute<DataMemberAttribute>().IsRequired);
        var first = Assert.IsAssignableFrom<System.Collections.IList>(customers.GetValue(instance));
        var second = Assert.IsAssignableFrom<System.Collections.IList>(customers.GetValue(Activator.CreateInstance(response)));
        Assert.Empty(first);
        Assert.Empty(second);
        Assert.NotSame(first, second);
        Assert.Null(response.GetProperty("ArchivedCustomers").GetValue(instance));
        Assert.False(response.GetProperty("ArchivedCustomers").GetCustomAttribute<DataMemberAttribute>().IsRequired);

        var selected = Assert.Single(Assert.IsAssignableFrom<System.Collections.IList>(response.GetProperty("SelectedCustomers").GetValue(instance)).Cast<object>());
        Assert.Equal("Ada", customer.GetProperty("Name").GetValue(selected));
        Assert.Empty(Assert.IsAssignableFrom<System.Collections.IList>(customer.GetProperty("Contacts").GetValue(selected)));
        Assert.Empty(Assert.IsType<List<Guid>>(response.GetProperty("CustomerIds").GetValue(instance)));
        Assert.Empty(Assert.IsType<List<List<int>>>(response.GetProperty("Groups").GetValue(instance)));
        Assert.Equal(typeof(int[,]), response.GetProperty("Grid").PropertyType);
    }

    [Fact]
    public void PreservesByteArraysInDataAndInlineMessages()
    {
        var input = new ContractText("Files.codecontract", """
            contract IFiles
            {
                { byte[] Bytes = [4, 5] } Download({ byte[] Bytes });
            }

            data Payload
            {
                byte[] Bytes;
                byte[]? OptionalBytes;
                byte[] ExplicitNull = null;
                global::System.Byte[] Signature = [1, 2, 255];
                byte[][] Chunks;
                byte?[] NullableValues;
                sbyte[] SignedValues;
            }
            """);
        var run = CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics).GetRunResult();
        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        var result = generated.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var payload = assembly.GetType($"{SurveyNamespace}.Payload", throwOnError: true);
        var instance = Activator.CreateInstance(payload);
        Assert.Empty(Assert.IsType<byte[]>(payload.GetProperty("Bytes").GetValue(instance)));
        Assert.Contains("byte[]? OptionalBytes { get; set; } = null;", Assert.Single(run.GeneratedTrees).GetText().ToString());
        Assert.Null(payload.GetProperty("OptionalBytes").GetValue(instance));
        Assert.Null(payload.GetProperty("ExplicitNull").GetValue(instance));
        Assert.Empty(Assert.IsType<List<byte[]>>(payload.GetProperty("Chunks").GetValue(instance)));
        Assert.Empty(Assert.IsType<List<byte?>>(payload.GetProperty("NullableValues").GetValue(instance)));
        Assert.Empty(Assert.IsType<List<sbyte>>(payload.GetProperty("SignedValues").GetValue(instance)));

        var signature = Assert.IsType<byte[]>(payload.GetProperty("Signature").GetValue(instance));
        Assert.Equal([1, 2, 255], signature);
        Assert.Equal("AQL/", JsonSerializer.SerializeToElement(instance).GetProperty("Signature").GetString());

        var operation = assembly.GetType($"{SurveyNamespace}.IFiles", throwOnError: true).GetMethod("Download");
        var request = Assert.Single(operation.GetParameters()).ParameterType;
        var response = Assert.Single(operation.ReturnType.GetGenericArguments());
        Assert.Empty(Assert.IsType<byte[]>(request.GetProperty("Bytes").GetValue(Activator.CreateInstance(request))));
        Assert.Equal([4, 5], Assert.IsType<byte[]>(response.GetProperty("Bytes").GetValue(Activator.CreateInstance(response))));
    }

    [Fact]
    public void LeavesNullInitializersForNonNullableValueTypesToTheCSharpCompiler()
    {
        var input = new ContractText("Search.codecontract", "data Request { int Count = null; }");
        CreateDriver(input, SurveyNamespace).RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var generated, out var diagnostics);

        Assert.Empty(diagnostics);
        var error = Assert.Single(generated.GetDiagnostics(), item => item.Severity == DiagnosticSeverity.Error);
        Assert.Equal("CS0037", error.Id);
    }

    [Theory]
    [InlineData("data Address { Customer Owner; }", 2)]
    [InlineData("data Address { Customer Owner = new(); }", 1)]
    [InlineData("data Address : Customer { }", 1)]
    public void ReportsRecursiveConstructionAtImplicitProperties(string addressDeclaration, int expectedDiagnostics)
    {
        var customer = new ContractText("Customer.codecontract", "data Customer { Address Address; }");
        var address = new ContractText("Address.codecontract", addressDeclaration);
        var result = CreateDriver(customer, SurveyNamespace, address).RunGenerators(CreateCompilation()).GetRunResult();

        Assert.Equal(expectedDiagnostics, result.Diagnostics.Length);
        var diagnostic = Assert.Single(result.Diagnostics, item => item.Location.GetLineSpan().Path == customer.Path);
        Assert.Equal("CODESVC002", diagnostic.Id);
        Assert.Equal("Address", customer.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.Contains("explicitly to null", diagnostic.GetMessage());
    }

    [Fact]
    public void ReusesDataDefaultDecisionsWhenOnlyDocumentationChanges()
    {
        var customer = new ContractText("Customer.codecontract", "data Customer { Address Address; }");
        var address = new ContractText("Address.codecontract", "data Address { }");
        var driver = CreateDriver(customer, SurveyNamespace, address).RunGenerators(CreateCompilation());
        var updatedAddress = new ContractText(address.Path, "description: A mailing address.\ndata Address { }");

        var result = driver.ReplaceAdditionalText(address, updatedAddress).RunGenerators(CreateCompilation()).GetRunResult();
        var defaults = Assert.Single(Assert.Single(result.Results).TrackedSteps["DataClassDefaults"]);

        Assert.Equal(IncrementalStepRunReason.Unchanged, Assert.Single(defaults.Outputs).Reason);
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

    [Theory]
    [InlineData("contract ITest {\n    Fetch;\n}", 1)]
    [InlineData("data Item {\n    MissingType Value;\n}", 1)]
    [InlineData("data Item : MissingType { }", 0)]
    [InlineData("contract ITest {\n    { MissingType Value } Fetch({ });\n}", 1)]
    public void MapsGeneratedTypeErrorsBackToProjectContracts(string text, int line)
    {
        var file = new ContractText("/contracts/Views/Test File.codecontract", text);
        var driver = CreateDriver(file, SurveyNamespace).WithUpdatedAnalyzerConfigOptions(new ProjectOptionsProvider(SurveyNamespace, "/contracts/"));
        driver.RunGeneratorsAndUpdateCompilation(CreateCompilation(), out var compilation, out var errors);
        Assert.Empty(errors);
        var diagnostics = compilation.GetDiagnostics().Where(d => d.Id == "CS0246").ToArray();
        Assert.NotEmpty(diagnostics);
        foreach (var diagnostic in diagnostics)
        {
            Assert.EndsWith(".g.cs", diagnostic.Location.GetLineSpan().Path);
            var mapped = diagnostic.Location.GetMappedLineSpan();
            Assert.Equal(file.Path, mapped.Path);
            Assert.Equal(line, mapped.StartLinePosition.Line);
        }
    }

    private static GeneratorDriver CreateDriver(ContractText input, string rootNamespace, params ContractText[] otherInputs) =>
        CSharpGeneratorDriver.Create(
            generators: [new ContractGenerator().AsSourceGenerator()],
            additionalTexts: [input, .. otherInputs],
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

    private sealed class ProjectOptionsProvider(string rootNamespace, string projectDirectory = null) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new ProjectOptions(rootNamespace, projectDirectory);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
    }

    private sealed class ProjectOptions(string rootNamespace, string projectDirectory) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value)
        {
            value = key switch
            {
                "build_property.RootNamespace" => rootNamespace,
                "build_property.ProjectDir" => projectDirectory,
                _ => null
            };
            return value != null;
        }
    }
}
