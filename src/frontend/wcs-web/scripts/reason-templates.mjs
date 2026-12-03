// CR-120: the English sentences the backend builds as DISPLAY DATA (order / leg reasons, routing event details, PLC signal results, step notes, process validation
// problems) and stores or returns as they are. Every one needs a Vietnamese template in src/i18n/reasonTemplates.ts (checked by check-i18n.mjs, section 3h).
// A template is the sentence with every interpolated value as {}; a leading reason code ("PORT_HELD: ") is not part of it (codes stay as they are).
import fs from 'node:fs'
import path from 'node:path'

/** Backend files whose sentences reach the UI as text (paths relative to src/backend). Exceptions are not scanned: the UI translates their error code. */
export const REASON_SOURCES = [
  'WCS.Application/Routing/RouteEngine.cs', 'WCS.Application/Routing/RouteEngine.Exchange.cs', 'WCS.Application/Routing/RouteEngine.Receive.cs',
  'WCS.Application/Routing/RouteConditionEvaluator.cs', 'WCS.Application/Routing/PlcSignalHandshake.cs', 'WCS.Application/Routing/PlcSimulationService.cs',
  'WCS.Application/Routing/PlcRequestService.cs', 'WCS.Application/Routing/RealPlcCycle.cs', 'WCS.Application/Routing/RcsPlanHandshake.cs',
  'WCS.Application/Routing/StationTransactionService.cs', 'WCS.Application/Routing/ProcessValidator.cs', 'WCS.Domain/Routing',
  'WCS.Application/RealDispatch/RealDispatchOptions.cs', 'WCS.Application/RuntimeSettings/RuntimeSettingsService.cs',
]

const SKIP_LINE = /^\s*(\/\/|\*|\/\*)|\bthrow\b|AppException\.|Exception\(|FieldError\(|\bBad\(|Refused\(|\.Log(Information|Warning|Error|Critical|Debug)\(|nameof\(|\[GeneratedRegex|Regex\(|logger\./
const WORDS = /\b(the|is|has|no|not|of|a|an|to|was|are|be|been|by|for|with|from|at|this|that|its|yet|only|when|after|before|until|cannot|could|and|or|in|on)\b/i
/** A reason that changes the state of an order / leg / transaction is shown even when it is short ("Accepted", "Rack dropped"). */
const STATE_LINE = /TransitionTo\(|\bEvent\(|HoldWithRack\(|ExchangeWait\(|NoCandidateAsync\(|\bReject\(|\bLog\(station/

function files(backend) {
  const out = []
  const walk = (p) => { const s = fs.statSync(p); if (s.isDirectory()) { for (const e of fs.readdirSync(p)) walk(path.join(p, e)) } else if (p.endsWith('.cs')) out.push(p) }
  for (const r of REASON_SOURCES) { const p = path.join(backend, r); if (fs.existsSync(p)) walk(p) }
  return out
}

/** The text of one C# literal as a template: interpolation holes -> {}, escaped quotes restored. NULL = not a whole literal (a hole contains a nested string). */
function template(raw, interpolated) {
  let s = raw.replace(/\\"/g, '"').replace(/\\n/g, ' ')
  if (!interpolated) return s
  let out = '', depth = 0
  for (let i = 0; i < s.length; i++) {
    const c = s[i]
    if (depth === 0 && c === '{' && s[i + 1] === '{') { out += '{'; i++; continue }
    if (depth === 0 && c === '}' && s[i + 1] === '}') { out += '}'; i++; continue }
    if (c === '{') { if (depth === 0) out += '{}'; depth++; continue }
    if (c === '}') { if (depth === 0) return null; depth--; continue }
    if (depth === 0) out += c
  }
  return depth === 0 ? out : null
}

/** Strips the leading reason codes, the way the UI does before it looks a sentence up. */
export const stripCodes = (s) => { let x = s; for (;;) { const m = /^([A-Z][A-Z0-9_]*[A-Z0-9]|\{\}): /.exec(x); if (!m) return x; x = x.slice(m[0].length) } }

export function extractReasonTemplates(backend) {
  const found = new Map()
  for (const f of files(backend)) {
    const lines = fs.readFileSync(f, 'utf8').replace(/\r\n/g, '\n').split('\n')
    lines.forEach((line, i) => {
      if (SKIP_LINE.test(line)) return
      // literals of one line: $"..." or "..." (a nested string inside a hole makes the literal unreadable here: it is skipped)
      for (const m of line.matchAll(/(\$?)"((?:[^"\\]|\\.)*)"/g)) {
        const t = template(m[2], m[1] === '$')
        if (t === null) continue
        const s = stripCodes(t.trim())
        if (!s || /^[}()\s:;,.\-]/.test(s) || /^[A-Z][A-Z0-9_]+$/.test(s) || /^[\w.]+$/.test(s) && !STATE_LINE.test(line)) continue
        const words = s.split(/\s+/).length
        if (!(words >= 3 && WORDS.test(s)) && !(STATE_LINE.test(line) && words >= 2 && /^[A-Z]/.test(s))) continue
        if (/^(SELECT|UPDATE|INSERT|DELETE)\b|https?:|^\/api|^\w+=|\{\}\s*\{\}\s*$/.test(s)) continue
        if (!found.has(s)) found.set(s, `${path.relative(backend, f).replaceAll('\\', '/')}:${i + 1}`)
      }
    })
  }
  return found
}

// node scripts/reason-templates.mjs : prints the templates (for maintenance)
if (process.argv[1] && import.meta.url.endsWith(path.basename(process.argv[1]))) {
  const backend = path.resolve(path.dirname(new URL(import.meta.url).pathname.replace(/^\/(\w:)/, '$1')), '..', '..', '..', 'backend')
  for (const [s, at] of [...extractReasonTemplates(backend)].sort((a, b) => a[0].localeCompare(b[0]))) console.log(`${at}\t${s}`)
}
