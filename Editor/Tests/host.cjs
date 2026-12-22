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
        const targets = await vscode.commands.executeCommand('vscode.executeDefinitionProvider', cs.uri, pos)
        const normalize = file => process.platform === 'win32' ? file.toLowerCase() : file
        assert.ok(targets?.some(target => normalize((target.uri ?? target.targetUri).fsPath) === normalize(doc.uri.fsPath)),
            'C# definition into sample DSL ' + JSON.stringify({ mode: cs.languageId, trusted: vscode.workspace.isTrusted, targets }))
    }
    console.log('Contract host passed. Native symbols:', results?.length)
}
