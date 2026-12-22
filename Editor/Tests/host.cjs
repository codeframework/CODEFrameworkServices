const vscode = require('vscode')
const assert = require('node:assert/strict')
const path = require('node:path')

exports.run = async () => {
    const root = vscode.workspace.workspaceFolders?.[0].uri.fsPath ?? path.resolve(__dirname, '../..')
    const doc = await vscode.workspace.openTextDocument(path.join(root, 'Sample.Contracts/ISampleDslService.codecontract'))
    await vscode.window.showTextDocument(doc)
    assert.equal(doc.languageId, 'codecontract')
    const extension = vscode.extensions.getExtension('code-framework.codecontract')
    const api = await extension.activate()
    assert.ok(api.ready())
    await vscode.commands.executeCommand('codecontract.restart')
    assert.ok(api.ready())
    const found = await vscode.commands.executeCommand('vscode.executeWorkspaceSymbolProvider', 'ISampleDslService')
    assert.ok(found?.some(s => s.name === 'ISampleDslService'), 'workspace symbol')
    const hover = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, doc.positionAt(doc.getText().indexOf('GetCustomer;')))
    assert.ok(hover.some(h => h.contents.some(c => c.value.includes('GetCustomerResponse'))))
    const results = await vscode.commands.executeCommand('vscode.executeDocumentSymbolProvider', doc.uri)
    assert.ok(results?.some(s => s.name === 'ISampleDslService'), 'document symbol')
    await vscode.commands.executeCommand('codecontract.generated')
    assert.ok(vscode.workspace.textDocuments.some(d => d.uri.scheme === 'codecontract-preview' && d.getText().includes('interface ISampleDslService')))
    if (vscode.workspace.workspaceFolders?.length) {
        const cs = await vscode.workspace.openTextDocument(path.join(root, 'Sample.Services.Implementation/SampleDslService.cs'))
        const pos = cs.positionAt(cs.getText().indexOf('ISampleDslService'))
        const other = vscode.languages.registerDefinitionProvider({ scheme: 'file', language: cs.languageId }, {
            provideDefinition: () => new vscode.Location(cs.uri, new vscode.Position(0, 0))
        })
        const targets = await vscode.commands.executeCommand('vscode.executeDefinitionProvider', cs.uri, pos)
        other.dispose()
        const normalize = file => process.platform === 'win32' ? file.toLowerCase() : file
        assert.ok(targets?.some(target => normalize((target.uri ?? target.targetUri).fsPath) === normalize(doc.uri.fsPath)),
            'C# definition into sample DSL ' + JSON.stringify({ mode: cs.languageId, trusted: vscode.workspace.isTrusted, targets }))
        assert.ok(targets.some(target => (target.uri ?? target.targetUri).fsPath === cs.uri.fsPath), 'other definition provider preserved')
        assert.match(path.relative(path.resolve(__dirname, '../obj'), root).replaceAll('\\', '/'), /^host-[a-f0-9-]+\/sample$/i)
        await checkRename(extension, doc, cs)
    }
    console.log('Contract host passed. Native symbols:', results?.length)
}

async function checkRename(extension, doc, cs) {
    const review = require(path.join(extension.extensionPath, 'rename.js'))
    const editor = await vscode.window.showTextDocument(doc)
    const original = doc.getText()
    const offset = original.indexOf('GetCustomer;')
    assert.ok(offset >= 0)
    const span = new vscode.Range(doc.positionAt(offset), doc.positionAt(offset + 'GetCustomer'.length))
    const result = { sources: [cs.uri.toString()], documentChanges: [{
        textDocument: { uri: doc.uri.toString(), version: doc.version }, original, edits: [{ range: span, newText: 'FindCustomer' }]
    }] }
    const cancel = new vscode.CancellationTokenSource()
    try {
        assert.equal(await review(result, cancel.token, () => undefined), undefined)
        assert.equal(await review(result, cancel.token, () => { cancel.cancel(); return 'Rename' }), undefined)
        const token = { isCancellationRequested: false }
        assert.equal(doc.getText(), original)
        const edit = await review(result, token, (_, options) => {
            assert.ok(options.detail.includes('GetCustomer → FindCustomer'))
            return 'Rename'
        })
        assert.ok(await vscode.workspace.applyEdit(edit))
        assert.equal(doc.getText(), original.replace('GetCustomer;', 'FindCustomer;'))
        await vscode.commands.executeCommand('undo')
        assert.equal(doc.getText(), original)
        await assert.rejects(review(result, token, () => 'Rename'), /Source changed/)
        result.documentChanges[0].textDocument.version = doc.version
        await assert.rejects(review(result, token, async () => {
            assert.ok(await editor.edit(builder => builder.insert(new vscode.Position(0, 0), ' ')))
            return 'Rename'
        }), /Source changed/)
        await vscode.commands.executeCommand('undo')
        assert.equal(doc.getText(), original)
        const change = new vscode.WorkspaceEdit()
        change.insert(cs.uri, new vscode.Position(0, 0), ' ')
        assert.ok(await vscode.workspace.applyEdit(change))
        await assert.rejects(review(result, token, () => 'Rename'), /Save affected/)
        await vscode.window.showTextDocument(cs)
        await vscode.commands.executeCommand('undo')
        assert.equal(cs.isDirty, false)
    } finally {
        cancel.dispose()
    }
}
