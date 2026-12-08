// CR-145: the PICK / DROP label of a station (display only). No backend, no DOM. Run: npm run stationrequest:test
const results: string[] = []
const check = (name: string, ok: boolean, info = '') => { results.push(`${ok ? 'PASS' : 'FAIL'} ${name}${ok || !info ? '' : ' - ' + info}`); if (!ok) process.exitCode = 1 }

import type { StationBoardRow } from '../src/api/routingTypes.ts'
import { requestBadge, requestBadges } from '../src/lib/stationRequest.ts'

const row = (o: Partial<StationBoardRow>): StationBoardRow => ({
  station: 'A1', plcId: 'PLC-01', location: 'A1', request: null, ready: null, completed: null, agv: null, feedback: null,
  orderId: null, requestKey: null, processCode: null, legId: null, phase: null, stage: null, state: 'Idle', note: null, waitSeconds: null, overdue: false, safety: false, action: null, ...o,
})

check('no request shows nothing', requestBadge(row({ request: 0 })) === null && requestBadge(row({ request: null })) === null)
check('other values show nothing (10 = PLC error, 3)', requestBadge(row({ request: 10 })) === null && requestBadge(row({ request: 3 })) === null)
check('1 = PICK, 2 = DROP', requestBadge(row({ request: 1 }))?.kind === 'PICK' && requestBadge(row({ request: 2 }))?.kind === 'DROP')
check('CNC PICK = full rack', requestBadge(row({ request: 1, stationRole: 'CncStation' }))?.rack === 'Full')
check('QC PICK = empty rack', requestBadge(row({ request: 1, stationRole: 'AutoQcStation' }))?.rack === 'Empty')
check('no role: PICK without a rack', requestBadge(row({ request: 1, stationRole: null }))?.rack === null)
check('DROP never states a rack, even with a role', requestBadge(row({ request: 2, stationRole: 'CncStation' }))?.rack === null && requestBadge(row({ request: 2, stationRole: 'AutoQcStation' }))?.rack === null)
check('waiting for the AMR = wait', requestBadge(row({ request: 1, orderId: 'o', phase: 'Pick', stage: 'AwaitArrival' }))?.animation === 'wait')
check('request without an order = wait', requestBadge(row({ request: 2 }))?.animation === 'wait')
check('PICK under way at the station = lift', requestBadge(row({ request: 1, orderId: 'o', phase: 'Pick', stage: 'AwaitCompletion' }))?.animation === 'lift')
check('DROP under way at the station = lower', requestBadge(row({ request: 2, orderId: 'o', phase: 'Drop', stage: 'Continuing' }))?.animation === 'lower')
check('a Drop step does not lift a PICK label', requestBadge(row({ request: 1, orderId: 'o', phase: 'Drop', stage: 'AwaitCompletion' }))?.animation === 'wait')
check('badges: only stations that ask', requestBadges([row({ station: 'A1', request: 1 }), row({ station: 'B1', request: 0 }), row({ station: 'X1', request: 2 })]).map((b) => b.station).join() === 'A1,X1')
check('the input row is not changed', (() => { const r = row({ request: 1, stationRole: 'CncStation' }); const before = JSON.stringify(r); requestBadge(r); return before === JSON.stringify(r) })())

console.log(results.join('\n'))
