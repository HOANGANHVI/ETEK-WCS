import type { SimMonitor, SimSignalEntry, SimStation } from '../api/simTypes'

/** CR-077: the handshake signals of the IO map of 22/11/2026 and the values the map defines for the PLC side. */
const VALUES: Record<string, number[]> = { PLC_MissionRequest: [0, 1, 2, 10], PLC_ReaddyTranfer: [0, 1, 2, 10], PLC_MissionCompleted: [0, 1, 2] }

export const HANDSHAKE_SIGNALS = {
  requestTransfer: 'AGV_RequestTranfer',
  transferCompleted: 'AGV_TranferCompleted',
  values: (signal: string): number[] | undefined => VALUES[signal],
}
/** The two WCS signals that share one register per station. */
export const REGISTER_SIGNALS = ['AGV_RequestTranfer', 'AGV_TranferCompleted']

export const lastEntry = (m: SimMonitor, station: string, signal: string): SimSignalEntry | undefined =>
  m.history.find((e) => e.station === station && e.signal === signal && e.result !== 'Waiting')

export const waitingStations = (m: SimMonitor) => m.stations.filter((s) => !!s.session?.waitingSignal)

export const resultTone = (result: string): 'ok' | 'bad' | 'warn' | 'muted' => (result === 'Accepted' ? 'ok' : result === 'Rejected' ? 'bad' : result === 'Duplicate' || result === 'Waiting' ? 'warn' : 'muted')

/** The earlier intake (one evaluation of all signals) exists only for a station whose IO configuration still has its request id signal. */
export const canEvaluate = (s: SimStation): boolean => s.signals.some((x) => x.signal === 'Request_ID')
