const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { join } = require("node:path");
const { test } = require("node:test");
const { runInNewContext } = require("node:vm");
const hljs = require("highlight.js/lib/core");
const codeContract = require("./codecontract");

hljs.debugMode();
hljs.registerLanguage("codecontract", codeContract);

function highlight(source) {
  const result = hljs.highlight(source, { language: "codecontract", ignoreIllegals: false });
  assert.equal(result.illegal, false);
  return result.value;
}

test("highlights the sample contract and its shorthand and typed operations", () => {
  const sample = readFileSync(join(__dirname, "../../../Sample.Contracts/ISampleDslService.codecontract"), "utf8");
  const html = highlight(sample);
  assert.match(html, /<span class="hljs-title class_">ISampleDslService<\/span>/);
  assert.match(html, /<span class="hljs-keyword">&gt;<\/span><span class="hljs-title function_">Ping<\/span>\(\);/);
  assert.match(html, /<span class="hljs-title function_">GetCustomers<\/span>;/);
  assert.match(html, /<span class="hljs-title function_">SaveCustomer<\/span>\(<span class="hljs-type">CustomerInformation<\/span>\)/);
  assert.match(highlight("contract ICustomers { CustomerResponse PutCustomer(CustomerRequest); }"),
    /<span class="hljs-type">CustomerResponse<\/span> <span class="hljs-title function_">PutCustomer<\/span>\(<span class="hljs-type">CustomerRequest<\/span>\)/);
  assert.match(html, /<span class="hljs-comment">-- synchronous!<\/span>/);
  assert.match(html, /a --simulated-- health response with a fixed build <span class="hljs-code">`version`<\/span>/);
  assert.match(html, /<span class="hljs-title function_">DeleteCustomer<\/span>;[\s\S]*<span class="hljs-title class_">SampleCustomerSearchCriteria<\/span>/);
});

test("highlights case-insensitive REST keywords and ordinary attributes", () => {
  const verbs = [
    "Post", "Get", "Put", "Delete", "Head", "Trace", "Search", "Connect", "PropFind", "PropPatch",
    "Patch", "Mkcol", "Copy", "Move", "Lock", "Unlock", "Options", "PostOrPut",
  ];
  const spellings = verbs.map((verb, index) => index % 2 === 0 ? verb.toUpperCase() : verb);
  const operations = spellings.map((verb, index) => verb + " Operation" + index + ";");
  const source = [
    "namespace Sample.Contracts",
    "[StandardExceptionHandling]",
    "contract ITest {",
    ...operations,
    "get();",
    "[Get] Find();",
    '[Rest(Method = RestMethods.Get, Name = "https://example.test/a--b")] sync Ping(); // ordinary comment',
    String.raw`[Obsolete(@"A ""quoted"" // phrase with \\")] async Load(); \\ backslash comment`,
    "}",
  ].join("\n");
  const html = highlight(source);
  for (const verb of spellings) assert.ok(html.includes('<span class="hljs-keyword">' + verb + "</span>"));
  assert.match(html, /<span class="hljs-title function_">get<\/span>\(\)/);
  assert.match(html, /<span class="hljs-title">Get<\/span>\]/);
  assert.match(html, /<span class="hljs-keyword">namespace<\/span> <span class="hljs-title">Sample\.Contracts<\/span>/);
  assert.match(html, /<span class="hljs-title">StandardExceptionHandling<\/span>/);
  assert.match(html, /<span class="hljs-type">RestMethods<\/span>\.<span class="hljs-literal">Get<\/span>/);
  assert.match(html, /<span class="hljs-string">&quot;https:\/\/example\.test\/a--b&quot;<\/span>/);
  assert.match(html, /<span class="hljs-string">@&quot;A &quot;&quot;quoted&quot;&quot; \/\/ phrase with \\\\&quot;<\/span>/);
  assert.match(html, /<span class="hljs-keyword">sync<\/span>/);
  assert.match(html, /<span class="hljs-keyword">async<\/span>/);
  assert.match(html, /<span class="hljs-comment">\/\/ ordinary comment<\/span>/);
  assert.match(html, /<span class="hljs-comment">\\\\ backslash comment<\/span>/);
});

test("keeps comment markers within documentation and resumes highlighting at the next declaration", () => {
  const source = [
    "contract ITest",
    "description: |",
    "  summary: **Literal** text -- still documentation.",
    "",
    "  // More literal text.",
    "externalDocumentation:",
    "  description:",
    String.raw`    Guide \\ reference`,
    "  url: https://example.test/a--b",
    "get Lookup;",
    "description:",
    "  Inline examples can include //.",
    "  summary: Begins a different field",
    "Fetch();",
    "-- Final comment",
  ].join("\r\n");
  const html = highlight(source);
  assert.match(html, /<span class="hljs-operator">\|<\/span>/);
  assert.match(html, /summary: <span class="hljs-strong">\*\*Literal\*\*<\/span> text -- still documentation/);
  assert.match(html, /<span class="hljs-link">https:\/\/example\.test\/a--b<\/span>/);
  assert.match(html, /<span class="hljs-attr">summary<\/span>: Begins a different field/);
  assert.match(html, /<span class="hljs-title function_">Lookup<\/span>/);
  assert.match(html, /<span class="hljs-title function_">Fetch<\/span>/);
  assert.deepEqual(html.match(/<span class="hljs-comment">[^<]+<\/span>/g), ['<span class="hljs-comment">-- Final comment</span>']);
});

test("registers as codecontract when loaded as a browser script", () => {
  const browserHighlighter = hljs.newInstance();
  runInNewContext(readFileSync(require.resolve("./codecontract"), "utf8"), { hljs: browserHighlighter });
  const result = browserHighlighter.highlight("contract ITest\nPing;", { language: "codecontract" });
  assert.match(result.value, /<span class="hljs-title function_">Ping<\/span>/);
});

test("highlights data classes, properties, and default values without changing operation highlighting", () => {
  const source = [
    "data SurveyResponse : BaseServiceResponse",
    "{",
    "  description: The name shown on the --survey-- list.",
    '  optional string? Search = "https://example.test/--"; -- field comment',
    "  global::System.Collections.Generic.List<int> Codes = new() { 1, 2 };",
    "  required int Count;",
    "  @optional CompatibilityType;",
    "}",
    "data Paging -- standalone class",
    "{ int PageSize = 50; }",
    "contract ISurvey { SurveyResponse GetSurvey; }",
  ].join("\n");
  const html = highlight(source);
  assert.match(html, /<span class="hljs-keyword">data<\/span> <span class="hljs-title class_">SurveyResponse<\/span> : <span class="hljs-type">BaseServiceResponse<\/span>/);
  assert.match(html, /<span class="hljs-attr">description<\/span>: The name shown on the --survey-- list\./);
  assert.match(html, /<span class="hljs-keyword">optional<\/span> <span class="hljs-type">string\?<\/span> <span class="hljs-property">Search<\/span>/);
  assert.match(html, /<span class="hljs-string">&quot;https:\/\/example\.test\/--&quot;<\/span>/);
  assert.match(html, /<span class="hljs-comment">-- field comment<\/span>/);
  assert.match(html, /<span class="hljs-type">global::System\.Collections\.Generic\.List&lt;int&gt;<\/span> <span class="hljs-property">Codes<\/span>/);
  assert.match(html, /<span class="hljs-keyword">required<\/span> <span class="hljs-type">int<\/span> <span class="hljs-property">Count<\/span>;/);
  assert.match(html, /<span class="hljs-type">@optional<\/span> <span class="hljs-property">CompatibilityType<\/span>;/);
  assert.match(html, /<span class="hljs-title class_">Paging<\/span> <span class="hljs-comment">-- standalone class<\/span>/);
  assert.match(html, /<span class="hljs-title function_">GetSurvey<\/span>;/);
});

test("highlights consecutive brace-free data and contract declarations", () => {
  const html = highlight([
    "data FindRequest",
    'optional Search = "data is just a string here";',
    'required Title = "Report";',
    "Name = '';",
    "Guid CustomerId = ''; -- empty identifier",
    "char Separator = '|';",
    'Notes;',
    "data Details;",
    "data EmptyRequest",
    "contract ISearch",
    "get Find;",
    "data FindResponse : BaseServiceResponse",
    "required int Count = 0;",
  ].join("\n"));
  for (const name of ["FindRequest", "EmptyRequest", "ISearch", "FindResponse"]) {
    assert.ok(html.includes(`<span class="hljs-title class_">${name}</span>`));
  }
  assert.match(html, /<span class="hljs-type">data<\/span> <span class="hljs-property">Details<\/span>;/);
  assert.match(html, /<span class="hljs-keyword">optional<\/span> <span class="hljs-property">Search<\/span> = /);
  assert.match(html, /<span class="hljs-keyword">required<\/span> <span class="hljs-property">Title<\/span> = /);
  assert.match(html, /<span class="hljs-property">Name<\/span> = <span class="hljs-literal">&#x27;&#x27;<\/span>/);
  assert.match(html, /<span class="hljs-type">Guid<\/span> <span class="hljs-property">CustomerId<\/span> = <span class="hljs-literal">&#x27;&#x27;<\/span>/);
  assert.match(html, /<span class="hljs-property">Separator<\/span> = <span class="hljs-string">&#x27;\|&#x27;<\/span>/);
  assert.match(html, /<span class="hljs-property">Notes<\/span>;/);
  assert.match(html, /<span class="hljs-keyword">get<\/span> <span class="hljs-title function_">Find<\/span>;/);
  assert.match(html, /<span class="hljs-property">Count<\/span> = <span class="hljs-number">0<\/span>;/);
});

test("highlights every GUID alias as a property type", () => {
  const aliases = ["Guid", "guid", "uid", "id"];
  const html = highlight(["data Identifiers", ...aliases.map((alias, index) => `${alias} Identifier${index} = '';`), "id = '';"].join("\n"));
  for (const [index, alias] of aliases.entries()) {
    assert.ok(html.includes(`<span class="hljs-type">${alias}</span> <span class="hljs-property">Identifier${index}</span>`));
  }
  assert.match(html, /<span class="hljs-property">id<\/span> = /);
});

test("highlights Boolean and DateTime aliases in data properties", () => {
  const html = highlight("data Schedule\n{\n  boolean Enabled;\n  bit[] Flags;\n  optional datetime? EndsAt = null;\n}");
  assert.match(html, /<span class="hljs-type">boolean<\/span> <span class="hljs-property">Enabled<\/span>/);
  assert.match(html, /<span class="hljs-type">bit\[\]<\/span> <span class="hljs-property">Flags<\/span>/);
  assert.match(html, /<span class="hljs-type">datetime\?<\/span> <span class="hljs-property">EndsAt<\/span>/);
});

test("highlights named inline request types, property documentation, and comma-separated members", () => {
  const source = [
    "contract ISurveys {",
    "  GetSurvey(",
    "    summary: Identifies a survey.",
    "    [DataContract]",
    "    SurveySelection : BaseRequest {",
    "      description: The **survey** to load.",
    "      inline id SurveyId, optional id VersionId,",
    '      string[] Tags = ["one", "two"],',
    "      optional Search",
    "    });",
    "    Lookup({ optional Name });",
    "    Fetch();",
    "}",
  ].join("\n");
  const html = highlight(source);
  assert.match(html, /<span class="hljs-title class_">SurveySelection<\/span> : <span class="hljs-type">BaseRequest<\/span>/);
  assert.match(html, /<span class="hljs-attr">description<\/span>: The <span class="hljs-strong">\*\*survey\*\*<\/span>/);
  for (const name of ["SurveyId", "VersionId", "Tags", "Search", "Name"]) {
    assert.ok(html.includes('<span class="hljs-property">' + name + "</span>"));
  }
  assert.match(html, /<span class="hljs-title function_">Fetch<\/span>\(\)/);
});

test("highlights inline responses before operations and keeps their request properties separate", () => {
  const source = [
    "contract ICustomers {",
    "  { id CustomerId, FirstName, LastName } GetCustomer({ inline id RequestId });",
    "  (",
    "    description: A customer record.",
    "    [DataContract]",
    "    CustomerResult : BaseResponse {",
    "      description: The display name.",
    "      DisplayName",
    "    }",
    "  ) Lookup({ Name });",
    "  Fetch();",
    "}",
  ].join("\n");
  const html = highlight(source);
  for (const name of ["CustomerId", "FirstName", "LastName", "RequestId", "DisplayName", "Name"]) {
    assert.ok(html.includes('<span class="hljs-property">' + name + "</span>"), name);
  }
  assert.match(html, /<span class="hljs-title class_">CustomerResult<\/span> : <span class="hljs-type">BaseResponse<\/span>/);
  for (const name of ["GetCustomer", "Lookup", "Fetch"]) {
    assert.ok(html.includes('<span class="hljs-title function_">' + name + "</span>"), name);
  }
  assert.match(highlight("contract ICustomers\n{ Name } GetCustomer();"), /<span class="hljs-property">Name<\/span>/);
});

test("highlights base types after both inline message bodies", () => {
  const html = highlight("contract ICustomers\n{ Name } : BaseResponse GetCustomer({ inline id Id } : BaseRequest);");
  assert.match(html, /<span class="hljs-property">Name<\/span> } : <span class="hljs-type">BaseResponse<\/span> <span class="hljs-title function_">GetCustomer<\/span>/);
  assert.match(html, /<span class="hljs-property">Id<\/span> } : <span class="hljs-type">BaseRequest<\/span>\)/);
});

test("highlights version modifiers with standalone and inline properties", () => {
  const html = highlight("data GetSurveyRequest { v1.0.1 named id VersionId; v1.2.3 Search; }\ncontract ISurveys { { v2.0.0 Name } GetSurvey({ named v1.0.1 id RevisionId }); }");
  assert.equal((html.match(/<span class="hljs-keyword">v1\.0\.1<\/span>/g) ?? []).length, 2);
  assert.match(html, /<span class="hljs-keyword">v1\.2\.3<\/span> <span class="hljs-property">Search<\/span>/);
  assert.match(html, /<span class="hljs-keyword">v2\.0\.0<\/span> <span class="hljs-property">Name<\/span>/);
  assert.match(html, /<span class="hljs-type">id<\/span> <span class="hljs-property">VersionId<\/span>/);
});

test("highlights REST URL modifiers and inline positions", () => {
  const html = highlight("data Request\n{\n  optional named int Offset;\n  named optional Query;\n  inline Search;\n  inline(1) required SurveyStatus Status;\n  named;\n}");
  assert.match(html, /hljs-keyword">optional<\/span> <span class="hljs-keyword">named<\/span> <span class="hljs-type">int<\/span>/);
  assert.match(html, /hljs-keyword">named<\/span> <span class="hljs-keyword">optional<\/span> <span class="hljs-property">Query<\/span>/);
  assert.match(html, /hljs-keyword">inline<\/span> <span class="hljs-property">Search<\/span>/);
  assert.match(html, /hljs-keyword">inline<\/span>\(<span class="hljs-number">1<\/span>\)/);
  assert.match(html, /hljs-property">named<\/span>;/);
});

test("highlights bare bounds in data property initializers", () => {
  const html = highlight("data Limits\n{\n  datetime StartDate = min;\n  datetime EndDate = MaXvAlUe;\n  int Count = int.MaxValue;\n}");
  assert.match(html, /<span class="hljs-literal">min<\/span>/);
  assert.match(html, /<span class="hljs-literal">MaXvAlUe<\/span>/);
  assert.doesNotMatch(html, /<span class="hljs-literal">MaxValue<\/span>/);
});

test("highlights current-date defaults on DateTime properties", () => {
  const html = highlight("data Dates { datetime Local = Now; global::System.DateTime? Day = (tOdAy); Mode Mode = Now; }\n" +
    "contract IClock { { DateTime Day = TODAY } GetClock({ datetime Utc = utcNOW }); }");
  for (const value of ["Now", "tOdAy", "TODAY", "utcNOW"])
    assert.match(html, new RegExp('<span class="hljs-literal">' + value + '</span>'));
  assert.match(html, /<span class="hljs-variable constant_">Now<\/span>/);
});

test("highlights enum member front matter without consuming following members", () => {
  const html = highlight([
    "enum ProductNameRoles {",
    "  summary: Read access.",
    "  description: |",
    "    Can view **product** details and a `}`.",
    "  [Description(\"Explicit description.\")]",
    "  ReadOnly = 1,",
    "  description: Can fully edit the product.",
    "  ReadWrite",
    "}",
  ].join("\n"));
  assert.match(html, /<span class="hljs-attr">summary<\/span>/);
  assert.equal((html.match(/<span class="hljs-attr">description<\/span>/g) ?? []).length, 2);
  assert.match(html, /<span class="hljs-strong">\*\*product\*\*<\/span>/);
  assert.match(html, /<span class="hljs-variable constant_">ReadOnly<\/span>/);
  assert.match(html, /<span class="hljs-number">1<\/span>/);
  assert.match(html, /<span class="hljs-variable constant_">ReadWrite<\/span>/);
});

test("highlights enum declarations, member values, and their boundary with data classes", () => {
  const html = highlight([
    "data Request",
    "SurveyStatus Status = Draft;",
    "[System.Flags]",
    "enum SurveyStatus : ushort",
    "{",
    "  None,",
    "  [System.Obsolete] Draft = 1 << 2, -- old name",
    "  Published = 0x10,",
    "}",
    "data Response",
  ].join("\n"));
  assert.match(html, /<span class="hljs-keyword">enum<\/span> <span class="hljs-title class_">SurveyStatus<\/span> : <span class="hljs-type">ushort<\/span>/);
  assert.match(html, /<span class="hljs-property">Status<\/span> = <span class="hljs-variable constant_">Draft<\/span>;/);
  assert.match(html, /<span class="hljs-variable constant_">None<\/span>,/);
  assert.match(html, /<span class="hljs-variable constant_">Draft<\/span> = <span class="hljs-number">1<\/span> &lt;&lt; <span class="hljs-number">2<\/span>,/);
  assert.match(html, /<span class="hljs-comment">-- old name<\/span>/);
  assert.match(html, /<span class="hljs-title class_">Response<\/span>/);
});

test("highlights nested data properties with implied and null defaults", () => {
  const html = highlight("data CustomerInformation\nAddressInformation Address;\noptional AddressInformation BillingAddress = null;");
  assert.match(html, /<span class="hljs-type">AddressInformation<\/span> <span class="hljs-property">Address<\/span>;/);
  assert.match(html, /<span class="hljs-type">AddressInformation<\/span> <span class="hljs-property">BillingAddress<\/span> = <span class="hljs-literal">null<\/span>/);
});

test("highlights list property types and their default expressions", () => {
  const html = highlight("data Response\nCustomerInformation[] Customers;\noptional CustomerInformation[]? Archived = null;\nint[][] Groups = [];\nbyte[] Bytes;");
  assert.match(html, /<span class="hljs-type">byte\[\]<\/span> <span class="hljs-property">Bytes<\/span>/);
  assert.match(html, /<span class="hljs-type">CustomerInformation\[\]<\/span> <span class="hljs-property">Customers<\/span>;/);
  assert.match(html, /<span class="hljs-type">CustomerInformation\[\]\?<\/span> <span class="hljs-property">Archived<\/span> = <span class="hljs-literal">null<\/span>/);
  assert.match(html, /<span class="hljs-type">int\[\]\[\]<\/span> <span class="hljs-property">Groups<\/span> = \[\];/);
});

test("highlights C# using directives and following declarations", () => {
  const html = highlight("using System;\nusing Alias = Sample.Contracts.Customer;\nnamespace Sample.Contracts\nusing static System.Math;\ndata Request { }");
  assert.match(html, /<span class="hljs-keyword">using<\/span> <span class="hljs-title">System<\/span>;/);
  assert.match(html, /<span class="hljs-keyword">using<\/span> <span class="hljs-attr">Alias<\/span> = <span class="hljs-title">Sample\.Contracts\.Customer<\/span>;/);
  assert.match(html, /<span class="hljs-keyword">using<\/span> <span class="hljs-keyword">static<\/span> <span class="hljs-title">System\.Math<\/span>;/);
  assert.match(html, /<span class="hljs-keyword">data<\/span> <span class="hljs-title class_">Request<\/span>/);
});
