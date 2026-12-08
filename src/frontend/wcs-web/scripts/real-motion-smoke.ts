// CR-149: movement and route of real AMRs (display only). No backend, no DOM. Run: npm run realmotion:test
const results: string[] = []
const check = (name: string, ok: boolean, info = '') => { results.push(`${ok ? 'PASS' : 'FAIL'} ${name}${ok || !info ? '' : ' - ' + info}`); if (!ok) process.exitCode = 1 }

import type { RcsMapView } from '../src/api/rcsMapTypes.ts'
import type { Leg } from '../src/api/routingTypes.ts'
import { legTargets, realRoute, routeFromDrawn, roadGraph, roadTrack, routePointIds, shortestRoad } from '../src/lib/realMotion.ts'
import { locationPoints } from '../src/lib/simMap.ts'

// an L-shaped road: 1(0,0) - 2(10,0) - 3(10,10); 4(50,50) is alone
const map = {
  info: { mapId: 'M', mapName: 'm', mmPerUnit: 1, yAxisUp: false, headingOffsetDeg: 0, headingClockwise: false },
  geometry: {
    points: [{ id: 1, x: 0, y: 0 }, { id: 2, x: 10, y: 0 }, { id: 3, x: 10, y: 10 }, { id: 4, x: 50, y: 50 }],
    edges: [{ from: 1, to: 2, distance: 10, ctrl: [] }, { from: 2, to: 3, distance: 10, ctrl: [] }], mapData: null,
  },
  points: [{ pointId: 3, x: 10, y: 10, name: null, locationCode: 'X3', locationRemoved: false, current: true, updatedAt: '', updatedBy: null }],
} as unknown as RcsMapView
const b = { minX: 0, minY: 0, maxX: 50, maxY: 50 }
const g = roadGraph(map, b)

check('shortest road follows the edges', shortestRoad(g, 1, 3)?.join() === '1,2,3')
check('no road to a point that is not connected', shortestRoad(g, 1, 4) === null)
const t = roadTrack(g, [1, 0], [10, 9])
check('a track follows the corner, it does not cut it', t.length >= 3 && t.some((p) => p[0] === 10 && p[1] === 0))
check('far from any road: straight', roadTrack(g, [0, 0], [50, 50]).length === 2)
check('the same place: straight, no wander', roadTrack(g, [3, 0], [3, 0]).length === 2)
check('points named by an id or a location code; unknown codes are left out', routePointIds(map, ['2', 'x3', 'NOPE', '99'], locationPoints(map)).join() === '2,3')
const pts = locationPoints(map)
const r1 = realRoute(map, g, 'R1', [0, 0], ['2', '3'], 'X3', pts)
check('the RCS path is used first', r1?.source === 'rcs' && r1.dest[0] === 10 && r1.dest[1] === 10)
const r2 = realRoute(map, g, 'R1', [0, 0], ['not-a-point'], 'X3', pts)
check('no usable RCS path: the WCS leg target', r2?.source === 'wcs' && r2.dest[1] === 10)
check('neither: no route', realRoute(map, g, 'R1', [0, 0], [], null, pts) === null && realRoute(map, g, 'R1', [0, 0], [], 'UNKNOWN', pts) === null)
check('already at the end: no route', realRoute(map, g, 'R1', [10, 10], ['3'], 'X3', pts) === null)

const leg = (o: Partial<Leg>): Leg => ({ id: 'l', sequence: 1, stepKey: 's', stepType: 'Pick', sourceLocationCode: 'A1', destinationLocationCode: 'B1', rackKind: 'Full', rackId: null, agvId: null, agvTaskCode: null, robotCode: 'R1', state: 'InProgress',
  waitKind: 'None', stateReason: null, rackOnAgv: false, pickConfirmedAt: null, dropConfirmedAt: null, createdAt: '', finishedAt: null, ...o }) as Leg
check('before the pick the leg ends at its source', legTargets([{ legs: [leg({})] }]).R1 === 'A1')
check('after the pick it ends at its destination', legTargets([{ legs: [leg({ rackOnAgv: true })] }]).R1 === 'B1')
check('a leg that has not started, has finished or names no AMR gives nothing', Object.keys(legTargets([{ legs: [leg({ state: 'Pending' }), leg({ state: 'Completed' }), leg({ robotCode: null })] }])).length === 0)

// the route starts at the AMR as drawn (behind the newest report), so no gap is left
const line0: [number, number][] = [[10, 0], [10, 10]]
const joined = routeFromDrawn(line0, { track: [[0, 0], [10, 0]], len: 10, done: 4 })
check('route starts at the drawn AMR and goes on to the report', joined[0][0] === 4 && joined[0][1] === 0 && joined[joined.length - 1][1] === 10 && joined.some((p) => p[0] === 10 && p[1] === 0))
check('arrived or not sliding: the route is unchanged', routeFromDrawn(line0, { track: [[0, 0], [10, 0]], len: 10, done: 10 }) === line0 && routeFromDrawn(line0, undefined) === line0)

console.log(results.join('\n'))
console.log(process.exitCode ? 'FAILED' : `OK (${results.length} checks)`)
