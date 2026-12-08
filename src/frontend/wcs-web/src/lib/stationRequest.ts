import type { StationBoardRow } from '../api/routingTypes'

/** CR-145: what the monitor shows for a station that asks for something. Pure and display only: nothing here is sent to WCS, the PLC or the RCS. */
export type RequestAnimation = 'wait' | 'lift' | 'lower'
export interface RequestBadge { station: string; location: string; kind: 'PICK' | 'DROP'; rack: 'Full' | 'Empty' | null; animation: RequestAnimation }

/** PLC_MissionRequest 1 = the station asks to give a rack (PICK), 2 = to receive one (DROP). Any other value shows nothing. */
export function requestBadge(row: StationBoardRow): RequestBadge | null {
  if (row.request !== 1 && row.request !== 2) return null
  const kind = row.request === 1 ? 'PICK' : 'DROP'
  // the declared role gives the rack of a PICK (CNC: full, QC: empty). A DROP never states a rack; a station without a role states none
  const rack = kind === 'PICK' ? (row.stationRole === 'CncStation' ? 'Full' : row.stationRole === 'AutoQcStation' ? 'Empty' : null) : null
  // the AMR is at the station and the step is under way: the rack is lifted (PICK) or lowered (DROP); before that the request waits
  const atStation = row.orderId !== null && row.phase === (kind === 'PICK' ? 'Pick' : 'Drop') && (row.stage === 'Continuing' || row.stage === 'AwaitCompletion')
  return { station: row.station, location: row.location, kind, rack, animation: atStation ? (kind === 'PICK' ? 'lift' : 'lower') : 'wait' }
}

export const requestBadges = (rows: StationBoardRow[]): RequestBadge[] => rows.flatMap((r) => { const b = requestBadge(r); return b ? [b] : [] })
