'use strict'
const vscode = require('vscode')
const Rpc = require('./rpc')
const { workspace, window } = vscode
let client, restart, attempts = 0
const identifier = doc => ({ uri: doc.uri.toString(), version: doc.version })
const matches = doc => doc.languageId === 'codecontract' && doc.uri.scheme === 'file'
const selector = { language: 'codecontract', scheme: 'file' }
const range = ({ start, end }) => new vscode.Range(start.line, start.character, end.line, end.character)
async function query(method, doc, position, token, extra = {}) {
    if (!client?.ready) return
    const version = doc.version
    const params = { textDocument: identifier(doc), position, ...extra }
    const result = await client.request('textDocument/' + method, params, token)
    if (version === doc.version && !token?.isCancellationRequested) return result
}

function activate(context) {
    const symbolsChanged = new vscode.EventEmitter()
    context.subscriptions.push(symbolsChanged)
    const location = item => new vscode.Location(vscode.Uri.parse(item.uri), range(item.range))
    const symbol = s => new vscode.SymbolInformation(s.name, s.kind - 1, s.containerName, location(s.location))
    context.subscriptions.push(vscode.languages.registerCodeActionsProvider(selector, {
        async provideCodeActions(doc, selection, _, token) {
            const sent = { start: selection.start, end: selection.end }
            const actions = await query('codeAction', doc, selection.start, token, { range: sent })
            return actions?.map(item => {
                const action = new vscode.CodeAction(item.title, item.kind === 'quickfix' ? vscode.CodeActionKind.QuickFix : vscode.CodeActionKind.RefactorRewrite)
                action.edit = new vscode.WorkspaceEdit()
                for (const [uri, edits] of Object.entries(item.edit.changes))
                    for (const edit of edits) action.edit.replace(vscode.Uri.parse(uri), range(edit.range), edit.newText)
                return action
            })
        }
    }), vscode.languages.registerRenameProvider(selector, {
        async provideRenameEdits(doc, pos, newName, token) {
            const result = await query('rename', doc, pos, token, { newName })
            if (token.isCancellationRequested) return
            if (!result) throw new Error('Cannot verify this rename. Check project context, unresolved references and name conflicts.')
            const edit = new vscode.WorkspaceEdit()
            const preview = []
            const versions = []
            for (const file of result.documentChanges) {
                const source = await workspace.openTextDocument(vscode.Uri.parse(file.textDocument.uri))
                if (source.getText() !== file.original || (file.textDocument.version != null && source.version !== file.textDocument.version))
                    throw new Error('Source changed. Retry the rename.')
                versions.push([source, source.version])
                for (const change of file.edits) {
                    const span = range(change.range)
                    preview.push(workspace.asRelativePath(source.uri) + ' (' + (span.start.line + 1) + ') ' + source.getText(span) + ' → ' + change.newText)
                    edit.replace(source.uri, span, change.newText)
                }
            }
            const detail = 'Review public API, inferred REST routes and serialized names. Only this project is analyzed.\n\n' + preview.join('\n')
            const choice = await window.showWarningMessage('Rename contract symbol?', { modal: true, detail }, 'Rename')
            if (!choice || token.isCancellationRequested) return
            if (versions.some(([source, version]) => source.isClosed || source.version !== version)) throw new Error('Source changed. Retry the rename.')
            return edit
        }
    }))
    async function format(method, doc, pos, token, extra) {
        const edits = await query(method, doc, pos, token, extra)
        return edits?.map(e => vscode.TextEdit.replace(range(e.range), e.newText))
    }
    context.subscriptions.push(
        vscode.languages.registerDocumentFormattingEditProvider(selector, {
            provideDocumentFormattingEdits: (doc, options, token) => format('formatting', doc, undefined, token, { options })
        }),
        vscode.languages.registerDocumentRangeFormattingEditProvider(selector, {
            provideDocumentRangeFormattingEdits: (doc, selection, options, token) => format('rangeFormatting', doc, undefined, token,
                { range: { start: selection.start, end: selection.end }, options })
        }),
        vscode.languages.registerOnTypeFormattingEditProvider(selector, {
            provideOnTypeFormattingEdits: (doc, pos, ch, options, token) => format('onTypeFormatting', doc, pos, token, { ch, options })
        }, ';', '}'))
    async function search(query, token) {
        if (!client?.ready) return []
        return (await client.request('workspace/symbol', { query }, token) ?? []).map(symbol)
    }
    context.subscriptions.push(
        vscode.languages.registerWorkspaceSymbolProvider({ provideWorkspaceSymbols: search }),
        vscode.languages.registerDefinitionProvider({ scheme: 'file', language: 'csharp' }, {
            async provideDefinition(doc, pos, token) {
                if (!client?.ready || !workspace.isTrusted || !workspace.getWorkspaceFolder(doc.uri)) return
                const word = doc.getWordRangeAtPosition(pos)
                if (!word) return
                const version = doc.version
                const params = { uri: doc.uri.toString(), text: doc.getText(), position: word.start, name: doc.getText(word) }
                const result = await client.request('workspace/contractDefinition', params, token)
                if (result && version === doc.version && !token.isCancellationRequested) return location(result)
            }
        }),
        vscode.languages.registerDocumentSymbolProvider(selector, {
            onDidChangeDocumentSymbol: symbolsChanged.event,
            async provideDocumentSymbols(doc, token) {
                return (await query('documentSymbol', doc, undefined, token))?.map(symbol)
            }
        }),
        vscode.languages.registerReferenceProvider(selector, {
            async provideReferences(doc, pos, context, token) {
                return (await query('references', doc, pos, token, { context }))?.map(location)
            }
        }),
        vscode.languages.registerDefinitionProvider(selector, {
            async provideDefinition(doc, pos, token) {
                const result = await query('definition', doc, pos, token)
                if (result) return Array.isArray(result) ? result.map(location) : location(result)
                const word = doc.getWordRangeAtPosition(pos)
                if (!word || token.isCancellationRequested) return
                const name = doc.getText(word)
                const found = await vscode.commands.executeCommand('vscode.executeWorkspaceSymbolProvider', name)
                return found?.filter(s => s.name === name && s.location.uri.path.endsWith('.cs')).map(s => s.location)
            }
        }),
        vscode.languages.registerFoldingRangeProvider(selector, {
            async provideFoldingRanges(doc, _, token) {
                return (await query('foldingRange', doc, undefined, token))?.map(f => new vscode.FoldingRange(f.startLine, f.endLine))
            }
        }),
        vscode.commands.registerTextEditorCommand('codecontract.definition', async editor => {
            const word = editor.document.getWordRangeAtPosition(editor.selection.active)
            if (!word) return
            const name = editor.document.getText(word)
            const candidates = (await search(name)).filter(s => s.name === name)
                .map(s => ({ label: s.name, description: s.containerName, detail: s.location.uri.fsPath, target: s.location }))
            if (!candidates.length) return window.showInformationMessage('No matching contract declaration found.')
            const pick = candidates.length === 1 ? candidates[0] : await window.showQuickPick(candidates)
            if (pick) await window.showTextDocument(pick.target.uri, { selection: pick.target.range })
        }))
    const log = window.createOutputChannel('CODE Framework Contracts')
    const diagnostics = vscode.languages.createDiagnosticCollection('codecontract')
    context.subscriptions.push(diagnostics)
    context.subscriptions.push(vscode.languages.registerCompletionItemProvider(selector, {
        async provideCompletionItems(doc, pos, token) {
            const items = await query('completion', doc, pos, token)
            return items?.map(i => Object.assign(new vscode.CompletionItem(i.label), i, { kind: i.kind - 1 }))
        }
    }, '=', '.'), vscode.languages.registerHoverProvider(selector, {
        async provideHover(doc, pos, token) {
            const info = await query('hover', doc, pos, token)
            if (info) return new vscode.Hover(new vscode.MarkdownString().appendText(info.contents.value), range(info.range))
        }
    }))
    function publish(method, params) {
        if (method !== 'textDocument/publishDiagnostics') return
        const uri = vscode.Uri.parse(params.uri)
        const doc = workspace.textDocuments.find(d => d.uri.toString() === uri.toString())
        if (params.version != null && doc?.version !== params.version) return
        diagnostics.set(uri, params.diagnostics.map(d => {
            const { start, end } = d.range
            const item = new vscode.Diagnostic(new vscode.Range(start.line, start.character, end.line, end.character), d.message, d.severity - 1)
            item.source = d.source
            item.code = d.code
            return item
        }))
    }
    const dll = context.asAbsolutePath('Server/CODE.Framework.Services.Dsl.LanguageServer.dll')
    const open = doc => {
        if (client?.ready && matches(doc))
            client.send('textDocument/didOpen', { textDocument: { ...identifier(doc), languageId: doc.languageId, text: doc.getText() } })
    }
    async function start() {
        diagnostics.clear()
        const rpc = new Rpc(dll, publish, () => {
            if (client !== rpc) return
            client = undefined
            diagnostics.clear()
            if (++attempts <= 3) restart = setTimeout(start, attempts * 500)
            else window.showErrorMessage('Contract server stopped. Check the .NET 10 runtime and run Restart Contract Server.')
        }, text => log.append(text))
        client = rpc
        const timeout = setTimeout(() => rpc.child.kill(), 15000)
        try {
            await rpc.request('initialize', { processId: process.pid, rootUri: workspace.workspaceFolders?.[0]?.uri.toString() ?? null,
                workspaceFolders: workspace.workspaceFolders?.map(f => ({ uri: f.uri.toString(), name: f.name })) ?? null,
                initializationOptions: { trusted: workspace.isTrusted, contractLenses: true }, capabilities: {} })
            if (client !== rpc) return
            rpc.send('initialized', {})
            rpc.ready = true
            workspace.textDocuments.forEach(open)
            symbolsChanged.fire()
            refreshPreviews()
        } catch (error) {
            log.appendLine(error.message)
            rpc.child.kill()
        } finally {
            clearTimeout(timeout)
        }
    }
    context.subscriptions.push(log, workspace.onDidOpenTextDocument(open),
        workspace.onDidChangeTextDocument(({ document }) => {
            if (client?.ready && matches(document))
                client.send('textDocument/didChange', { textDocument: identifier(document), contentChanges: [{ text: document.getText() }] })
        }),
        workspace.onDidCloseTextDocument(doc => {
            if (client?.ready && matches(doc)) client.send('textDocument/didClose', { textDocument: identifier(doc) })
        }),
        workspace.onDidSaveTextDocument(doc => {
            if (client?.ready && matches(doc)) client.send('textDocument/didSave', { textDocument: identifier(doc) })
        }),
        vscode.commands.registerCommand('codecontract.restart', async () => {
            await deactivate()
            attempts = 0
            await start()
        }))
    const refreshPreviews = require('./preview')(context, selector, query)
    const watcher = workspace.createFileSystemWatcher('**/*.{csproj,codecontract,codecontract.inputs,props,targets}')
    const pending = new Map()
    let timer
    function changed(uri, type) {
        if (!workspace.isTrusted || !client?.ready) return
        pending.set(uri.toString(), { uri: uri.toString(), type })
        clearTimeout(timer)
        timer = setTimeout(() => {
            if (client?.ready) client.send('workspace/didChangeWatchedFiles', { changes: [...pending.values()] })
            pending.clear()
        }, 150)
    }
    const restartClient = () => vscode.commands.executeCommand('codecontract.restart')
    context.subscriptions.push(watcher, watcher.onDidCreate(uri => changed(uri, 1)), watcher.onDidChange(uri => changed(uri, 2)),
        watcher.onDidDelete(uri => changed(uri, 3)), { dispose: () => clearTimeout(timer) },
        workspace.onDidGrantWorkspaceTrust(restartClient), workspace.onDidChangeWorkspaceFolders(restartClient))
    return start().then(() => ({ ready: () => client?.ready === true }))
}

async function deactivate() {
    clearTimeout(restart)
    const previous = client
    client = undefined
    await previous?.stop()
}
module.exports = { activate, deactivate }
