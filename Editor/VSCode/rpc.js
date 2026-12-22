'use strict'
const { spawn } = require('node:child_process')
const path = require('node:path')

class Rpc {
    pending = new Map()
    sequence = 0
    buffer = Buffer.alloc(0)

    constructor(dll, onNotification, onClose, log) {
        this.child = spawn('dotnet', [dll], { cwd: path.dirname(dll), windowsHide: true })
        this.child.once('error', () => this.close(onClose))
        this.child.once('close', () => this.close(onClose))
        this.child.stdin.on('error', () => this.child.kill())
        this.child.stderr.on('data', data => log(data.toString()))
        this.child.stdout.on('data', data => {
            try {
                this.consume(data, onNotification)
            } catch {
                log('Invalid server response.')
                this.child.kill()
            }
        })
    }

    close(onClose) {
        if (this.closed) return
        this.closed = true
        for (const request of this.pending.values()) request.reject(new Error('Server stopped'))
        this.pending.clear()
        onClose()
    }

    consume(data, notify) {
        this.buffer = Buffer.concat([this.buffer, data])
        while (this.buffer.length) {
            const end = this.buffer.indexOf('\r\n\r\n')
            if (end < 0) return
            const size = Number(/Content-Length: (\d+)/i.exec(this.buffer.toString('ascii', 0, end))[1])
            if (this.buffer.length < end + 4 + size) return
            const message = JSON.parse(this.buffer.toString('utf8', end + 4, end + 4 + size))
            this.buffer = this.buffer.subarray(end + 4 + size)
            if (message.method) notify(message.method, message.params)
            else {
                const pending = this.pending.get(message.id)
                this.pending.delete(message.id)
                if (message.error) pending?.reject(new Error(message.error.message))
                else pending?.resolve(message.result)
            }
        }
    }

    send(method, params, id) {
        if (this.closed) throw new Error('Server stopped')
        const body = JSON.stringify({ jsonrpc: '2.0', method, params, id })
        this.child.stdin.write('Content-Length: ' + Buffer.byteLength(body) + '\r\n\r\n' + body)
    }

    async request(method, params, token) {
        if (token?.isCancellationRequested) return
        const id = ++this.sequence
        let subscription
        try {
            return await new Promise((resolve, reject) => {
                this.pending.set(id, { resolve, reject })
                this.send(method, params, id)
                subscription = token?.onCancellationRequested(() => {
                    if (!this.pending.delete(id)) return
                    this.send('$/cancelRequest', { id })
                    resolve(undefined)
                })
            })
        } finally {
            subscription?.dispose()
            this.pending.delete(id)
        }
    }

    async stop() {
        if (this.closed) return
        const timer = setTimeout(() => this.child.kill(), 2000)
        this.child.once('close', () => clearTimeout(timer))
        try {
            await this.request('shutdown', null)
            this.send('exit')
            this.child.stdin.end()
        } catch {
            this.child.kill()
        }
    }
}
module.exports = Rpc
