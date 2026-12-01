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
  assert.match(html, /<span class="hljs-type">GetCustomersResponse<\/span> <span class="hljs-title function_">PutCustomer<\/span>\(<span class="hljs-type">GetCustomersRequest<\/span>\)/);
  assert.match(html, /<span class="hljs-comment">-- synchronous!<\/span>/);
  assert.match(html, /the --running-- build <span class="hljs-code">`version`<\/span>/);
});

test("highlights every REST shortcut case-insensitively and colors ordinary attributes", () => {
  const verbs = [
    "Post", "Get", "Put", "Delete", "Head", "Trace", "Search", "Connect", "PropFind", "PropPatch",
    "Patch", "Mkcol", "Copy", "Move", "Lock", "Unlock", "Options", "PostOrPut",
  ];
  const operations = verbs.map((verb, index) => `[${verb.toUpperCase()}] Operation${index};`);
  const source = [
    "namespace Sample.Contracts",
    "[StandardExceptionHandling]",
    "contract ITest {",
    ...operations,
    '[Rest(Method = RestMethods.Get, Name = "https://example.test/a--b")] sync Ping(); // ordinary comment',
    String.raw`[Obsolete(@"A ""quoted"" // phrase with \\")] async Load(); \\ backslash comment`,
    "}",
  ].join("\n");
  const html = highlight(source);
  for (const verb of verbs) assert.ok(html.includes(`<span class="hljs-literal">${verb.toUpperCase()}</span>`));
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
    "[Get] Lookup;",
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
    "  [DataMember(IsRequired = false)]",
    '  string? Search = "https://example.test/--"; -- field comment',
    "  global::System.Collections.Generic.List<int> Codes = new() { 1, 2 };",
    "  int Count;",
    "}",
    "contract ISurvey { SurveyResponse GetSurvey; }",
  ].join("\n");
  const html = highlight(source);
  assert.match(html, /<span class="hljs-keyword">data<\/span> <span class="hljs-title class_">SurveyResponse<\/span> : <span class="hljs-type">BaseServiceResponse<\/span>/);
  assert.match(html, /<span class="hljs-attr">description<\/span>: The name shown on the --survey-- list\./);
  assert.match(html, /<span class="hljs-title">DataMember<\/span>/);
  assert.match(html, /<span class="hljs-type">string\?<\/span> <span class="hljs-property">Search<\/span>/);
  assert.match(html, /<span class="hljs-string">&quot;https:\/\/example\.test\/--&quot;<\/span>/);
  assert.match(html, /<span class="hljs-comment">-- field comment<\/span>/);
  assert.match(html, /<span class="hljs-type">global::System\.Collections\.Generic\.List&lt;int&gt;<\/span> <span class="hljs-property">Codes<\/span>/);
  assert.match(html, /<span class="hljs-property">Count<\/span>;/);
  assert.match(html, /<span class="hljs-title function_">GetSurvey<\/span>;/);
});
