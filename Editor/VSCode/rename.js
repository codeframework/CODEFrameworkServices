'use strict'
const vscode = require('vscode')
const { workspace } = vscode
const range = ({ start, end }) => new vscode.Range(start.line, start.character, end.line, end.character)
// VS Code normalizes mixed line endings when it opens a file. LSP ranges are line-relative.
const normalized = text => text.replace(/\r\n/g, '\n')
const key = uri => process.platform === 'win32' ? uri.fsPath.toLowerCase() : uri.fsPath

function checkSources(result) {
    const paths = new Set(result.sources.map(uri => key(vscode.Uri.parse(uri))))
    for (const doc of workspace.textDocuments)
        if (doc.isDirty && doc.uri.scheme === 'file' && paths.has(key(doc.uri))) throw new Error('Save affected C# documents before renaming.')
}

module.exports = async function reviewRename(result, token, confirm) {
    if (token.isCancellationRequested) return
    if (!result) throw new Error('Cannot verify this rename. Check project context, unresolved references and name conflicts.')
    checkSources(result)
    const edit = new vscode.WorkspaceEdit()
    const preview = []
    const versions = []
    for (const file of result.documentChanges) {
        if (token.isCancellationRequested) return
        const source = await workspace.openTextDocument(vscode.Uri.parse(file.textDocument.uri))
        if (normalized(source.getText()) !== normalized(file.original) || (file.textDocument.version != null && source.version !== file.textDocument.version))
            throw new Error('Source changed. Retry the rename.')
        versions.push([source, source.version])
        for (const change of file.edits) {
            const span = range(change.range)
            preview.push(workspace.asRelativePath(source.uri) + ' (' + (span.start.line + 1) + ') ' + source.getText(span) + ' → ' + change.newText)
            edit.replace(source.uri, span, change.newText)
        }
    }
    const detail = 'Review public API, inferred REST routes and serialized names. Check callers beyond the contracts project and direct C# project references separately.\n\n' + preview.join('\n')
    const choice = await confirm('Rename contract symbol?', { modal: true, detail }, 'Rename')
    if (choice !== 'Rename' || token.isCancellationRequested) return
    if (versions.some(([source, version]) => source.isClosed || source.version !== version)) throw new Error('Source changed. Retry the rename.')
    checkSources(result)
    return edit
}
