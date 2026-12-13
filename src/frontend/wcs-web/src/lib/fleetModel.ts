import type { FleetAmr, FleetView } from '../api/fleetTypes'
import { t, type MsgKey } from '../i18n'
import { classifyStatus, deviceStatus, type StatusCategory } from './rcsStatus'

/** A reported number, or null when it is missing or not a number (nothing is filled in). */
export function num(v: string | null | undefined): number | null {
  if (v === null || v === undefined || v.trim() === '') return null
  const n = Number(v)
  return Number.isFinite(n) ? n : null
}

/** Battery percent 0-100, or null when the RCS gave nothing usable (an out-of-range value is not shown as a battery level). */
export function batteryPercent(v: string | null | undefined): number | null {
  const n = num(v)
  return n !== null && n >= 0 && n <= 100 ? n : null
}

/** An AMR is "moving" only when the RCS reports a speed above zero in current data. */
export const isMoving = (a: FleetAmr): boolean => a.state === 'Fresh' && (num(a.speed) ?? 0) > 0

/**
 * CR-109 (project owner): the AMRs of the LAST successful answer of the RCS (or of the RCS simulator when the simulation is on). An AMR that left the answer ("Missing") keeps its row
 * but is neither counted nor shown, except through the "Missing" data filter of the AMR monitoring.
 */
export const reportedAmrs = (f: FleetView | null | undefined): FleetAmr[] => (f?.amrs ?? []).filter((a) => a.state !== 'Missing')

/** CR-109: an AMR that works now: a WCS task is linked to it, or the RCS reports a working status. */
export const isWorking = (a: FleetAmr): boolean => a.activeTaskId !== null || classifyStatus(a.status).category === 'Working'

/** CR-109: an AMR ready for work: current data, no task, and the RCS reports it idle or done. */
export const isWaiting = (a: FleetAmr): boolean => a.state === 'Fresh' && !isWorking(a) && ['Idle', 'Done'].includes(classifyStatus(a.status).category ?? '')

export interface FleetKpis { total: number; updating: number; old: number; moving: number; abnormal: number; unknownStatus: number; avgBattery: number | null; batterySamples: number }

/** Every figure is counted from the AMRs of the last RCS answer (CR-109); nothing is assumed. Old = stale data. Abnormal = a documented fault status or a status that is not classified. */
export function computeKpis(f: FleetView): FleetKpis {
  const amrs = reportedAmrs(f)
  const cats = amrs.map((a) => classifyStatus(a.status).category)
  const bat = amrs.map((a) => batteryPercent(a.battery)).filter((x): x is number => x !== null)
  return {
    total: amrs.length,
    updating: amrs.filter((a) => a.state === 'Fresh').length,
    old: amrs.filter((a) => a.state !== 'Fresh').length,
    moving: amrs.filter(isMoving).length,
    abnormal: cats.filter((c) => c === 'Fault' || c === 'Unknown').length,
    unknownStatus: cats.filter((c) => c === 'Unknown').length,
    avgBattery: bat.length === 0 ? null : Math.round((bat.reduce((s, x) => s + x, 0) / bat.length) * 10) / 10,
    batterySamples: bat.length,
  }
}

export interface FleetFilter { text: string; category: StatusCategory | 'NoStatus' | ''; map: string; data: FleetAmr['state'] | '' }
export const NO_FILTER: FleetFilter = { text: '', category: '', map: '', data: '' }

/** By robot code / raw status code / business AGV code (text), status category, map and data freshness. */
export function filterAmrs(amrs: readonly FleetAmr[], f: FleetFilter): FleetAmr[] {
  const q = f.text.trim().toLowerCase()
  return amrs.filter((a) => {
    if (q && ![a.robotCode, a.status ?? '', deviceStatus(a.status) ? t(`devStatus.n${a.status?.trim()}` as MsgKey) : '', deviceStatus(a.status)?.en ?? '', a.linkedAgvCode ?? '', a.mapCode ?? ''].some((s) => s.toLowerCase().includes(q))) return false
    if (f.category) {
      const c = classifyStatus(a.status).category
      if (f.category === 'NoStatus' ? c !== null : c !== f.category) return false
    }
    if (f.map && (a.mapCode ?? '') !== f.map) return false
    if (f.data && a.state !== f.data) return false
    return true
  })
}

export const distinctMaps = (amrs: readonly FleetAmr[]): string[] => [...new Set(amrs.map((a) => a.mapCode).filter((m): m is string => !!m))].sort()
