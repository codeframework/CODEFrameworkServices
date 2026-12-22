'use strict'
const assert = require('node:assert/strict')
const { test } = require('node:test')
const fs = require('node:fs')
const path = require('node:path')
const { pathToFileURL } = require('node:url')
const { execFileSync } = require('node:child_process')
const Rpc = require('../VSCode/rpc')
const dll = path.resolve(__dirname, '../LanguageServer/bin/Release/net10.0/CODE.Framework.Services.Dsl.LanguageServer.dll')

function fixture(t) {
    const parent = path.resolve(__dirname, '../obj')
    fs.mkdirSync(parent, { recursive: true })
    const root = fs.mkdtempSync(path.join(parent, 'Orders & billing-'))
    t.after(() => fs.rmSync(root, { recursive: true, force: true }))
    const file = name => path.join(root, name)
    const uri = name => pathToFileURL(file(name)).href
    const write = (name, text) => {
        fs.mkdirSync(path.dirname(file(name)), { recursive: true })
        fs.writeFileSync(file(name), text)
    }
    async function start(roots) {
        const rpc = new Rpc(dll, () => {}, () => {}, () => {})
        t.after(() => rpc.stop())
        await rpc.request('initialize', { initializationOptions: { trusted: true }, workspaceFolders: roots.map(folder => ({ uri: uri(folder) })) })
        rpc.send('initialized', {})
        return rpc
    }
    return { file, uri, write, start }
}

test('real multi-target build selects common linked inputs from imported properties', { timeout: 120000 }, async t => {
    const { file, uri, write, start } = fixture(t)
    write('Directory.Build.props', '<Project><PropertyGroup><LangVersion>latest</LangVersion><RootNamespace>Example.Orders</RootNamespace>' +
        '<EnableDefaultCodeContractItems>false</EnableDefaultCodeContractItems></PropertyGroup></Project>')
    write('Shared/Selection.props', '<Project><ItemGroup><AdditionalFiles Include="../Shared/Common.codecontract;Order.codecontract"/>' +
        '<AdditionalFiles Include="$(TargetFramework).codecontract"/><Compile Include="../Shared/Address.cs"/></ItemGroup></Project>')
    write('Shared/Common.codecontract', 'data Common { int Number; }')
    write('Shared/Address.cs', 'namespace Example.Orders;\npublic class Address { }')
    write('Orders/Excluded.codecontract', 'data Excluded { int Value; }')
    write('Orders/net10.0.codecontract', 'data Modern { int Value; }')
    write('Orders/netstandard2.0.codecontract', 'data Legacy { int Value; }')
    write('Shipping/Shipping.csproj', '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup></Project>')
    write('Shipping/State.cs', 'namespace Shipping;\npublic enum State { Pending, Ready }')
    const text = 'using Location = Example.Orders.Address;\nusing Status = Shipping.State;\ndata Order {\n Common Common;\n Location Destination;\n Status Current = Status.Ready;\n}'
    write('Orders/Order.codecontract', text)
    write('Orders/Orders.csproj', '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>netstandard2.0;net10.0</TargetFrameworks></PropertyGroup>' +
        '<Import Project="../Shared/Selection.props"/><ItemGroup>' +
        '<ProjectReference Include="../Shipping/Shipping.csproj"/>' +
        '<ProjectReference Include="../../../../CODE.Framework.Services.Contracts/CODE.Framework.Services.Contracts.csproj"/>' +
        '<ProjectReference Include="../../../../CODE.Framework.Services.Dsl/CODE.Framework.Services.Dsl.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false"/>' +
        '</ItemGroup><Import Project="../../../../CODE.Framework.Services.Dsl/build/CODE.Framework.Services.Dsl.targets"/></Project>')
    write('NuGet.Config', '<configuration><packageSources><clear/></packageSources></configuration>')
    execFileSync('dotnet', ['build', file('Orders/Orders.csproj'), '-c', 'Release', '--disable-build-servers', '-p:NuGetAudit=false',
        '-p:GeneratePackageOnBuild=false', '-m:1', '-v:minimal'], { windowsHide: true, timeout: 100000, stdio: 'inherit' })
    for (const target of ['netstandard2.0', 'net10.0']) {
        const index = fs.readFileSync(file('Orders/obj/Orders.csproj.' + target + '.codecontract.inputs'), 'utf8')
        assert.ok(index.includes('Namespace|Example.Orders') && index.includes(target + '.codecontract') && index.includes('Address.cs'))
    }
    const rpc = await start(['Orders', 'Shared', 'Shipping'])
    const textDocument = { uri: uri('Orders/Order.codecontract'), version: 1 }
    rpc.send('textDocument/didOpen', { textDocument: { ...textDocument, text } })
    const ask = (method, line, character, extra) => rpc.request('textDocument/' + method, { textDocument, position: { line, character }, ...extra })
    const labels = (await ask('completion', 3, 1)).map(item => item.label)
    assert.ok(labels.includes('Common') && labels.includes('Address'), JSON.stringify(labels))
    for (const name of ['Modern', 'Legacy', 'Excluded']) assert.ok(!labels.includes(name), name)
    assert.match((await ask('definition', 3, 2)).uri, /Shared\/Common.codecontract$/)
    assert.match((await ask('definition', 4, 2))[0].uri, /Shared\/Address.cs$/)
    assert.equal(await ask('rename', 2, 6, { newName: 'Purchase' }), null)
    assert.match((await ask('definition', 5, 2))[0].uri, /Shipping\/State.cs$/)
    assert.match((await ask('hover', 5, 2)).contents.value, /Shipping\.State.*Shipping/)
    for (const character of [18, 25]) assert.deepEqual((await ask('completion', 5, character)).map(i => i.label), ['Pending', 'Ready'])
    const symbols = await rpc.request('workspace/symbol', { query: 'Common' })
    assert.equal(symbols.filter(item => item.name === 'Common' && item.kind === 5).length, 1)
})

test('C# navigation binds duplicate short names across separate workspace folders', { timeout: 15000 }, async t => {
    const { file, uri, write, start } = fixture(t)
    for (const name of ['Orders', 'Accounts']) {
        write(name + '/Contracts.csproj', '<Project/>')
        write(name + '/Customer.codecontract', 'namespace ' + name + '\ndata Customer { int Id; }')
    }
    write('App/App.csproj', '<Project><ItemGroup><ProjectReference Include="../Orders/Contracts.csproj"/>' +
        '<ProjectReference Include="../Accounts/Contracts.csproj"/></ItemGroup></Project>')
    const rpc = await start(['Orders', 'Accounts', 'App'])
    const locate = text => rpc.request('workspace/contractDefinition', { uri: uri('App/Client.cs'), text, name: 'Customer',
        position: { line: 0, character: text.lastIndexOf('Customer') } })
    assert.equal((await locate('using O = Orders; class Client { O.Customer Value; }'))?.uri, uri('Orders/Customer.codecontract'))
    assert.equal((await locate('using Accounts; class Client { Customer Value; }'))?.uri, uri('Accounts/Customer.codecontract'))
    assert.equal(await locate('using Accounts; using Orders; class Client { Customer Value; }'), null)
    assert.equal(await locate('using Accounts; class Customer {} class Client { Customer Value; }'), null)
    write('App/Shadow.cs', 'class Customer { }')
    assert.equal(await locate('using Accounts; class Client { Customer Value; }'), null)
    fs.unlinkSync(file('App/Shadow.cs'))
    const reload = () => rpc.send('workspace/didChangeWatchedFiles', { changes: [{ uri: uri('App/App.csproj'), type: 2 }] })
    write('App/App.csproj', '<Project><ItemGroup><ProjectReference Include="../Accounts/Contracts.csproj"/></ItemGroup></Project>')
    reload()
    assert.equal(await locate('class Client { Orders.Customer Value; }'), null)
    const customer = { uri: uri('Accounts/Customer.codecontract'), version: 1 }
    rpc.send('textDocument/didOpen', { textDocument: { ...customer, text: 'namespace Accounts\ndata Replacement { int Id; }' } })
    assert.equal(await locate('using Accounts; class Client { Customer Value; }'), null)
    rpc.send('textDocument/didClose', { textDocument: customer })
    assert.equal((await locate('using Accounts; class Client { Customer Value; }'))?.uri, customer.uri)
    fs.unlinkSync(file('Accounts/Customer.codecontract'))
    reload()
    assert.equal(await locate('using Accounts; class Client { Customer Value; }'), null)
})

test('sample response resolves to the framework source without a host C# provider', { timeout: 15000 }, async t => {
    const root = path.resolve(__dirname, '../..')
    const file = path.join(root, 'Sample.Contracts/ISampleDslService.codecontract')
    const text = fs.readFileSync(file, 'utf8')
    const lines = text.split(/\r?\n/)
    const line = lines.findIndex(s => s.includes('BaseServiceResponse'))
    const rpc = new Rpc(dll, () => {}, () => {}, () => {})
    t.after(() => rpc.stop())
    await rpc.request('initialize', { initializationOptions: { trusted: true }, workspaceFolders: [{ uri: pathToFileURL(root).href }] })
    rpc.send('initialized', {})
    const textDocument = { uri: pathToFileURL(file).href, version: 1 }
    rpc.send('textDocument/didOpen', { textDocument: { ...textDocument, text } })
    const position = { line, character: lines[line].indexOf('BaseServiceResponse') }
    const locations = await rpc.request('textDocument/definition', { textDocument, position })
    assert.equal(locations?.length, 1)
    assert.match(locations[0].uri, /CODE.Framework.Services.Contracts\/BaseServiceResponse.cs$/)
})
