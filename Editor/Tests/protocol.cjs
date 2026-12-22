const assert = require('node:assert/strict')
const { test } = require('node:test')
const path = require('node:path')
const Rpc = require('../VSCode/rpc')
const dll = path.resolve(__dirname, '../LanguageServer/bin/Release/net10.0/CODE.Framework.Services.Dsl.LanguageServer.dll')

test('fragmented and joined UTF-8 responses', () => {
    const rpc = Object.create(Rpc.prototype)
    rpc.buffer = Buffer.alloc(0)
    const messages = []
    const body = JSON.stringify({ method: 'note', params: 'é🌎' })
    const frame = Buffer.from('Content-Length: ' + Buffer.byteLength(body) + '\r\n\r\n' + body)
    const receive = (_, value) => messages.push(value)
    rpc.consume(frame.subarray(0, -4), receive)
    rpc.consume(Buffer.concat([frame.subarray(-4), frame]), receive)
    assert.deepEqual(messages, ['é🌎', 'é🌎'])
})

test('startup, cancellation and shutdown', { timeout: 15000 }, async t => {
    let closed
    const exit = new Promise(resolve => { closed = resolve })
    const rpc = new Rpc(dll, () => {}, closed, () => {})
    t.after(() => rpc.child.kill())
    await assert.rejects(rpc.request('before', {}), /not running/)
    const init = await rpc.request('initialize', { rootUri: null, capabilities: {} })
    assert.ok(init.capabilities.textDocumentSync)
    rpc.send('initialized', {})
    let cancel
    const pending = rpc.request('unknown', {}, { onCancellationRequested: callback => { cancel = callback } })
    cancel()
    assert.equal(await pending, undefined)
    await assert.rejects(rpc.request('unknown', {}), /Unknown method/)
    await rpc.stop()
    await exit
    assert.equal(rpc.child.exitCode, 0)
})

const { pathToFileURL } = require('node:url')
const uri = name => pathToFileURL(path.join(__dirname, name + '.codecontract')).href
const open = (rpc, name, text) => rpc.send('textDocument/didOpen', { textDocument: { uri: uri(name), version: 1, text } })
const change = (rpc, name, version, text) => rpc.send('textDocument/didChange', { textDocument: { uri: uri(name), version }, contentChanges: [{ text }] })

async function session(t, notify = () => {}) {
    const rpc = new Rpc(dll, notify, () => {}, () => {})
    t.after(() => rpc.stop())
    await rpc.request('initialize', { capabilities: {} })
    rpc.send('initialized', {})
    return rpc
}

test('unsaved cross-file cycles, syntax errors and stale edits', { timeout: 10000 }, async t => {
    let accept
    const rpc = await session(t, (method, report) => {
        if (method === 'textDocument/publishDiagnostics' && report.uri === uri('Customer')) accept(report)
    })
    const next = () => new Promise(resolve => { accept = resolve })
    open(rpc, 'Customer', 'data Customer {\r\n    Address Address;\r\n}')
    open(rpc, 'Address', 'data Address { Customer Owner; }')
    const [cycle] = (await next()).diagnostics
    assert.equal(cycle.code, 'CODESVC002')
    assert.deepEqual(cycle.range.start, { line: 1, character: 12 })
    change(rpc, 'Address', 2, 'data Address { Customer Owner = null; }')
    assert.deepEqual((await next()).diagnostics, [])
    change(rpc, 'Customer', 2, 'data Customer {')
    assert.equal((await next()).diagnostics[0].code, 'CODESVC001')
    change(rpc, 'Customer', 3, 'data Customer { }')
    change(rpc, 'Customer', 2, 'data Customer {')
    const result = await next()
    assert.equal(result.version, 3)
    assert.deepEqual(result.diagnostics, [])
    rpc.send('textDocument/didClose', { textDocument: { uri: uri('Customer') } })
    assert.deepEqual((await next()).diagnostics, [])
})

const query = (rpc, method, name, line, character, extra = {}) => rpc.request('textDocument/' + method,
    { textDocument: { uri: uri(name) }, position: { line, character }, ...extra })

test('aliases, qualified values and operation info', { timeout: 10000 }, async t => {
    const rpc = await session(t)
    open(rpc, 'Status', 'namespace Shared\nenum Status {\n description: Initial state\n Draft, Published\n}')
    const start = 'using State = Shared.Status;\ndata Survey {\n State? Status ='
    open(rpc, 'Survey', start + '\n}')
    const items = await query(rpc, 'completion', 'Survey', 2, 16)
    assert.deepEqual(items.map(i => i.label), ['Draft', 'Published'])
    assert.equal(items[0].documentation, 'Initial state')
    change(rpc, 'Survey', 2, start + ' State.\n}')
    assert.equal((await query(rpc, 'completion', 'Survey', 2, 23)).length, 2)
    open(rpc, 'Service', 'contract IService {\n GetCustomer;\n}')
    const result = await query(rpc, 'hover', 'Service', 1, 5)
    assert.match(result.contents.value, /Task<GetCustomerResponse> GetCustomer\(GetCustomerRequest request\)\nGET Customer/)
})

test('cross-file navigation, references and symbol ranges', { timeout: 10000 }, async t => {
    const rpc = await session(t)
    open(rpc, 'Kind', 'enum Kind { First, Second }')
    open(rpc, 'Data', 'data Item {\n Kind Value = Kind.Second;\n}')
    const definition = await query(rpc, 'definition', 'Data', 1, 21)
    assert.equal(definition.uri, uri('Kind'))
    assert.equal(definition.range.start.character, 19)
    const refs = await query(rpc, 'references', 'Kind', 0, 20, { context: { includeDeclaration: true } })
    assert.deepEqual(refs.map(r => r.uri), [uri('Kind'), uri('Data')])
    assert.equal((await rpc.request('workspace/symbol', { query: 'Item' }))[0].location.uri, uri('Data'))
    assert.equal((await query(rpc, 'documentSymbol', 'Data', 0, 0)).length, 2)
    assert.deepEqual(await query(rpc, 'foldingRange', 'Data', 0, 0), [{ startLine: 0, endLine: 2 }])
})

test('formatting preserves comments, expressions, ranges and idempotence', { timeout: 10000 }, async t => {
    const rpc = await session(t)
    const original = 'data   Item{\r\n-- keep this\r\nint   Count=1 + 2;\r\nName = "  a   b ";\r\n}'
    open(rpc, 'Format', original)
    const options = { tabSize: 2, insertSpaces: true }
    const params = { textDocument: { uri: uri('Format') }, options }
    const edits = await rpc.request('textDocument/formatting', params)
    assert.deepEqual(edits.map(e => e.newText), ['data Item {', '  int Count = 1 + 2;'])
    const range = { start: { line: 2, character: 0 }, end: { line: 3, character: 0 } }
    assert.deepEqual(await rpc.request('textDocument/rangeFormatting', { ...params, range }), [edits[1]])
    assert.deepEqual(await query(rpc, 'onTypeFormatting', 'Format', 2, 16, { options, ch: ';' }), [edits[1]])
    const lines = original.split('\r\n')
    for (const edit of edits) lines[edit.range.start.line] = edit.newText
    change(rpc, 'Format', 2, lines.join('\r\n'))
    assert.deepEqual(await rpc.request('textDocument/formatting', params), [])
    change(rpc, 'Format', 3, 'data   Item{')
    assert.deepEqual(await rpc.request('textDocument/formatting', params), [])
})

async function project(t, code, cs, setup) {
    const fs = require('node:fs')
    const parent = path.resolve(__dirname, '../obj')
    fs.mkdirSync(parent, { recursive: true })
    const dir = fs.mkdtempSync(path.join(parent, 'contracts-'))
    t.after(() => fs.rmSync(dir, { recursive: true, force: true }))
    fs.writeFileSync(path.join(dir, 'Contracts.csproj'), '<Project Sdk="Microsoft.NET.Sdk"/>')
    fs.writeFileSync(path.join(dir, 'Consumer.cs'), cs)
    setup?.(dir, fs)
    const editorUri = file => pathToFileURL(file).href.replace(/^file:\/\/\/([a-z]):/i, 'file:///$1%3A')
    const rootUri = editorUri(dir)
    const document = { uri: editorUri(path.join(dir, 'Service.codecontract')), version: 1 }
    const rpc = new Rpc(dll, () => {}, () => {}, () => {})
    t.after(() => rpc.stop())
    await rpc.request('initialize', { workspaceFolders: [{ uri: rootUri }], initializationOptions: { trusted: true } })
    rpc.send('initialized', {})
    rpc.send('textDocument/didOpen', { textDocument: { ...document, text: code } })
    const ask = (method, line, character, extra) => rpc.request('textDocument/' + method, { textDocument: document, position: { line, character }, ...extra })
    return Object.assign(ask, { rpc })
}

test('project inputs track linked files, exclusions, metadata and refreshed build selection', { timeout: 15000 }, async t => {
    let writeIndex
    const ask = await project(t, 'using Markdig;\ndata Container {\n int Count;\n}', 'namespace Contracts; public class Removed {}', (dir, fs) => {
        const file = name => path.join(dir, name)
        fs.mkdirSync(file('Other'))
        fs.mkdirSync(file('obj'))
        fs.writeFileSync(file('Contracts.csproj'), '<Project><PropertyGroup><CodeContractFileExcludes>**/Skip*.codecontract</CodeContractFileExcludes></PropertyGroup>' +
            '<ItemGroup><AdditionalFiles Include="Other/Linked.codecontract"/></ItemGroup></Project>')
        fs.writeFileSync(file('Other/Other.csproj'), '<Project><PropertyGroup><EnableDefaultCodeContractItems>false</EnableDefaultCodeContractItems></PropertyGroup></Project>')
        fs.writeFileSync(file('Other/Linked.codecontract'), 'data Linked { int Id; }')
        fs.writeFileSync(file('SkipMe.codecontract'), 'data Skipped { int Id; }')
        fs.writeFileSync(file('Service.codecontract'), 'data Disk { int Id; }')
        fs.copyFileSync(path.join(path.dirname(dll), 'Markdig.dll'), file('Library.dll'))
        writeIndex = () => fs.writeFileSync(file('obj/Contracts.csproj.net10.0.codecontract.inputs'),
            ['Namespace|Contracts', 'Contract|' + file('Service.codecontract'), 'Contract|' + file('SkipMe.codecontract'),
                'Reference|' + file('Library.dll'), 'Reference|' + path.join(path.dirname(dll), 'Markdig.dll')].join('\n'))
    })
    const labels = async () => (await ask('completion', 2, 1)).map(i => i.label)
    const before = await labels()
    assert.ok(before.includes('Linked') && before.includes('Removed') && !before.includes('Skipped') && !before.includes('Disk'), JSON.stringify(before))
    writeIndex()
    ask.rpc.send('workspace/didChangeWatchedFiles', { changes: [] })
    const after = await labels()
    assert.ok(after.includes('Skipped') && !after.includes('Linked') && !after.includes('Removed'), JSON.stringify(after))
    assert.equal(after.filter(label => label === 'MarkdownPipeline').length, 1)
})

test('shared contracts and stale build selections block rename', { timeout: 15000 }, async t => {
    for (const shared of [true, false]) {
        const code = 'data Customer { int Count; }'
        const ask = await project(t, code, '', (dir, fs) => {
            const file = path.join(dir, 'Service.codecontract')
            fs.writeFileSync(file, code)
            if (shared) {
                fs.mkdirSync(path.join(dir, 'Client'))
                fs.writeFileSync(path.join(dir, 'Client/Client.csproj'), '<Project><ItemGroup><AdditionalFiles Include="../Service.codecontract"/></ItemGroup></Project>')
            } else {
                fs.mkdirSync(path.join(dir, 'obj'))
                const index = path.join(dir, 'obj/Contracts.csproj.net10.0.codecontract.inputs')
                fs.writeFileSync(index, 'Namespace|Contracts\nContract|' + file)
                fs.utimesSync(index, new Date(0), new Date(0))
            }
        })
        assert.equal(await ask('rename', 0, 21, { newName: 'Total' }), null)
    }
})

test('references and rename follow direct project references and respect shadowing', { timeout: 15000 }, async t => {
    const ask = await project(t, 'data Customer { int Count; }', '', (dir, fs) => {
        for (const name of ['Direct', 'Shadow', 'Unrelated']) {
            const folder = path.join(dir, name)
            fs.mkdirSync(folder)
            fs.writeFileSync(path.join(folder, name + '.csproj'), name === 'Unrelated' ? '<Project/>' :
                '<Project><ItemGroup><ProjectReference Include="../Contracts.csproj" /></ItemGroup></Project>')
            fs.writeFileSync(path.join(folder, name + '.cs'), 'using C = Contracts.Customer; class Caller { int Read(C value) => value.Count; }' +
                (name === 'Shadow' ? 'namespace Contracts { public class Customer { public int Count; } }' : ''))
        }
    })
    const references = await ask('references', 0, 21, { context: { includeDeclaration: false } })
    assert.equal(references.length, 1)
    assert.match(references[0].uri, /Direct\.cs$/)
    const result = await ask('rename', 0, 21, { newName: 'Total' })
    assert.equal(result.documentChanges.length, 2)
    assert.match(result.documentChanges[1].textDocument.uri, /Direct\.cs$/)
    assert.equal(result.documentChanges[1].edits[0].newText, 'Total')
})

test('rename binds handwritten usages and rejects collisions', { timeout: 15000 }, async t => {
    const ask = await project(t, 'data Customer { int Count; int Size; }',
        'namespace Contracts; class Consumer { int Read(Customer customer) => customer.Count; int Count; }')
    const result = await ask('rename', 0, 21, { newName: 'Total' })
    assert.equal(result.documentChanges.length, 2)
    assert.deepEqual(result.documentChanges.map(d => d.edits.length), [1, 1])
    assert.equal(result.documentChanges[0].textDocument.version, 1)
    assert.equal(await ask('rename', 0, 21, { newName: 'Size' }), null)
    assert.equal(await ask('rename', 0, 21, { newName: 'int' }), null)
})

test('code action breaks implicit initializer cycle', { timeout: 10000 }, async t => {
    const rpc = await session(t)
    open(rpc, 'Loop', 'data Loop { Loop Child; }')
    const result = await query(rpc, 'codeAction', 'Loop', 0, 18, { range: { start: { line: 0 } } })
    assert.equal(result[0].edit.changes[uri('Loop')][0].newText, ' = null')
})

test('rename distinguishes conventional and explicit message types', { timeout: 15000 }, async t => {
    const text = 'contract IService {\n GetItem;\n ItemResponse GetOther(ItemRequest);\n}\n' +
        'data GetItemRequest { }\ndata GetItemResponse { }\ndata ItemRequest { }\ndata ItemResponse { }'
    const ask = await project(t, text, 'namespace Contracts; class Consumer { void Run(IService service) { service.GetItem(new GetItemRequest()); } }')
    const implied = await ask('rename', 1, 4, { newName: 'GetProduct' })
    assert.deepEqual(implied.documentChanges[0].edits.map(e => e.newText), ['GetProduct', 'GetProductRequest', 'GetProductResponse'])
    assert.equal(implied.documentChanges[1].edits.length, 2)
    const references = await ask('references', 1, 4, { context: { includeDeclaration: false } })
    assert.equal(references.length, 1)
    assert.match(references[0].uri, /Consumer.cs$/)
    assert.match((await ask('codeLens', 0, 0))[0].command.title, /1 local C# references/)
    const explicit = await ask('rename', 2, 17, { newName: 'GetThird' })
    assert.deepEqual(explicit.documentChanges[0].edits.map(e => e.newText), ['GetThird'])
})

test('read-only previews follow unsaved changes and report both Save methods', { timeout: 10000 }, async t => {
    const rpc = await session(t)
    const sample = require('node:fs').readFileSync(path.resolve(__dirname, '../../Sample.Contracts/ISampleDslService.codecontract'), 'utf8')
    open(rpc, 'Sample', sample)
    const routes = await query(rpc, 'contractPreview', 'Sample', 0, 0, { routes: true })
    assert.match(routes, /POST \/ PUT Customer +SaveCustomer /)
    assert.match(routes, /\nPUT Customer2 +SaveCustomer2 /)
    assert.match(await query(rpc, 'contractPreview', 'Sample', 0, 0), /interface ISampleDslService/)
    assert.ok((await query(rpc, 'codeLens', 'Sample', 0, 0)).length >= 5)
    change(rpc, 'Sample', 2, 'data Changed { }')
    assert.match(await query(rpc, 'contractPreview', 'Sample', 0, 0), /class Changed/)
    change(rpc, 'Sample', 3, 'data Changed {')
    assert.match(await query(rpc, 'contractPreview', 'Sample', 0, 0), /unavailable/)
})

test('scaffold snippets parse as contracts', { timeout: 10000 }, async t => {
    const rpc = await session(t)
    const catalog = require('../../CODE.Framework.Services.Dsl/Editor/codecontract.snippets.json')
    for (const name of ['CRUD operations', 'Message pair']) {
        const text = catalog[name].body.join('\n').replace(/\$\{1(?::\w+)?\}/g, 'Item').replace('$0', '')
        open(rpc, name, name === 'CRUD operations' ? 'contract IItems {\n' + text + '\n}' : text)
        assert.match(await query(rpc, 'contractPreview', name, 0, 0), /class ItemRequest|interface IItems/)
    }
})

test('concurrent requests keep their original document snapshot', { timeout: 10000 }, async t => {
    const rpc = await session(t)
    open(rpc, 'Race', 'data Initial { }')
    const results = []
    for (let version = 2; version <= 12; version++) {
        change(rpc, 'Race', version, 'data Item' + version + ' { }')
        results.push(query(rpc, 'documentSymbol', 'Race', 0, 0).then(items => assert.equal(items[0].name, 'Item' + version)))
    }
    await Promise.all(results)
})

test('malformed frame closes the transport without logging source', { timeout: 5000 }, async () => {
    const child = require('node:child_process').spawn('dotnet', [dll], { windowsHide: true })
    let log = ''
    child.stderr.on('data', data => { log += data })
    const exit = new Promise(resolve => child.on('close', resolve))
    child.stdin.end('Content-Length: -1\r\n\r\nprivate-contract-text')
    assert.equal(await exit, 1)
    assert.doesNotMatch(log, /private-contract-text/)
})

test('safe inline extraction and missing imports', { timeout: 10000 }, async t => {
    const rpc = await session(t)
    open(rpc, 'Catalog', 'contract ICatalog {\n GetItem({ inline id Id });\n}')
    const actions = await query(rpc, 'codeAction', 'Catalog', 1, 3, { range: { start: { line: 1, character: 3 } } })
    assert.equal(actions.find(a => a.title === 'Extract GetItemRequest').edit.changes[uri('Catalog')].length, 2)
    open(rpc, 'Shared', 'namespace Other\ndata Product { }')
    open(rpc, 'Order', 'data Order {\n Product Item;\n}')
    const fixes = await query(rpc, 'codeAction', 'Order', 1, 3, { range: { start: { line: 1, character: 3 } } })
    assert.ok(fixes.some(a => a.title === 'Import Other'))
    assert.ok(fixes.some(a => a.title === 'Use Other.Product'))
})

test('duplicate declaration errors point to DSL identifiers', { timeout: 10000 }, async t => {
    let accept
    const report = new Promise(resolve => { accept = resolve })
    const rpc = await session(t, (method, item) => {
        if (method === 'textDocument/publishDiagnostics' && item.uri === uri('Duplicates')) accept(item)
    })
    open(rpc, 'Duplicates', 'data Customer { Name; Name; }')
    open(rpc, 'Other', 'data Customer { int Count; }')
    const items = (await report).diagnostics
    assert.deepEqual(items.map(d => d.code), ['CS0101', 'CS0102'])
    assert.deepEqual(items.map(d => d.range.start.character), [5, 22])
})

test('C# definition resolves the sample project reference and leaves a local type alone', { timeout: 15000 }, async t => {
    const rpc = new Rpc(dll, () => {}, () => {}, () => {})
    t.after(() => rpc.stop())
    const root = path.resolve(__dirname, '../..')
    const file = path.join(root, 'Sample.Services.Implementation/SampleDslService.cs')
    const uri = pathToFileURL(file).href
    const text = require('node:fs').readFileSync(file, 'utf8')
    await rpc.request('initialize', { initializationOptions: { trusted: true }, workspaceFolders: [{ uri: pathToFileURL(root).href }] })
    rpc.send('initialized', {})
    const name = 'ISampleDslService'
    const lines = text.split(/\r?\n/)
    const line = lines.findIndex(l => l.includes(name))
    const position = { line, character: lines[line].indexOf(name) }
    const result = await rpc.request('workspace/contractDefinition', { uri, text, position, name })
    assert.match(result.uri, /Sample.Contracts\/ISampleDslService.codecontract$/)
    assert.equal(result.range.start.character, 9)
    const shadow = text + '\npublic interface ISampleDslService {}'
    assert.equal(await rpc.request('workspace/contractDefinition', { uri, text: shadow, position, name }), null)
})
