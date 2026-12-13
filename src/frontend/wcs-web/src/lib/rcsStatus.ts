/**
 * The ONE place that classifies the AMR `status` of the RCS queryAgvStatus answer (data[].status, RCS-2000 API Developer Guide V3.3, Appendix B, pp. 77-78 - checked in CR-027).
 * It is NOT the API `code` of the response (Appendix A: 0 succeeded, 1 failed, 6 no need to resend, 99 unknown error): that one only says whether the query worked.
 *
 * CR-153: the table "Device status" of the RCS (rcsDeviceStatus.ts, type Agv Status) names 163 codes; a code that table does not list is kept as the raw text and classified "Unknown":
 * it is never treated as normal, idle or a fault. A listed code with no approved category (for example 246 Standby) is also "Unknown" but is named.
 */
import type { MsgKey } from '../i18n'
import { DEVICE_STATUS, type DeviceStatusEntry } from './rcsDeviceStatus'

export type StatusCategory = 'Idle' | 'Working' | 'Done' | 'Charging' | 'Stopped' | 'Fault' | 'Unknown'

/** The 30 codes of the RCS-2000 API Guide (Appendix B); their label is the i18n key agv.amrStatus_<code>. Kept as the baseline: the Device status table must agree with it. */
export const DOCUMENTED_STATUS: Readonly<Record<string, Exclude<StatusCategory, 'Unknown'>>> = {
  1: 'Done',        // task completed
  2: 'Working',     // executing task
  3: 'Fault',       // abnormal task
  4: 'Idle',        // idle, no task
  5: 'Stopped',     // robot stopped
  6: 'Working',     // lifting the rack
  7: 'Charging',    // charging
  8: 'Working',     // curve movement
  9: 'Charging',    // full charge maintenance
  11: 'Fault', 12: 'Fault', 13: 'Fault', 14: 'Fault', 15: 'Fault', 16: 'Fault', 17: 'Fault', 18: 'Fault', 20: 'Fault', 21: 'Fault',
  23: 'Fault', 24: 'Fault', 25: 'Fault', 26: 'Fault', 27: 'Fault', 28: 'Fault', 29: 'Fault', 30: 'Fault', 31: 'Fault', 33: 'Fault', 34: 'Fault',
}

/** `raw` is the value exactly as the RCS sent it (never altered); an empty / missing value has no category (null). */
export function classifyStatus(raw: string | null | undefined): { raw: string | null; category: StatusCategory | null; documented: boolean } {
  if (raw === null || raw === undefined || raw.trim() === '') return { raw: null, category: null, documented: false }
  const key = raw.trim()
  const e = deviceStatus(key)
  return e ? { raw, category: e.c, documented: true } : { raw, category: 'Unknown', documented: false }
}

/** The Device status table entry of a code (own keys only: 'constructor' is not a code). */
export function deviceStatus(raw: string | null | undefined): DeviceStatusEntry | null {
  const key = (raw ?? '').trim()
  return Object.prototype.hasOwnProperty.call(DEVICE_STATUS, key) ? DEVICE_STATUS[key] : null
}

/**
 * CR-153: one text for an AMR status: "16 · Lỗi nâng/hạ (Lifting exception)" (Vietnamese name, then the English name of the table), and a tooltip with the condition that raises
 * the code in both languages. `tr` is the app's translator; `viName` is the app's own label of the code when it has one (the codes of the API guide). In the English UI the two names
 * are the same and are shown once.
 */
export function describeStatus(raw: string, tr: (key: MsgKey) => string, viName?: string): { text: string; title: string | undefined; entry: DeviceStatusEntry } | null {
  const e = deviceStatus(raw)
  if (!e) return null
  const code = raw.trim()
  const vi = viName || tr(`devStatus.n${code}` as MsgKey)
  const text = `${code} · ${vi.toLowerCase() === e.en.toLowerCase() ? vi : `${vi} (${e.en})`}`
  const cv = e.ce ? tr(`devStatus.c${code}` as MsgKey) : null
  const title = e.ce && cv ? (cv === e.ce ? e.ce : `${cv}\n${e.ce}`) : undefined
  return { text, title, entry: e }
}
