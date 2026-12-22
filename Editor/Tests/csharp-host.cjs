'use strict'
const vscode = require('vscode')
const path = require('node:path')
const assert = require('node:assert/strict')
const { setTimeout: delay } = require('node:timers/promises')

async function runChecks() {
    const root = vscode.workspace.workspaceFolders[0].uri.fsPath
    assert.match(path.relative(path.resolve(__dirname, '../obj'), root).replaceAll('\\', '/'), /^csharp-[a-f0-9-]+\/sample$/i)
    const csharp = vscode.extensions.getExtension('ms-dotnettools.csharp')
    const contracts = vscode.extensions.getExtension('code-framework.codecontract')
    assert.ok(contracts)
    const open = async name => vscode.window.showTextDocument(await vscode.workspace.openTextDocument(path.join(root, name)), { preview: false })
    const { document: customer } = await open('Orders/Customer.codecontract')
    const api = await contracts.activate()
    assert.ok(api.ready())
    const { document } = await open('Orders/Reader.cs')
    await checkUndo(contracts, customer, document)
    await checkProjectUndo(contracts, customer, document, await open('Client/View.cs'))
    await checkSavedOperations(contracts, root, open)
    await checkClosedTab(contracts, root, open)
    if (!csharp) return
    await csharp.activate()
    assert.ok(csharp.isActive)
    async function find(word, file, expectedLine) {
        const pos = document.positionAt(document.getText().indexOf(word))
        const until = Date.now() + 45000
        do {
            const locations = await vscode.commands.executeCommand('vscode.executeDefinitionProvider', document.uri, pos)
            if (locations?.some(item => path.basename((item.uri ?? item.targetUri).fsPath) === file &&
                (item.range ?? item.targetSelectionRange).start.line === expectedLine)) return
            await delay(250)
        } while (Date.now() < until)
        assert.fail('Missing definition of ' + word + ' in ' + file)
    }
    await find('Invoice', 'Invoice.cs', 2)
    await find('Amount', 'Invoice.cs', 4)
    await find('Customer', 'Customer.codecontract', 0)
    await find('Id', 'Customer.codecontract', 0)
    await vscode.commands.executeCommand('codecontract.restart')
    await find('Invoice', 'Invoice.cs', 2)
    await find('Customer', 'Customer.codecontract', 0)
    console.log('C# coexistence passed.', vscode.version, csharp.packageJSON.version, contracts.packageJSON.version)
}

async function rename(extension, customer, oldName, newName, names) {
    const dir = extension.extensionPath
    const Rpc = require(path.join(dir, 'rpc.js'))
    const review = require(path.join(dir, 'rename.js'))
    const rpc = new Rpc(path.join(dir, 'Server/CODE.Framework.Services.Dsl.LanguageServer.dll'), () => {}, () => {}, () => {})
    try {
        const textDocument = { uri: customer.uri.toString(), version: customer.version }
        await rpc.request('initialize', { workspaceFolders: [{ uri: vscode.workspace.workspaceFolders[0].uri.toString() }], initializationOptions: { trusted: true } })
        rpc.send('initialized', {})
        const text = customer.getText()
        rpc.send('textDocument/didOpen', { textDocument: { ...textDocument, text } })
        const result = await rpc.request('textDocument/rename', { textDocument, position: customer.positionAt(text.indexOf(oldName)), newName })
        assert.equal(result?.documentChanges.length, names.length)
        const edit = await review(result, { isCancellationRequested: false }, (_, options) => {
            for (const name of names) assert.ok(options.detail.includes(name))
            return 'Rename'
        })
        assert.equal(edit.size, names.length)
        assert.ok(await vscode.workspace.applyEdit(edit))
    } finally {
        await rpc.stop()
    }
}

async function checkUndo(extension, customer, caller) {
    const contents = () => [customer.getText(), caller.getText()]
    const before = contents()
    const after = before.map(text => text.replace('Id', 'Number'))
    await rename(extension, customer, 'Id', 'Number', ['Customer.codecontract', 'Reader.cs'])
    assert.deepEqual(contents(), after)
    await vscode.commands.executeCommand('undo')
    assert.deepEqual(contents(), before)
    await vscode.commands.executeCommand('redo')
    assert.deepEqual(contents(), after)
    await vscode.window.showTextDocument(customer)
    await vscode.commands.executeCommand('undo')
    assert.deepEqual(contents(), before)
    assert.ok(!customer.isDirty && !caller.isDirty)
    console.log('Cross-language undo passed.')
}

async function checkProjectUndo(extension, customer, caller, clientEditor) {
    const client = clientEditor.document
    const contents = () => [customer, caller, client].map(doc => doc.getText())
    const saved = contents()
    const editor = await vscode.window.showTextDocument(customer)
    assert.ok(await editor.edit(builder => builder.insert(new vscode.Position(0, 0), '// prior change\n')))
    const before = contents()
    const after = before.map(text => text.replace('Customer', 'Account'))
    const activeClient = await vscode.window.showTextDocument(client)
    await rename(extension, customer, 'Customer', 'Account', ['Customer.codecontract', 'Reader.cs', 'View.cs'])
    assert.deepEqual(contents(), after)
    assert.ok(await activeClient.edit(builder => builder.insert(new vscode.Position(0, 0), '// later change\n')))
    await vscode.commands.executeCommand('undo')
    assert.deepEqual(contents(), after)
    await vscode.commands.executeCommand('undo')
    assert.deepEqual(contents(), before)
    assert.ok(customer.isDirty && !caller.isDirty && !client.isDirty)
    await vscode.commands.executeCommand('redo')
    assert.deepEqual(contents(), after)
    await vscode.window.showTextDocument(customer)
    await vscode.commands.executeCommand('undo')
    assert.deepEqual(contents(), before)
    await vscode.commands.executeCommand('undo')
    assert.deepEqual(contents(), saved)
    console.log('Cross-project undo passed.')
}

async function checkSavedOperations(extension, root, open) {
    const execFile = require('node:util').promisify(require('node:child_process').execFile)
    const names = ['Orders/Service.codecontract', 'Orders/OrderService.cs', 'Client/Caller.cs']
    const docs = []
    for (const name of names) docs.push((await open(name)).document)
    const contents = () => docs.map(doc => doc.getText())
    const before = contents()
    async function saveAndBuild() {
        for (const doc of docs) assert.ok(await doc.save())
        await execFile('dotnet', ['build', 'Orders.slnx', '--no-restore', '-m:1', '-v:q', '-clp:ErrorsOnly'],
            { cwd: root, timeout: 30000, windowsHide: true })
    }
    for (const [from, to] of [['GetOrder', 'GetPurchase'], ['GetDetails', 'GetInfo']]) {
        await vscode.window.showTextDocument(docs[0])
        await rename(extension, docs[0], from, to, names.map(name => path.basename(name)))
        assert.deepEqual(contents(), before.map(text => text.replaceAll(from, to)))
        await saveAndBuild()
        await vscode.window.showTextDocument(docs[2])
        await vscode.commands.executeCommand('undo')
        assert.deepEqual(contents(), before)
        await saveAndBuild()
    }
    console.log('Saved operation undo passed.')
}

async function checkClosedTab(extension, root, open) {
    const fs = require('node:fs')
    const { document: stock } = await open('Orders/Stock.codecontract')
    const file = path.join(root, 'Client/Inventory.cs')
    const read = () => fs.readFileSync(file, 'utf8').replace(/\r\n/g, '\n')
    const original = read()
    const declaration = stock.getText()
    const isInventory = doc => path.basename(doc.uri.fsPath) === 'Inventory.cs'
    assert.ok(!vscode.workspace.textDocuments.some(isInventory))
    await rename(extension, stock, 'Quantity', 'Units', ['Stock.codecontract', 'Inventory.cs'])
    const caller = await vscode.workspace.openTextDocument(file)
    const current = doc => doc.getText().replace(/\r\n/g, '\n')
    assert.equal(current(caller), original.replace('Quantity', 'Units'))
    await vscode.commands.executeCommand('undo')
    assert.equal(current(caller), original)
    assert.equal(stock.getText(), declaration)
    await vscode.commands.executeCommand('redo')
    await vscode.window.showTextDocument(caller, { preview: false })
    assert.ok(await caller.save())
    assert.ok(await stock.save())
    assert.equal(read(), original.replace('Quantity', 'Units'))
    await vscode.commands.executeCommand('workbench.action.closeActiveEditor')
    assert.ok(!vscode.window.tabGroups.all.flatMap(group => group.tabs).some(tab => tab.label === 'Inventory.cs'))
    await vscode.window.showTextDocument(stock)
    await vscode.commands.executeCommand('undo')
    const restored = await vscode.workspace.openTextDocument(file)
    assert.equal(stock.getText(), declaration)
    assert.equal(current(restored), original)
    assert.ok(await stock.save())
    assert.ok(await restored.save())
    assert.equal(read(), original)
    console.log('Closed tab undo passed.')
}

exports.run = async () => {
    let timeout
    try {
        await Promise.race([runChecks(), new Promise((_, reject) => {
            timeout = setTimeout(() => reject(new Error('Timed out verifying C# coexistence')), 100000)
        })])
    } finally {
        clearTimeout(timeout)
    }
}
