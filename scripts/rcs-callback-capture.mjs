// CR-080 / E3: a stand-alone RECORDER of RCS callbacks for the sub task experiment. It only listens and answers {"code":"0"}: it sends nothing to the RCS, a PLC or WCS,
// and it does not use WCS (no Real mode, no database). Every request is appended as it arrived (headers and raw body; token / authorization values masked) to a folder OUTSIDE the repository.
//   node scripts/rcs-callback-capture.mjs [--port 8080] [--out <folder>]
// While it runs, type a note and press Enter to record what you did or saw ("continue seq 2 sent from the RCS web", "AMR stopped at E1"): it gets the same clock as the callbacks.
import http from 'node:http'
import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'
import readline from 'node:readline'

const arg = (name, fallback) => { const i = process.argv.indexOf(name); return i > 0 && process.argv[i + 1] ? process.argv[i + 1] : fallback }
const port = Number(arg('--port', '8080'))
const out = path.resolve(arg('--out', path.join(process.env.LOCALAPPDATA || os.homedir(), 'ETEK-WCS', 'rcs-capture')))
const repo = path.resolve(path.dirname(new URL(import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1')), '..')
if ((out + path.sep).startsWith(repo + path.sep)) { console.error('The output folder must be outside the repository: captures contain internal addresses.'); process.exit(1) }
fs.mkdirSync(out, { recursive: true })
const file = path.join(out, `capture-${new Date().toISOString().replace(/[:.]/g, '-')}.jsonl`)
const MAX = 1_000_000
const mask = (text) => text.replace(/("(?:token\w*|password|secret\w*|authorization)"\s*:\s*)"[^"]+"/gi, '$1"***"')
const write = (entry) => fs.appendFileSync(file, JSON.stringify(entry) + '\n')
const stamp = () => { const d = new Date(); return { at: d.toISOString(), local: `${d.toTimeString().slice(0, 8)}.${String(d.getMilliseconds()).padStart(3, '0')}` } }

http.createServer((req, res) => {
  const chunks = []; let size = 0
  req.on('data', (c) => { size += c.length; if (size <= MAX) chunks.push(c) })
  req.on('end', () => {
    const when = stamp(); const raw = Buffer.concat(chunks).toString('utf8')
    let parsed = null; try { parsed = JSON.parse(raw) } catch { /* kept as text */ }
    const headers = Object.fromEntries(Object.entries(req.headers).map(([k, v]) => [k, /authorization|token|cookie|secret/i.test(k) ? '***' : v]))
    const reply = { code: '0', message: 'successful', reqCode: parsed?.reqCode ?? '' }
    try { write({ type: 'callback', ...when, method: req.method, path: req.url, from: req.socket.remoteAddress, headers, body: mask(raw), truncated: size > MAX, reply }) }
    catch (e) { console.error('NOT SAVED:', e.message); res.writeHead(500); res.end(); return }
    res.writeHead(200, { 'Content-Type': 'application/json' }); res.end(JSON.stringify(reply))
    console.log(`${when.local}  ${req.method} ${req.url}  method=${parsed?.method ?? '-'}  pos=${parsed?.currentPositionCode ?? '-'}  task=${parsed?.taskCode ?? '-'}  reqCode=${parsed?.reqCode ?? '-'}`)
  })
}).listen(port, '0.0.0.0', () => console.log(`Recording callbacks on port ${port} -> ${file}\nType a note + Enter to record it. Ctrl+C to stop.`))

readline.createInterface({ input: process.stdin }).on('line', (text) => { if (!text.trim()) return; const when = stamp(); write({ type: 'note', ...when, text: text.trim() }); console.log(`${when.local}  NOTE ${text.trim()}`) })
