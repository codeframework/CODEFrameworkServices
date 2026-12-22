const assert = require('node:assert/strict')
const { test } = require('node:test')
const path = require('node:path')
const Rpc = require('../VSCode/rpc')
const dll = path.resolve(__dirname, '../LanguageServer/bin/Release/net10.0/CODE.Framework.Services.Dsl.LanguageServer.dll')

test('fragmented and joined UTF-8 responses', () => {
    const rpc = Object.create(Rpc.prototype)
    rpc.buffer = Buffer.alloc(0)
    const messages = []
    const body = JSON.stringify({ method: 'note', params: 'é🌎' })
    const frame = Buffer.from('Content-Length: ' + Buffer.byteLength(body) + '\r\n\r\n' + body)
    const receive = (_, value) => messages.push(value)
    rpc.consume(frame.subarray(0, -4), receive)
    rpc.consume(Buffer.concat([frame.subarray(-4), frame]), receive)
    assert.deepEqual(messages, ['é🌎', 'é🌎'])
})

test('startup, cancellation and shutdown', { timeout: 15000 }, async t => {
    let closed
    const exit = new Promise(resolve => { closed = resolve })
    const rpc = new Rpc(dll, () => {}, closed, () => {})
    t.after(() => rpc.child.kill())
    await assert.rejects(rpc.request('before', {}), /not running/)
    const init = await rpc.request('initialize', { rootUri: null, capabilities: {} })
    assert.ok(init.capabilities.textDocumentSync)
    rpc.send('initialized', {})
    let cancel
    const pending = rpc.request('unknown', {}, { onCancellationRequested: callback => { cancel = callback } })
    cancel()
    assert.equal(await pending, undefined)
    await assert.rejects(rpc.request('unknown', {}), /Unknown method/)
    await rpc.stop()
    await exit
    assert.equal(rpc.child.exitCode, 0)
})
