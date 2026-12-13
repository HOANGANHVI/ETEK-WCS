import type { StationBoardRow } from '../api/routingTypes'

export type Tone = 'ok' | 'warn' | 'bad' | 'info' | 'muted'

/** CR-127: red = an error at the station, amber = a person is needed or the step waits too long, blue = running, grey = idle. */
export function stationTone(r: StationBoardRow): Tone {
  if (r.state === 'Fault' || r.state === 'Failed' || r.state === 'Error') return 'bad'
  if (r.state === 'RequestLost' || r.state === 'ManualTrigger' || r.overdue) return 'warn'
  return r.state === 'Running' ? 'info' : 'muted'
}

export const needsAction = (r: StationBoardRow): boolean => stationTone(r) === 'bad' || stationTone(r) === 'warn'
