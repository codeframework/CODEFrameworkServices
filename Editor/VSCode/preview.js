'use strict'
const vscode = require('vscode')
const { workspace, window } = vscode

module.exports = (context, selector, query) => {
    const updates = new vscode.EventEmitter()
    const scheme = 'codecontract-preview'
    function uri(doc, routes) {
        return vscode.Uri.from({ scheme, path: routes ? '/Routes.txt' : '/Contract.g.cs', query: doc.uri.toString() })
    }
    async function show(routes) {
        const doc = window.activeTextEditor?.document
        if (!doc || !vscode.languages.match(selector, doc)) return
        const preview = await workspace.openTextDocument(uri(doc, routes))
        await window.showTextDocument(preview, { viewColumn: vscode.ViewColumn.Beside, preserveFocus: true })
    }
    function refresh() {
        for (const preview of workspace.textDocuments.filter(d => d.uri.scheme === scheme)) updates.fire(preview.uri)
    }
    context.subscriptions.push(updates,
        workspace.registerTextDocumentContentProvider(scheme, {
            onDidChange: updates.event,
            async provideTextDocumentContent(resource, token) {
                const doc = workspace.textDocuments.find(d => d.uri.toString() === resource.query)
                if (!doc) return 'Open the source contract to refresh this preview.'
                return await query('contractPreview', doc, undefined, token, { routes: resource.path.endsWith('.txt') }) ?? 'Preview unavailable.'
            }
        }),
        workspace.onDidChangeTextDocument(e => {
            if (vscode.languages.match(selector, e.document)) refresh()
        }),
        workspace.onDidCloseTextDocument(doc => {
            if (vscode.languages.match(selector, doc)) refresh()
        }),
        vscode.languages.registerCodeLensProvider(selector, {
            async provideCodeLenses(doc, token) {
                if (!workspace.getConfiguration('codecontract', doc.uri).get('codeLens')) return []
                const lenses = await query('codeLens', doc, undefined, token)
                return lenses?.map(item => {
                    const { start, end } = item.range
                    return new vscode.CodeLens(new vscode.Range(start.line, start.character, end.line, end.character), item.command)
                })
            }
        }),
        vscode.commands.registerCommand('codecontract.routes', () => show(true)),
        vscode.commands.registerCommand('codecontract.generated', () => show(false)),
        vscode.commands.registerTextEditorCommand('codecontract.scaffold', async editor => {
            if (!vscode.languages.match(selector, editor.document) || !editor.selection.isEmpty) return
            const snippets = require('./codecontract.snippets.json')
            const choices = Object.values(snippets).filter(s => ['contract-braced', 'crud', 'message-pair', 'data-braced'].includes(s.prefix))
            const version = editor.document.version
            const choice = await window.showQuickPick(choices.map(s => ({ label: s.prefix, description: s.description, snippet: s })))
            if (!choice || editor.document.version !== version || !editor.selection.isEmpty) return
            const body = choice.snippet.body
            await editor.insertSnippet(new vscode.SnippetString(Array.isArray(body) ? body.join('\n') : body), editor.selection.active)
        }))
    return refresh
}
