const vscode = require('vscode')
const assert = require('node:assert/strict')
const path = require('node:path')

exports.run = async () => {
    const doc = await vscode.workspace.openTextDocument(path.resolve(__dirname, '../../Sample.Contracts/ISampleDslService.codecontract'))
    await vscode.window.showTextDocument(doc)
    assert.equal(doc.languageId, 'codecontract')
    const extension = vscode.extensions.getExtension('code-framework.codecontract')
    const api = await extension.activate()
    assert.ok(api.ready())
    await vscode.commands.executeCommand('codecontract.restart')
    assert.ok(api.ready())
    const results = await vscode.commands.executeCommand('vscode.executeDocumentSymbolProvider', doc.uri)
    const hover = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, doc.positionAt(doc.getText().indexOf('GetCustomer;')))
    assert.ok(hover.some(h => h.contents.some(c => c.value.includes('GetCustomerResponse'))))
    console.log('Contract host passed. Native symbols:', results?.length)
}
