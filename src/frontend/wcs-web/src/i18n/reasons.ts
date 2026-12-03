/**
 * CR-120: shows a sentence the backend stored in English (a reason, an event detail, a signal result) in the chosen language. The stored text is never changed;
 * a sentence that is not known is shown as it is (the original stays available, e.g. in a tooltip). Reason codes ("PORT_HELD", "EXCHANGE_NO_PARTNER") stay as they are.
 *
 * A reason is often composed: "s1: PORT_HELD: No usable destination - B1: the station has not asked to receive a Full rack; P1: disabled or unknown".
 * It is read from the outside in: a whole known sentence first, then the step key, the reason codes and location prefixes, the headline " - " list, the "; " parts.
 */
import { getLang } from './core'
import { REASON_VI, REASON_WORD_VI } from './reasonTemplates'

interface Compiled { re: RegExp; vi: string; strong: boolean; leading: boolean }
let compiled: Compiled[] | null = null

const escape = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')

function templates(): Compiled[] {
  if (compiled) return compiled
  compiled = Object.entries(REASON_VI)
    // the most specific first: more fixed text, then fewer values
    .sort(([a], [b]) => b.replace(/\{\}/g, '').length - a.replace(/\{\}/g, '').length || a.split('{}').length - b.split('{}').length)
    // a value that OPENS a sentence is one word (a code, a location, a step): otherwise "{} port {} is held…" would swallow "No usable destination - A1:" as its first value
    .map(([en, vi]) => ({ re: new RegExp('^' + en.split('{}').map(escape).map((p, i) => (i === 0 ? p : (i === 1 && en.startsWith('{}') ? '(\\S+)' : '(.+?)') + p)).join('') + '$', 's'), vi, strong: en.replace(/\{\}/g, '').length >= 12, leading: en.startsWith('{}') }))
  return compiled
}

const STEP = /^([a-z][\w-]*): (.+)$/s                       // "s1: ..." (step keys are lower case)
const CODE = /^([A-Z][A-Z0-9_]*[A-Z0-9]:) (.+)$/s           // "PORT_HELD: ...", "B1: ..." (codes and locations are upper case)

const CODE_LIST = /^[A-Z0-9][\w-]*( or [A-Z0-9][\w-]*)+$/   // "D1 or D2"

function word(s: string): string | null { return REASON_WORD_VI[s] ?? (CODE_LIST.test(s) ? s.split(' or ').join(' hoặc ') : null) }

/** strong = only templates with enough fixed text: a short one ("{} by {}") could otherwise swallow a composed sentence. */
function whole(s: string, depth: number, strong: boolean): string | null {
  const w = word(s)
  if (w !== null) return w
  for (const t of templates()) {
    if (strong && !t.strong) continue
    if (t.leading && CODE.test(s)) continue   // "A1: …" / "PORT_HELD: …": the prefix is taken off first
    const m = t.re.exec(s)
    if (!m) continue
    const values = m.slice(1).map((v) => translate(v, depth + 1))
    return t.vi.replace(/\{(\d+)\}/g, (_, i: string) => values[Number(i)] ?? '')
  }
  return null
}

function translate(s: string, depth = 0): string {
  if (!s || depth > 6) return s
  const known = whole(s, depth, true)
  if (known !== null) return known
  let m = STEP.exec(s)
  if (m) return `${m[1]}: ${translate(m[2], depth + 1)}`
  m = CODE.exec(s)
  if (m) return `${m[1]} ${translate(m[2], depth + 1)}`
  const dash = s.indexOf(' - ')
  if (dash > 0) return `${translate(s.slice(0, dash), depth + 1)} - ${translate(s.slice(dash + 3), depth + 1)}`
  if (s.includes('; ')) return s.split('; ').map((p) => translate(p, depth + 1)).join('; ')
  return whole(s, depth, false) ?? s
}

/** The sentence in the chosen language. English: the stored text. */
export function describeReason(text: string | null | undefined): string {
  if (!text) return ''
  return getLang() === 'en' ? text : translate(text.trim())
}
