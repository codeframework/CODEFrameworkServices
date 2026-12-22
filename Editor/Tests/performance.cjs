const path = require('node:path')
const os = require('node:os')
const { pathToFileURL } = require('node:url')
const { performance } = require('node:perf_hooks')
const assert = require('node:assert/strict')
const Rpc = require('../VSCode/rpc')
const server = path.resolve(__dirname, '../LanguageServer/bin/Release/net10.0/CODE.Framework.Services.Dsl.LanguageServer.dll')
const uri = i => pathToFileURL(path.resolve(__dirname, 'Performance' + i + '.codecontract')).href
const percentiles = times => {
    times.sort((a, b) => a - b)
    return { median: times[9], p95: times[18] }
}

async function measure() {
    const start = performance.now()
    let accept
    const rpc = new Rpc(server, (method, report) => {
        if (method === 'textDocument/publishDiagnostics' && report.uri === uri(0)) accept?.(report)
    }, () => {}, () => {})
    const timeout = setTimeout(() => rpc.child.kill(), 30000)
    try {
        await rpc.request('initialize', { capabilities: {} })
        rpc.send('initialized', {})
        const startup = performance.now() - start
        const begin = performance.now()
        const documents = 100
        const source = 'enum State { Pending, Ready }\ndata Item {\n State Status = Ready;\n}'
        for (let i = 0; i < documents; ++i) {
            const text = i ? 'data Item' + i + ' { int Count; }' : source
            rpc.send('textDocument/didOpen', { textDocument: { uri: uri(i), version: 1, text } })
        }
        assert.equal((await rpc.request('workspace/symbol', { query: 'Item' })).length, documents)
        const index = performance.now() - begin
        const completion = [], diagnostics = []
        for (let version = 2; version < 22; ++version) {
            const before = performance.now()
            const report = new Promise(resolve => {
                accept = item => { if (item.version === version) resolve(item) }
            })
            const textDocument = { uri: uri(0), version }
            rpc.send('textDocument/didChange', { textDocument, contentChanges: [{ text: source + '\n'.repeat(version) }] })
            const values = await rpc.request('textDocument/completion', { textDocument, position: { line: 2, character: 15 } })
            assert.equal(values[0].label, 'Pending')
            completion.push(performance.now() - before)
            assert.deepEqual((await report).diagnostics, [])
            diagnostics.push(performance.now() - before)
        }
        const result = { cpu: os.cpus()[0].model, arch: os.arch(), documents, startup, index, completion: percentiles(completion), diagnostics: percentiles(diagnostics) }
        if (process.platform === 'win32') {
            result.peakBytes = Number(require('node:child_process').execFileSync('powershell.exe',
                ['-NoProfile', '-Command', '(Get-Process -Id ' + rpc.child.pid + ').PeakWorkingSet64'], { windowsHide: true }).toString().trim())
            assert.ok(result.peakBytes > 0)
        }
        console.log(JSON.stringify(result))
        assert.ok(result.completion.p95 < 500 && result.diagnostics.p95 < 1000 && startup < 5000 && index < 5000, 'Review latency before releasing')
    } finally {
        clearTimeout(timeout)
        await rpc.stop()
    }
}

measure().catch(error => { console.error(error); process.exitCode = 1 })
