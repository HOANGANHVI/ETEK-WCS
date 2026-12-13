// AMR monitoring: RCS status classification, KPIs, freshness and filters, checked on hand-made data (no backend). Run: npm run fleet:test
import { approachOffset, bodyAngle, distanceAt, headingAt, nextOffset, passed, pointAt, turnTowards, type Point } from '../src/lib/track.ts'
import { boundsOf, dataPositions, mapCodesOf, placeAmr, visibleBounds, withoutHidden } from '../src/lib/rcsMap'
import { classifyStatus, describeStatus, DOCUMENTED_STATUS } from '../src/lib/rcsStatus.ts'
import { filterWork, withoutRedirected, type WorkRow } from '../src/lib/work.ts'
import { DEVICE_STATUS } from '../src/lib/rcsDeviceStatus.ts'
import { t, type MsgKey } from '../src/i18n/index.ts'
import { batteryPercent, computeKpis, distinctMaps, filterAmrs, isMoving, isWaiting, isWorking, NO_FILTER, reportedAmrs } from '../src/lib/fleetModel.ts'
import type { FleetAmr, FleetView } from '../src/api/fleetTypes.ts'

const results: string[] = []
const check = (name: string, ok: boolean, info = '') => { results.push(`${ok ? 'PASS' : 'FAIL'} ${name}${ok || !info ? '' : ' - ' + info}`); if (!ok) process.exitCode = 1 }
const amr = (o: Partial<FleetAmr>): FleetAmr => ({ robotCode: 'R', state: 'Fresh', robotDir: null, robotIp: null, battery: null, posX: null, posY: null, mapCode: null, speed: null, status: null, exclType: null, stop: null, podCode: null, podDir: null, path: [], firstSeenAt: '', lastSeenAt: '', linkedAgvCode: null, activeTaskId: null, activeTaskState: null, ...o })
const fleet = (amrs: FleetAmr[]): FleetView => ({ source: 'Real', simulatedData: false, connection: 'Connected', lastAttemptAt: null, lastSuccessAt: null, lastErrorCode: null, lastErrorMessage: null, consecutiveFailures: 0, intervalSeconds: 5, staleAfterSeconds: 15, count: amrs.length, freshCount: 0, amrs })

// status classification
const s246 = classifyStatus('246')
check('246 keeps the raw text', s246.raw === '246')
check('246 (Standby) is named by the Device status table but has no category: Unknown (not idle, not fault)', s246.documented && s246.category === 'Unknown')
check('a code that is in no table is not documented', !classifyStatus('999').documented && classifyStatus('999').category === 'Unknown')
check('documented 4 is Idle, 7 Charging, 2 Working, 5 Stopped, 1 Done', [['4', 'Idle'], ['7', 'Charging'], ['2', 'Working'], ['5', 'Stopped'], ['1', 'Done']].every(([c, k]) => classifyStatus(c).category === k))
check('documented exception codes are Fault', ['3', '11', '16', '34'].every((c) => classifyStatus(c).category === 'Fault'))
check('codes added by the Device status table (10, 19, 22, 32) are named faults', ['10', '19', '22', '32'].every((c) => classifyStatus(c).category === 'Fault' && classifyStatus(c).documented))
check('empty or missing status has no category', classifyStatus(null).category === null && classifyStatus('').category === null && classifyStatus('  ').category === null)
check('prototype names are not codes', classifyStatus('constructor').category === 'Unknown' && classifyStatus('toString').category === 'Unknown')
check('the Device status table agrees with the 30 codes of the API guide', Object.entries(DOCUMENTED_STATUS).every(([c, k]) => classifyStatus(c).category === k))
check('the table has 163 Agv Status codes, each with a Vietnamese and an English name', Object.keys(DEVICE_STATUS).length === 163 && Object.keys(DEVICE_STATUS).every((c) => t(`devStatus.n${c}` as MsgKey).length > 0 && !t(`devStatus.n${c}` as MsgKey).startsWith('devStatus') && DEVICE_STATUS[c].en.length > 0 && !/[^\x00-\x7f]/.test(DEVICE_STATUS[c].en)))
check('a code with a condition has a Vietnamese condition too', Object.entries(DEVICE_STATUS).every(([c, e]) => e.ce === undefined || (t(`devStatus.c${c}` as MsgKey).length > 0 && !t(`devStatus.c${c}` as MsgKey).startsWith('devStatus'))))
check('describeStatus gives the Vietnamese and English name and the condition', describeStatus('19', t)?.text === '19 · Mất kết nối 485 với trạm sạc (Charge Station 485 Lost Connection)' && (describeStatus('19', t)?.title ?? '').includes('30 giây') && (describeStatus('19', t)?.title ?? '').includes('30 seconds') && describeStatus('constructor', t) === null && describeStatus('999', t) === null)
check('the dictionary has exactly the 30 documented codes', Object.keys(DOCUMENTED_STATUS).length === 30, String(Object.keys(DOCUMENTED_STATUS).length))

// battery and movement
check('battery 0-100 is valid, others are not', batteryPercent('75') === 75 && batteryPercent('0') === 0 && batteryPercent('100') === 100 && batteryPercent('101') === null && batteryPercent('-1') === null && batteryPercent('abc') === null && batteryPercent('') === null && batteryPercent(null) === null)
check('moving needs fresh data and speed above zero', isMoving(amr({ speed: '300' })) && !isMoving(amr({ speed: '0' })) && !isMoving(amr({ speed: null })) && !isMoving(amr({ speed: '300', state: 'Stale' })))

// KPIs
const list = [
  amr({ robotCode: '22445', status: '246', battery: '75', speed: '0', mapCode: 'TT' }),
  amr({ robotCode: '1', status: '2', battery: '50', speed: '500', mapCode: 'TT' }),
  amr({ robotCode: '2', status: '4', battery: '100', speed: '0', mapCode: 'TT' }),
  amr({ robotCode: '3', status: '16', battery: null, state: 'Stale', mapCode: 'AA' }),
  amr({ robotCode: '4', status: null, battery: 'x', state: 'Missing' }),
]
const k = computeKpis(fleet(list))
check('CR-109: total = the AMRs of the last RCS answer (the missing one is not counted)', k.total === 4)
check('updating = fresh only, old = stale (CR-109: missing is not counted)', k.updating === 3 && k.old === 1)
check('CR-109: reportedAmrs leaves out the AMRs that left the RCS answer', reportedAmrs(fleet(list)).map((a) => a.robotCode).join() === '22445,1,2,3' && reportedAmrs(null).length === 0)
check('CR-109: working = RCS working status or a linked task; waiting = fresh, idle or done, no task',
  isWorking(list[1]) && !isWorking(list[2]) && isWorking({ ...list[2], activeTaskId: 'x' }) && isWaiting(list[2]) && !isWaiting(list[1]) && !isWaiting(list[0]) && !isWaiting({ ...list[2], state: 'Stale' }))
check('moving counted from speed of fresh AMRs', k.moving === 1)
check('abnormal = unknown (246) + documented fault (16)', k.abnormal === 2 && k.unknownStatus === 1)
check('average battery uses only valid values', k.avgBattery === 75 && k.batterySamples === 3, String(k.avgBattery))
const empty = computeKpis(fleet([]))
check('empty fleet: zeros and no average', empty.total === 0 && empty.avgBattery === null && empty.batterySamples === 0)

// filters
check('no filter keeps all', filterAmrs(list, NO_FILTER).length === 5)
check('text matches robot code', filterAmrs(list, { ...NO_FILTER, text: '224' }).map((a) => a.robotCode).join() === '22445')
check('text matches the raw status code', filterAmrs(list, { ...NO_FILTER, text: '246' }).length === 1)
check('category Unknown finds 246', filterAmrs(list, { ...NO_FILTER, category: 'Unknown' }).map((a) => a.robotCode).join() === '22445')
check('category NoStatus finds the AMR without a status', filterAmrs(list, { ...NO_FILTER, category: 'NoStatus' }).map((a) => a.robotCode).join() === '4')
check('map filter', filterAmrs(list, { ...NO_FILTER, map: 'AA' }).map((a) => a.robotCode).join() === '3')
check('data freshness filter', filterAmrs(list, { ...NO_FILTER, data: 'Missing' }).map((a) => a.robotCode).join() === '4')
check('distinct maps', distinctMaps(list).join() === 'AA,TT')


// ---- header link status (the same fleet view as the monitoring) ----
import { rcsView } from '../src/components/linkStatus.ts'
import agv from '../src/i18n/messages/agv.ts'
import nav from '../src/i18n/messages/nav.ts'
import about from '../src/i18n/messages/about.ts'
const withConn = (connection: FleetView['connection'], simulatedData = false): FleetView => ({ ...fleet([]), connection, simulatedData, source: simulatedData ? 'Simulator' : 'Real' })
const view = (f: FleetView | null, failed = false) => { const v = rcsView(f, failed); return `${v.tone}:${typeof v.text === 'string' ? v.text : v.text.raw}` }
check('Connected fleet = header connected', view(withConn('Connected')) === 'ok:nav.connected')
check('Degraded fleet = header interrupted (warning, not disconnected)', view(withConn('Degraded')) === 'warn:nav.interrupted')
check('Disconnected fleet = header disconnected', view(withConn('Disconnected')) === 'bad:nav.disconnected')
check('No poll yet = header not checked', view(withConn('NoData')) === 'muted:nav.notChecked')
check('Fleet not loaded yet = not checked, load failed = no data', view(null) === 'muted:nav.notChecked' && view(null, true) === 'bad:nav.noData')
check('A simulated fleet is never shown as a connection', view(withConn('Connected', true)) === 'warn:nav.notConnected')
check('Recovery: Disconnected then Connected gives the Connected header again', view(withConn('Disconnected')) !== view(withConn('Connected')) && view(withConn('Connected')) === 'ok:nav.connected')

// ---- no internal explanation left in the operator texts (VI and EN) ----
const banned = [/mô phỏng thay thế/i, /not.*simulat.*(replace|instead)/i, /giữ nguyên mã gốc/i, /không suy diễn/i, /keeps the raw code/i, /does not guess/i, /parser/i, /fallback/i, /WCS không tạo AMR/i, /never creates an AMR/i, /không có trong tài liệu/i, /not in the (RCS|API) document/i, /hệ thống không xóa/i, /does not delete it/i, /Số AMR do RCS quyết định/i]
const texts = [agv, nav, about].flatMap((d) => [...Object.values(d.vi), ...Object.values(d.en)] as string[])
const hits = texts.filter((s) => banned.some((b) => b.test(s)))
check('no developer-facing explanation remains in the AMR / header / about texts', hits.length === 0, hits.join(' | '))
check('Unclassified status text is short and carries the raw code', agv.vi.amrStatusUnknown === 'Chưa phân loại ({code})' && agv.en.amrStatusUnknown === 'Unclassified ({code})')
check('every status text of the fleet screen is at most 90 characters (VI and EN)', Object.entries({ ...agv.vi, ...agv.en }).filter(([k]) => /^(fleet|fMissing|fOld|amrStatus|kpi|fPoll)/.test(k)).every(([, v]) => (v as string).length <= 90))
{ // CR-070: between two answers the drawing follows the road, corners included
  const road: Point[] = [[0, 0], [10, 0], [10, 10]]
  const way = passed({ path: road, travelled: 6, at: [6, 0] }, { path: road, travelled: 14, at: [10, 4] })
  check('CR-070: the corner passed between two answers is driven through', JSON.stringify(way) === JSON.stringify([[6, 0], [10, 0], [10, 4]]))
  const next: Point[] = [[10, 10], [0, 10]]
  const both = passed({ path: road, travelled: 18, at: [10, 8] }, { path: next, travelled: 3, at: [7, 10] })
  check('CR-070: a new route starts after the rest of the old one', JSON.stringify(both) === JSON.stringify([[10, 8], [10, 10], [10, 10], [7, 10]]))
  check('CR-070: nothing is passed while the AMR stands (paused)', passed({ path: road, travelled: 6, at: [6, 0] }, { path: road, travelled: 6, at: [6, 0] }).length === 0)
  check('CR-070: the heading turns through the corner', headingAt(road, 5, 1) === 0 && headingAt(road, 10, 1) === 45 && headingAt(road, 15, 1) === 90 && turnTowards(170, -170, 5) === 175 && pointAt(road, 12)[1] === 2)
}
{ // CR-071: the drawing follows the simulation time, not the arrival of the answers
  const marks = [{ t: 0, d: 0 }, { t: 250, d: 250 }, { t: 750, d: 750 }]
  check('CR-071: one or two simulator steps between two answers give the same speed', distanceAt(marks, 125) === 125 && distanceAt(marks, 500) === 500 && distanceAt(marks, 900) === 750 && distanceAt(marks, -5) === 0)
  check('CR-071: uneven arrival moves the drawing clock only slightly, a pause resets it', Math.abs(nextOffset(1000, 1300, 100) - 1020) < 1e-9 && nextOffset(1000, 9000, 100) === 8900 && nextOffset(null, 700, 100) === 600)
  const turnRoad: [number, number][] = [[0, 0], [0, 10], [10, 10]]   // down, then to the right
  let stuck = 45; for (let i = 0; i < 20; i++) stuck = bodyAngle(stuck, turnRoad, 20, 0.1, -90, 16)
  check('CR-074: a standing AMR turns to the reported heading, also after a jump to the end in the middle of a turn', Math.abs(((stuck + 90) % 360 + 540) % 360 - 180) < 1e-9, String(stuck))
  check('CR-074: while there is way to draw the body follows the road, not the reported heading', bodyAngle(90, turnRoad, 5, 0.1, -90, 16) === 90 && bodyAngle(0, turnRoad, 15, 0.1, -90, 1000) === 0)
  {   // CR-075: an AMR of the map is always drawn; the area comes from the XML and the Excel file
    const row = (n: number, id: string, pointId: number | null) => ({ rowNumber: n, mapDataId: id, callCode: id, dataType: 'Passing Point', pointId })
    const m = { info: { mapId: 'AA', mapQrCode: 'CC', rcsMapCodes: [], mmPerUnit: 1000, yAxisUp: true, headingOffsetDeg: 0, headingClockwise: false },
      geometry: { points: [{ id: 0, x: 113, y: 128 }, { id: 1, x: 148, y: 131 }], edges: [], mapData: { rows: [row(1, '113000CC128000', 0), row(2, '129620TT123263', null), row(3, '128200TT118395', null), row(4, 'no-position', null)] } } } as never
    const b = boundsOf(m)
    check('CR-075: the map area includes every position of the Excel file', b.minY === 118.395 && b.maxY === 131 && b.minX === 113 && dataPositions(m).length === 3, JSON.stringify(b))
    check('CR-075: the map codes written in the Excel file belong to the map', ['AA', 'CC', 'TT'].every((c) => mapCodesOf(m).includes(c)))
    const amr = (mapCode: string, posX: string, posY: string) => placeAmr(m, b, { robotCode: 'R', mapCode, posX, posY, robotDir: '-90' } as never)
    const near = amr('TT', '129591', '122879'); const far = amr('CC', '200000', '100000')
    check('CR-075: an AMR between the described points is drawn', near.kind === 'drawn' && !near.beyond)
    check('CR-075: an AMR of this map outside the area is drawn too and said to be outside', far.kind === 'drawn' && far.beyond)
    check('CR-075: another map or no position is still listed, not drawn', amr('ZZ', '129591', '122879').kind === 'otherMap' && amr('CC', '', '1').kind === 'noPosition')
  }
  {
    // CR-128: hidden points leave the drawing; the coordinates of the others stay
    const row = (n: number, id: string, pointId: number | null) => ({ rowNumber: n, mapDataId: id, callCode: id, dataType: 'Passing Point', pointId })
    const hid = (kind: 'Point' | 'Data', key: string, current = true) => ({ kind, key, x: 0, y: 0, label: null, current, hiddenAt: '', hiddenBy: null })
    const m = { info: { mapId: 'AA', mapQrCode: 'CC', rcsMapCodes: [], mmPerUnit: 1000, yAxisUp: true, headingOffsetDeg: 0, headingClockwise: false },
      geometry: { points: [{ id: 1, x: 0, y: 0 }, { id: 2, x: 10, y: 10 }, { id: 3, x: 100, y: 100 }], edges: [{ from: 1, to: 2, ctrl: [] }, { from: 2, to: 3, ctrl: [] }],
        mapData: { rows: [row(1, '0CC0', 1), row(2, '100000CC100000', 3), row(3, '50000CC50000', null), row(4, '60000CC60000', null)] } },
      hidden: [hid('Point', '3'), hid('Data', '50000cc50000'), hid('Point', '1', false)] } as never
    const v = withoutHidden(m) as { geometry: { points: { id: number }[]; edges: unknown[]; mapData: { rows: { rowNumber: number }[] } } }
    check('CR-128: a hidden road point goes with its roads and its Excel row', v.geometry.points.map((p) => p.id).join() === '1,2' && v.geometry.edges.length === 1)
    check('CR-128: a hidden Excel-only position goes, the others stay', v.geometry.mapData.rows.map((r) => r.rowNumber).join() === '1,4', JSON.stringify(v.geometry.mapData.rows))
    check('CR-128: a hidden point no longer where it was hides nothing', v.geometry.points.some((p) => p.id === 1))
    const plain = { ...(m as object), hidden: [] } as never
    check('CR-128: a map without hidden points is drawn as it is', withoutHidden(plain) === plain)
    const full = boundsOf(m); const vb = visibleBounds(v as never, full)
    check('CR-128: the fit view covers only what is shown, in drawing coordinates of the whole map', vb.minX === 0 && vb.maxX === 60 && vb.minY === 40 && vb.maxY === 100, JSON.stringify(vb))
  }
  check('CR-071: the clock is corrected a little per frame, never in a jump', approachOffset(1000, 1100, 16) === 1001.6 && approachOffset(1000, 999.5, 16) === 999.5 && approachOffset(1000, 5000, 16) === 5000 && approachOffset(null, 7, 16) === 7)
}
// CR-155: history filters
const wk = (id: string, robot: string | null): WorkRow => ({ kind: 'order', id, order: { id, requestKey: 'k' + id, state: 'Completed', legs: [{ agvId: null, robotCode: robot }] } } as unknown as WorkRow)
const rowsW = [wk('aaa1', '22445'), wk('bbb2', '77'), wk('ccc3', null)]
const fw = (o: Partial<Parameters<typeof filterWork>[1]>) => filterWork(rowsW, { agvId: '', agvRobotCode: null, search: '', reconOnly: false, taskCodeOf: (x) => x, ...o })
check('CR-155: a robot code the RCS reported finds the order of that robot', fw({ robotCode: '22445' }).length === 1 && fw({ robotCode: '77' })[0].id === 'bbb2' && fw({ robotCode: '5' }).length === 0)
check('CR-155: no robot code filter keeps every row', fw({}).length === 3)
check('CR-155: the history keeps Redirected orders (the list hides them)', withoutRedirected([{ state: 'Redirected' }, { state: 'Completed' }]).length === 1 && withoutRedirected([{ state: 'Redirected' }], 'Redirected').length === 1)

console.log(results.join('\n'))
