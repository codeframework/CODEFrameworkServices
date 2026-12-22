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
                initializationOptions: { trusted: workspace.isTrusted }, capabilities: {} })
            if (client !== rpc) return
            rpc.send('initialized', {})
            rpc.ready = true
            workspace.textDocuments.forEach(open)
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
    return start().then(() => ({ ready: () => client?.ready === true }))
}

async function deactivate() {
    clearTimeout(restart)
    const previous = client
    client = undefined
    await previous?.stop()
}
module.exports = { activate, deactivate }
