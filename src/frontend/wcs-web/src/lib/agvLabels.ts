import { useEffect, useSyncExternalStore } from 'react'
import { api } from '../api/client'
import type { RcsAgv } from '../api/rcsAgvTypes'

/**
 * CR-158: the AGV table (robot code - number sent to the PLC - display name) as one shared, lazily loaded list. Every screen that names a robot
 * writes "AGV1 (22444)" through <see cref="labelOfAgv"/>; a code that is not in the table is shown as the bare code.
 */
let rows: RcsAgv[] = []
let inFlight: Promise<void> | null = null
let loaded = false
const listeners = new Set<() => void>()

const subscribe = (l: () => void) => { listeners.add(l); return () => { listeners.delete(l) } }
const snapshot = () => rows

/** Loads the table again (after an Admin changed it, or on the first use). Never throws: a failed load leaves the codes bare. */
export function refreshAgvs(): Promise<void> {
  inFlight ??= api.rcsAgvs().then((r) => { rows = r; loaded = true; listeners.forEach((l) => l()) }).catch(() => { /* not signed in or offline: labels stay bare */ }).finally(() => { inFlight = null })
  return inFlight
}

/** "AGV1 (22444)" for a listed robot code, the bare code for an unlisted one, '' for none. */
export function labelOfAgv(list: readonly RcsAgv[], code: string | null | undefined): string {
  const c = (code ?? '').trim()
  if (!c) return ''
  const row = list.find((x) => x.robotCode.toLowerCase() === c.toLowerCase())
  return row ? row.label : c
}

/** The shared AGV table and a label function that re-renders the component when the table loads or changes. */
export function useAgvLabel(): (code: string | null | undefined) => string {
  const list = useSyncExternalStore(subscribe, snapshot)
  useEffect(() => { if (!loaded) void refreshAgvs() }, [])
  return (code) => labelOfAgv(list, code)
}

export function useAgvs(): readonly RcsAgv[] {
  const list = useSyncExternalStore(subscribe, snapshot)
  useEffect(() => { if (!loaded) void refreshAgvs() }, [])
  return list
}
