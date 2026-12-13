import { useCallback, useEffect, useMemo, useRef, useState, type PointerEvent as ReactPointerEvent } from 'react'
import { reportedAmrs } from '../lib/fleetModel'
import { describeStatus } from '../lib/rcsStatus'
import type { FleetView } from '../api/fleetTypes'
import type { RcsMapView } from '../api/rcsMapTypes'
import { hasMessage, useT, type MsgKey } from '../i18n'
import { formatDateTime } from '../i18n/format'
import { boundsOf, dataPositions, drawY, isLive, mapCodesOf, placeAmr, nearestDistances, pointLabel, visibleBounds, withoutHidden, type Bounds, type Placement } from '../lib/rcsMap'
import { MapHiddenList, MapHideDialog } from './MapHiddenList'
import { api } from '../api/client'
import { describeError } from '../i18n/vi'
import { MapPointPanel } from './MapPointPanel'
import { PointRacks } from './PointRacks'
import { Link } from 'react-router-dom'
import { AmrIcon, RackIcon, Racks, Routes, StationRequests } from './SimLayer'
import { RealMover } from './RealMover'
import { RealRoutes } from './RealRoutes'
import { realRoute, roadGraph, roadTrack, type GlideMap } from '../lib/realMotion'
import { locationPoints } from '../lib/simMap'
import type { RequestBadge } from '../lib/stationRequest'
import { SimMover } from './SimMover'
import { useTrail } from '../hooks/useTrail'
import { isOpenRun, type RackSpot } from '../lib/simMap'
import type { AmrLive } from '../api/simTypes'
import { callName, kindOf, mismatches, pointMapping, rowsByPoint } from '../lib/mapData'
import { Button, Pill, InfoTip } from './ui'

interface Box { x: number; y: number; w: number; h: number }
const fitBox = (b: Bounds): Box => {
  const w = Math.max(b.maxX - b.minX, 1); const h = Math.max(b.maxY - b.minY, 1); const pad = Math.max(w, h) * 0.03
  return { x: b.minX - pad, y: b.minY - pad, w: w + pad * 2, h: h + pad * 2 }
}

/** CR-065: the connections and points of the imported map. Drawn once per map and zoom level. */
function Roads({ map, bounds, upp, showNames, selected, onSelect, marked }: { map: RcsMapView; bounds: Bounds; upp: number; showNames: boolean; selected: number | null; onSelect: (id: number) => void; marked: Set<string> }) {
  const t = useT()
  const notes = useMemo(() => new Map((map.points ?? []).filter((n) => n.current).map((n) => [n.pointId, n])), [map])
  const data = useMemo(() => rowsByPoint(map.geometry.mapData), [map])   // CR-067: identification of the Excel file
  const byId = useMemo(() => new Map(map.geometry.points.map((p) => [p.id, p])), [map])
  const path = useMemo(() => map.geometry.edges.map((e) => {
    const a = byId.get(e.from); const z = byId.get(e.to)
    if (!a || !z) return ''
    return [[a.x, a.y], ...e.ctrl, [z.x, z.y]].map((c, i) => `${i === 0 ? 'M' : 'L'}${c[0]} ${drawY(map, bounds, c[1])}`).join(' ')
  }).join(' '), [map, bounds, byId])
  const r = Math.min(Math.max(0.09, 2 * upp), 6 * upp)
  const near = useMemo(() => nearestDistances(map.geometry.points), [map])
  // a named point is drawn above its neighbours; each click area ends half way to the nearest point
  const ordered = useMemo(() => {
    const rank = (id: number) => (notes.has(id) ? 2 : callName(data.get(id)) ? 1 : 0)
    return [...map.geometry.points].sort((a, b) => rank(a.id) - rank(b.id))
  }, [map, notes, data])
  // what is written under a point: the call code of the RCS and, when WCS adds something different, the WCS link or name
  // CR-068: points the Excel file says nothing about are marked and named by their XML id
  const excel = map.geometry.mapData ?? null
  const odd = useMemo(() => new Map(excel ? map.geometry.points.flatMap((p) => { const m = pointMapping(excel, p.id); return m === 'Matched' ? [] : [[p.id, m] as const] }) : []), [map, excel])
  const labels = useMemo(() => {
    const byPoint = new Map(map.geometry.points.map((p) => [p.id, p]))
    const byCode = new Map([...data.values()].map((r) => [r.mapDataId, r.pointId as number]))
    return map.geometry.points.flatMap((p) => {
      const n = notes.get(p.id); const row = data.get(p.id); const call = callName(row)
      if (!n && !call && !odd.has(p.id)) return []
      // a point and its linked point (working / rotating place) are written on opposite sides so that both stay readable
      const other = row?.linkedLocation ? byPoint.get(byCode.get(row.linkedLocation) ?? Number.NaN) : undefined
      const above = !!other && drawY(map, bounds, p.y) < drawY(map, bounds, other.y)
      return [{ p, n, call, above, small: !n && (kindOf(row?.dataType) === 'rotating' || odd.has(p.id)) }]
    })
  }, [map, bounds, notes, data, odd])
  return (
    <>
      <path d={path} className="amr-map-road" />
      {ordered.map((p) => {
        const n = notes.get(p.id); const y = drawY(map, bounds, p.y)
        const half = (near.get(p.id) ?? Infinity) / 2
        const row = data.get(p.id); const kind = kindOf(row?.dataType); const call = callName(row); const big = !!n || !!call
        const text = [call, row?.dataType, n ? pointLabel(n, true) : null, odd.has(p.id) ? t(`agv.mapping_${odd.get(p.id)}` as MsgKey) : null].filter(Boolean).join(' · ')
        return (
          <g key={p.id} className={`amr-map-hit${n ? ' named' : ''}${odd.has(p.id) ? ` no-data ${odd.get(p.id)?.toLowerCase()}` : ''}${kind ? ` kind-${kind}` : ''}${p.id === selected ? ' selected' : ''}${marked.has(`P:${p.id}`) ? ' marked' : ''}`} data-point={p.id} role="button" tabIndex={0} aria-label={`#${p.id}${text ? ` ${text}` : ''}`}
            onClick={() => onSelect(p.id)} onKeyDown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); onSelect(p.id) } }}>
            <circle cx={p.x} cy={y} r={Math.min(Math.max(r, 9 * upp), half * 0.95)} className="amr-map-target" />
            {p.id === selected && <circle cx={p.x} cy={y} r={Math.max(r * 1.6, 9 * upp)} className="amr-map-ring" />}
            <circle cx={p.x} cy={y} r={big || odd.has(p.id) ? Math.max(r * 1.5, 4.5 * upp) : Math.min(r, half * 0.95)} className="amr-map-point" />
            <title>{`#${p.id} (${p.x}, ${p.y})${text ? ` · ${text}` : ''}`}</title>
          </g>
        )
      })}
      {showNames && labels.map(({ p, n, call, above, small }) => {
        const wcs = n ? pointLabel(n, upp < 0.02) : ''
        const label = !call ? wcs || `#${p.id}` : wcs && wcs !== call ? `${call} · ${wcs}` : call
        return <text key={`n${p.id}`} x={p.x} y={drawY(map, bounds, p.y) + (above ? -9 : 17) * upp} fontSize={(small ? 9 : 11) * upp}
          className={`amr-map-name${odd.has(p.id) && !n ? ' no-data' : ''}`} data-label={p.id}>{label}</text>
      })}
      {upp < 0.012 && map.geometry.points.map((p) => (
        <text key={`t${p.id}`} x={p.x + r * 1.4} y={drawY(map, bounds, p.y) - r * 1.4} fontSize={11 * upp} className="amr-map-label">{p.id}</text>
      ))}
    </>
  )
}

/** CR-065: read-only 2D view of the AMRs on the imported map: zoom, pan, fit; one click shows what the RCS reports about an AMR. */
export function AmrMap({ map: full, fleet, loadFailed, canEdit = false, onChanged = () => {}, live = null, spots = [], onSimSelect = () => {}, selectedRun = null, requests = [], routes = false, legTargets = {} }: {
  map: RcsMapView; fleet: FleetView; loadFailed: boolean; canEdit?: boolean; onChanged?: () => void
  /** CR-069: the AMR simulation, drawn only when it runs on this map. */
  live?: AmrLive | null; spots?: RackSpot[]; onSimSelect?: (requestCode: string) => void; selectedRun?: string | null
  /** CR-145: the PICK / DROP labels of the stations (display only; empty = switched off) */
  requests?: RequestBadge[]
  /** CR-149: draw the way of each real AMR to the end of its current leg; legTargets = location code of the current leg by robotCode (from WCS). Display only. */
  routes?: boolean; legTargets?: Record<string, string>
}) {
  const t = useT()
  // CR-128: the points an Admin hid are left out; the drawing coordinates stay those of the whole map
  const map = useMemo(() => withoutHidden(full), [full])
  const extra = useMemo(() => dataPositions(map).filter((p) => p.row.pointId === null), [map])   // CR-075: described by the Excel file only: no road
  const bounds = useMemo(() => boundsOf(full), [full])
  const fit = useMemo(() => fitBox(visibleBounds(map, bounds)), [map, bounds])
  const [view, setView] = useState<Box>(() => fit)
  const [fitted, setFitted] = useState(map.info.sha256 + map.info.importedAt + map.info.yAxisUp)
  const identity = map.info.sha256 + map.info.importedAt + map.info.yAxisUp
  if (fitted !== identity) { setFitted(identity); setView(fit) }
  // CR-128: selection mode of an Admin: a click marks a point, a dragged box marks every point in it
  const [picking, setPicking] = useState(false)
  const [picked, setPicked] = useState<Set<string>>(() => new Set())
  const [asking, setAsking] = useState(false)
  const [box, setBox] = useState<{ x0: number; y0: number; x1: number; y1: number } | null>(null)
  const toggle = (key: string) => setPicked((s) => { const n = new Set(s); if (n.has(key)) n.delete(key); else n.add(key); return n })
  const stopPicking = () => { setPicking(false); setPicked(new Set()); setBox(null) }   // a new map is shown whole; saving a point keeps the zoom
  const [point, setPoint] = useState<number | null>(null)   // CR-066
  const [showNames, setShowNames] = useState(true)
  const [size, setSize] = useState({ w: 1000, h: 480 })
  const [selected, setSelected] = useState<string | null>(null)
  const svg = useRef<SVGSVGElement>(null)
  const drag = useRef<{ x: number; y: number } | null>(null)
  const upp = Math.max(view.w / size.w, view.h / size.h)      // map units per screen pixel

  useEffect(() => {
    const el = svg.current
    if (!el || typeof ResizeObserver === 'undefined') return
    const watch = new ResizeObserver(() => setSize({ w: el.clientWidth || 1, h: el.clientHeight || 1 }))
    watch.observe(el)
    return () => watch.disconnect()
  }, [])

  const zoom = useCallback((factor: number, at?: { x: number; y: number }) => setView((v) => {
    const full = fitBox(bounds)
    const w = Math.min(Math.max(v.w * factor, 0.5), full.w * 4); const k = w / v.w
    const c = at ?? { x: v.x + v.w / 2, y: v.y + v.h / 2 }
    return { x: c.x - (c.x - v.x) * k, y: c.y - (c.y - v.y) * k, w, h: v.h * k }
  }), [bounds])

  // the wheel listener must not be passive: zooming the map must not scroll the page
  useEffect(() => {
    const el = svg.current
    if (!el) return
    const onWheel = (e: WheelEvent) => {
      e.preventDefault()
      const m = el.getScreenCTM()
      const at = m ? new DOMPoint(e.clientX, e.clientY).matrixTransform(m.inverse()) : undefined
      zoom(e.deltaY > 0 ? 1.2 : 1 / 1.2, at)
    }
    el.addEventListener('wheel', onWheel, { passive: false })
    return () => el.removeEventListener('wheel', onWheel)
  }, [zoom])

  const toDrawing = (e: { clientX: number; clientY: number }) => { const m = svg.current?.getScreenCTM(); return m ? new DOMPoint(e.clientX, e.clientY).matrixTransform(m.inverse()) : null }
  // CR-128: in the selection mode a press anywhere (also on a point: the points of a road lie close together) starts a box; a press without moving marks the point under it
  const pressed = useRef<string | null>(null)
  const keyOf = (el: Element): string | null => {
    const id = el.closest('[data-point]')?.getAttribute('data-point')
    if (id) return `P:${id}`
    const code = el.closest('[data-extra]')?.getAttribute('data-extra')
    return code ? `D:${code}` : null
  }
  const down = (e: ReactPointerEvent<SVGSVGElement>) => {
    if (picking) {
      if ((e.target as Element).closest('.amr-map-robot, .sim-robot')) return
      pressed.current = keyOf(e.target as Element)
      const p = toDrawing(e)
      if (p) { setBox({ x0: p.x, y0: p.y, x1: p.x, y1: p.y }); e.currentTarget.setPointerCapture(e.pointerId) }
      return
    }
    if ((e.target as Element).closest('.amr-map-robot, .amr-map-hit, .sim-robot')) return
    drag.current = { x: e.clientX, y: e.clientY }; e.currentTarget.setPointerCapture(e.pointerId)
  }
  const move = (e: ReactPointerEvent<SVGSVGElement>) => {
    if (box) { const p = toDrawing(e); if (p) setBox((b) => (b ? { ...b, x1: p.x, y1: p.y } : b)); return }
    const from = drag.current
    if (!from) return
    drag.current = { x: e.clientX, y: e.clientY }
    setView((v) => ({ ...v, x: v.x - (e.clientX - from.x) * upp, y: v.y - (e.clientY - from.y) * upp }))
  }
  const up = () => {
    drag.current = null
    if (!box) return
    const [x0, x1] = [Math.min(box.x0, box.x1), Math.max(box.x0, box.x1)]; const [y0, y1] = [Math.min(box.y0, box.y1), Math.max(box.y0, box.y1)]
    setBox(null)
    const at = pressed.current; pressed.current = null
    if (x1 - x0 < 3 * upp && y1 - y0 < 3 * upp) { if (at) toggle(at); return }   // a click, not a box
    const inside = (x: number, y: number) => x >= x0 && x <= x1 && y >= y0 && y <= y1
    const keys = [
      ...map.geometry.points.filter((p) => inside(p.x, drawY(map, bounds, p.y))).map((p) => `P:${p.id}`),
      ...extra.filter((p) => p.row.mapDataId && inside(p.x, drawY(map, bounds, p.y))).map((p) => `D:${p.row.mapDataId}`),
    ]
    setPicked((s) => new Set([...s, ...keys]))
  }

  // CR-069: the AMRs of a running simulation come from the simulator itself (several times a second); everything else stays the fleet data of the RCS query
  const sim = live?.active && live.mapId === map.info.mapId && fleet.source !== 'Real' ? live : null
  const simCodes = new Set(sim?.robots.map((r) => r.robotCode) ?? [])
  const simRuns = sim?.runs.filter(isOpenRun) ?? []
  // CR-070: millimetres of the simulator to drawing units
  const toDraw = (line: number[][]): [number, number][] => line.map((c) => [c[0] / map.info.mmPerUnit, drawY(map, bounds, c[1] / map.info.mmPerUnit)])
  // the driven part of a route ends where the drawing of the AMR is: one answer behind the simulator
  const trail = useTrail(simRuns)
  // CR-109: only the AMRs of the last RCS answer
  // CR-149: real AMRs slide between answers along the roads; the route to the end of the current leg is drawn when switched on
  const graph = useMemo(() => roadGraph(map, bounds), [map, bounds])
  const [glide] = useState<GlideMap>(() => new Map())
  const trackTo = useCallback((a: [number, number], b: [number, number]) => roadTrack(graph, a, b), [graph])
  const realRoutes = useMemo(() => {
    if (!routes || fleet.source !== 'Real') return []
    const points = locationPoints(map)
    return reportedAmrs(fleet).flatMap((a) => {
      const p = placeAmr(map, bounds, a, fleet.mapCode)
      if (p.kind !== 'drawn') return []
      const r = realRoute(map, graph, a.robotCode, [p.x, p.y], a.path, legTargets[a.robotCode] ?? null, points)
      return r ? [r] : []
    })
  }, [routes, fleet, map, bounds, graph, legTargets])
  const moveMs = Math.max(1, fleet.intervalSeconds) * 1000
  const jumpUnits = 15000 / map.info.mmPerUnit
  const placed = reportedAmrs(fleet).filter((a) => !simCodes.has(a.robotCode)).map((a) => placeAmr(map, bounds, a, fleet.mapCode))
  const drawn = placed.filter((p): p is Extract<Placement, { kind: 'drawn' }> => p.kind === 'drawn')
  const missed = placed.filter((p) => p.kind !== 'drawn')
  // CR-072: a simulated AMR is described by the simulator, any other one by the fleet data
  const simSel = sim?.robots.find((r) => r.robotCode === selected) ?? null
  const simSelRun = simSel ? simRuns.find((r) => r.robotCode === simSel.robotCode) ?? sim?.runs.find((r) => r.robotCode === simSel.robotCode) ?? null : null
  const sel = simSel ? null : fleet.amrs.find((a) => a.robotCode === selected) ?? null
  const chosen = map.geometry.points.find((p) => p.id === point) ?? null
  const dataRows = useMemo(() => rowsByPoint(map.geometry.mapData), [map])
  const kinds = useMemo(() => {
    const m = new Map<string, number>()
    for (const r of dataRows.values()) if (r.dataType) m.set(r.dataType, (m.get(r.dataType) ?? 0) + 1)
    return [...m].map(([type, n]) => ({ type, n, kind: kindOf(type) ?? 'other' })).sort((a, b) => a.type.localeCompare(b.type))
  }, [dataRows])
  const stale = (map.points ?? []).filter((n) => !n.current)
  const beyond = drawn.filter((p) => p.beyond)
  const show = (p: { amr: { robotCode: string }; x: number; y: number }) => { pickAmr(p.amr.robotCode); setView((v) => ({ ...v, x: p.x - v.w / 2, y: p.y - v.h / 2 })) }
  const gaps = map.geometry.mapData ? mismatches(map.geometry.mapData, map.geometry.points) : null
  const pickPoint = (id: number) => { if (picking) return; setPoint(id); setSelected(null) }   // CR-128: while choosing, the press on the map marks the point
  // CR-128: every shown point of one data type (road points and Excel-only points), to mark them together
  const byType = useMemo(() => {
    const m = new Map<string, string[]>()
    const add = (type: string, key: string) => m.set(type, [...(m.get(type) ?? []), key])
    for (const [id, r] of dataRows) if (r.dataType) add(r.dataType, `P:${id}`)
    for (const p of extra) if (p.row.dataType && p.row.mapDataId) add(p.row.dataType, `D:${p.row.mapDataId}`)
    return [...m].sort((a, b) => a[0].localeCompare(b[0]))
  }, [dataRows, extra])
  const markAll = (keys: string[]) => setPicked((s) => new Set([...s, ...keys]))
  const pickAmr = (code: string) => { setSelected(code); setPoint(null) }
  const [removeError, setRemoveError] = useState<string | null>(null)
  const removeStale = async (id: number) => {
    setRemoveError(null)
    try { await api.rcsMapPointRemove(id); onChanged() } catch (e) { setRemoveError(describeError(e)) }
  }
  const status = (raw: string | null) => {
    if (!raw) return t('agv.noData')
    const key = `agv.amrStatus_${raw}` as MsgKey
    return describeStatus(raw, t, hasMessage(key) ? t(key) : undefined)?.text ?? t('agv.amrStatusUnknown', { code: raw })   // CR-153
  }

  // CR-128: the Excel-only points; while choosing they lie above the road points so that they can be pressed
  const extraLayer = (
    <g className="amr-map-extra">
      {extra.map((p) => (
        <circle key={p.row.rowNumber} cx={p.x} cy={drawY(map, bounds, p.y)} r={(picking ? 6 : 3) * upp} data-extra={p.row.mapDataId ?? undefined}
          className={p.row.mapDataId && picked.has(`D:${p.row.mapDataId}`) ? 'marked' : undefined}>
          <title>{[p.code, p.row.mapDataId, p.row.callCode !== p.row.mapDataId ? p.row.callCode : null, p.row.dataType].filter(Boolean).join(' · ')}</title>
        </circle>
      ))}
    </g>
  )

  return (
    <div className="amr-map">
      <div className="amr-map-bar">
        <span><i className="amr-map-dot live" />{t('agv.mapLive')}</span>
        <span><i className="amr-map-dot lost" />{t('agv.mapLost')}</span>
        <span className="muted">{t('agv.mapCount', { shown: drawn.length + simCodes.size, total: placed.length + simCodes.size })}</span>
        <span><i className="amr-map-dot named" />{t('agv.pointNamed')}</span>
        {gaps && gaps.points > 0 && <span data-kind="no-data"><i className="amr-map-dot no-data" />{t('agv.mapNoData', { n: gaps.points })}</span>}
        {extra.length > 0 && <span data-kind="excel-only"><i className="amr-map-dot excel-only" />{t('agv.mapExcelOnly', { n: extra.length })}</span>}
        {kinds.map((k) => <span key={k.type} data-kind={k.kind}><i className={`amr-map-dot kind-${k.kind}`} />{k.type} ({k.n})</span>)}
        <label className="inline-check"><input type="checkbox" checked={showNames} onChange={(e) => setShowNames(e.target.checked)} /> {t('agv.pointShowNames')}</label>
        <span className="amr-map-tools">
          <Button size="sm" onClick={() => zoom(1 / 1.4)} title={t('agv.mapZoomIn')}>+</Button>
          <Button size="sm" onClick={() => zoom(1.4)} title={t('agv.mapZoomOut')}>−</Button>
          <Button size="sm" onClick={() => setView(fit)}>{t('agv.mapFit')}</Button>
          {canEdit && !picking && <Button size="sm" onClick={() => { setPicking(true); setPoint(null) }} data-action="pick-points">{t('agv.hideStart')}</Button>}
        </span>
      </div>
      {canEdit && picking && (
        <div className="amr-map-pickbar" role="toolbar" aria-label={t('agv.hideStart')}>
          <InfoTip text={t('agv.hideHint')} />
          <strong>{t('agv.hidePicked', { n: picked.size })}</strong>
          <Button size="sm" variant="danger" disabled={picked.size === 0} onClick={() => setAsking(true)} data-action="hide-points">{t('agv.hideButton', { n: picked.size })}</Button>
          <Button size="sm" disabled={picked.size === 0} onClick={() => setPicked(new Set())}>{t('agv.hideClear')}</Button>
          <Button size="sm" onClick={stopPicking}>{t('agv.hideDone')}</Button>
          <span className="amr-map-picktypes">
            <span className="muted small">{t('agv.hidePickType')}</span>
            {byType.map(([type, keys]) => <Button key={type} size="sm" onClick={() => markAll(keys)} data-pick-type={type}>{type} ({keys.length})</Button>)}
            {extra.length > 0 && <Button size="sm" onClick={() => markAll(extra.flatMap((p) => (p.row.mapDataId ? [`D:${p.row.mapDataId}`] : [])))} data-pick-type="excel-only">{t('agv.mapExcelOnly', { n: extra.length })}</Button>}
          </span>
        </div>
      )}
      <div className="amr-map-body">
        <svg ref={svg} className={`amr-map-svg${picking ? ' picking' : ''}`} viewBox={`${view.x} ${view.y} ${view.w} ${view.h}`} role="img" aria-label={t('agv.mapTitle', { name: map.info.mapName })}
          onPointerDown={down} onPointerMove={move} onPointerUp={up} onPointerCancel={up}>
          {!picking && extraLayer}
          <Roads map={map} bounds={bounds} upp={upp} showNames={showNames} selected={point} onSelect={pickPoint} marked={picked} />
          {picking && extraLayer}
          {sim && <Routes map={map} bounds={bounds} runs={trail} />}
          <Racks map={map} bounds={bounds} spots={spots} upp={upp} />
          {realRoutes.length > 0 && <RealRoutes routes={realRoutes} upp={upp} glide={glide} />}
          {requests.length > 0 && <StationRequests map={map} bounds={bounds} badges={requests} upp={upp} />}
          {drawn.map((p) => (
            <RealMover key={p.amr.robotCode} code={p.amr.robotCode} glide={glide} at={[p.x, p.y]} reported={p.rotate} upp={upp} duration={moveMs} jump={jumpUnits} trackTo={trackTo} body={<AmrIcon rotate={p.rotate === null ? null : 0} />}
              className={`amr-map-robot ${isLive(p.amr, fleet, loadFailed) ? 'live' : 'lost'}${p.amr.robotCode === selected ? ' selected' : ''}`}
              role="button" tabIndex={0} aria-label={p.amr.robotCode} data-amr={p.amr.robotCode}
              onClick={() => pickAmr(p.amr.robotCode)} onKeyDown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); pickAmr(p.amr.robotCode) } }}>
              <text y={-19} fontSize={12}>{p.amr.robotCode}</text>
              <title>{p.amr.robotCode}</title>
            </RealMover>
          ))}
          {box && <rect className="amr-map-box" x={Math.min(box.x0, box.x1)} y={Math.min(box.y0, box.y1)} width={Math.abs(box.x1 - box.x0)} height={Math.abs(box.y1 - box.y0)} />}
          {sim?.robots.map((r) => {
            const run = simRuns.find((x) => x.robotCode === r.robotCode) ?? null
            const done = !run && sim.runs.find((x) => x.robotCode === r.robotCode)?.phase === 'Completed'
            const state = run ? (run.phase === 'Failed' || run.stalled ? 'failed' : run.action.toLowerCase()) : done ? 'completed' : 'idle'
            const x = r.x / map.info.mmPerUnit; const y = drawY(map, bounds, r.y / map.info.mmPerUnit)
            const rotate = -((map.info.headingClockwise ? -(r.dir ?? 0) : (r.dir ?? 0)) + map.info.headingOffsetDeg)
            const rackFull = run?.rackKind === 'Full' ? true : run?.rackKind === 'Empty' ? false : null
            return (
              <SimMover key={r.robotCode} path={toDraw(run?.path ?? [])} travelled={(run?.travelled ?? 0) / map.info.mmPerUnit} at={[x, y]} time={run?.at ?? sim.time ?? 0} heading={rotate} upp={upp} body={<AmrIcon rotate={0} />}
                className={`sim-robot state-${state}${sim.paused ? ' paused' : ''}${run && run.requestCode === selectedRun ? ' selected' : ''}`} data-amr={r.robotCode} data-state={state} data-x={r.x} data-y={r.y}
                data-carrying={run?.carrying ? 'yes' : 'no'} role="button" tabIndex={0} aria-label={r.robotCode}
                onClick={() => { const any = run ?? sim.runs.find((z) => z.robotCode === r.robotCode); if (any) onSimSelect(any.requestCode); pickAmr(r.robotCode) }}
                onKeyDown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); if (run) onSimSelect(run.requestCode); pickAmr(r.robotCode) } }}>
                <circle className="sim-halo" r={20} />
                {run?.carrying && run.phase !== 'Dropping' && <g className="sim-carried"><RackIcon full={rackFull} /></g>}
                {run?.phase === 'Picking' && <g className="sim-lift"><RackIcon full={rackFull} /></g>}
                {run?.phase === 'Dropping' && <g className="sim-lower"><RackIcon full={rackFull} /></g>}
                <text x={20} y={-12} fontSize={12}>{r.robotCode}</text>
                <text className="sim-state" x={20} y={2} fontSize={10}>{t(`agv.simState_${state}` as MsgKey)}</text>
              </SimMover>
            )
          })}
        </svg>
        {chosen && <MapPointPanel extra={<PointRacks map={map} pointId={chosen.id} canEdit={canEdit} />} key={`${chosen.id}-${map.info.sha256}-${map.info.importedAt}`} point={chosen} note={(map.points ?? []).find((n) => n.pointId === chosen.id && n.current) ?? null} notes={map.points ?? []}
          mapSha256={map.info.sha256} mapping={map.geometry.mapData ? pointMapping(map.geometry.mapData, chosen.id) : null}
          conflicts={(map.geometry.mapData?.rows ?? []).filter((r) => r.conflictPointId === chosen.id)} row={dataRows.get(chosen.id) ?? null} dataRows={map.geometry.mapData?.rows ?? []} canEdit={canEdit} onSaved={onChanged} onClose={() => setPoint(null)} />}
        {simSel && (
          <aside className="amr-map-detail" data-amr-detail={simSel.robotCode}>
            <div className="amr-map-detail-head"><strong className="mono">{simSel.robotCode}</strong>
              <Pill tone="warn">{t('agv.amrSimulated')}</Pill>
              <button type="button" className="modal-x" aria-label={t('common.close')} onClick={() => setSelected(null)}>×</button></div>
            <dl className="kv2">
              <dt>{t('agv.mapActivity')}</dt><dd>{simSelRun ? t(`agv.simAction_${simSelRun.action}` as MsgKey) : t('agv.simState_idle')}{simSelRun?.stalled ? ` · ${t('agv.simStalled')}` : ''}</dd>
              <dt>{t('agv.fleetColPos')}</dt><dd className="mono">{simSel.x}, {simSel.y} mm</dd>
              <dt>{t('agv.fleetColDir')}</dt><dd>{simSel.dir ?? '–'}°</dd>
              <dt>{t('agv.mapBattery')}</dt><dd>{simSel.battery} %</dd>
              <dt>{t('agv.cardMap')}</dt><dd className="mono">{sim?.mapCode ?? '–'}</dd>
              <dt>{t('agv.simOrder')}</dt><dd className="mono">{simSelRun ? simSelRun.orderId ? <Link to={`/routing?order=${simSelRun.orderId}`}>{simSelRun.order}</Link> : simSelRun.order : '–'}</dd>
              {simSelRun && <>
                <dt>{t('agv.simPick')}</dt><dd>{simSelRun.pick ?? '–'}</dd>
                <dt>{t('agv.simDrop')}</dt><dd>{simSelRun.drop ?? '–'}</dd>
                <dt>{t('agv.simRack')}</dt><dd className="mono">{simSelRun.rackId ?? '–'}{simSelRun.carrying ? ` · ${t('agv.simOnAmr')}` : ''}</dd>
                <dt>{t('agv.simProgress')}</dt><dd className="num">{Math.round(simSelRun.progress)}%</dd>
              </>}
            </dl>
            {simSelRun?.failure && <div className="notice notice-bad" role="alert">{simSelRun.failure}</div>}
          </aside>
        )}
        {sel && (
          <aside className="amr-map-detail" data-amr-detail={sel.robotCode}>
            <div className="amr-map-detail-head"><strong className="mono">{sel.robotCode}</strong>
              <Pill tone={isLive(sel, fleet, loadFailed) ? 'ok' : 'muted'}>{isLive(sel, fleet, loadFailed) ? t('agv.mapLive') : t('agv.mapLost')}</Pill>
              <button type="button" className="modal-x" aria-label={t('common.close')} onClick={() => setSelected(null)}>×</button></div>
            <dl className="kv2">
              <dt>{t('agv.fleetColPos')}</dt><dd className="mono">{sel.posX ?? '–'}, {sel.posY ?? '–'} mm</dd>
              <dt>{t('agv.fleetColDir')}</dt><dd>{sel.robotDir ? `${sel.robotDir}°` : t('agv.noData')}</dd>
              <dt>{t('agv.mapBattery')}</dt><dd>{sel.battery ? `${sel.battery} %` : t('agv.noData')}</dd>
              <dt>{t('agv.mapActivity')}</dt><dd>{status(sel.status)}</dd>
              <dt>{t('agv.cardMap')}</dt><dd className="mono">{sel.mapCode ?? t('agv.noData')}</dd>
              <dt>{t('agv.mapPoint')}</dt><dd className="muted">{t('agv.mapPointNone')}</dd>
              <dt>{t('agv.mapLastSeen')}</dt><dd>{formatDateTime(sel.lastSeenAt)}</dd>
            </dl>
          </aside>
        )}
      </div>
      {gaps?.any && <div className="notice notice-warn" role="status" data-notice="mapping">{t('agv.mapMismatch', { rows: gaps.rows, points: gaps.points })}</div>}
      <p className="muted small">{t('agv.mapCodesShown', { codes: mapCodesOf(map, fleet.mapCode).join(', ') })}</p>
      {asking && <MapHideDialog map={full} picked={picked} onClose={() => setAsking(false)} onDone={() => { setAsking(false); setPicked(new Set()); onChanged() }} />}
      <MapHiddenList map={full} canEdit={canEdit} onChanged={onChanged} />
      {stale.length > 0 && (
        <div className="notice notice-warn" role="status">
          <p>{t('agv.pointStale', { n: stale.length })}</p>
          {removeError && <p role="alert">{removeError}</p>}
          <ul>
            {stale.map((n) => (
              <li key={n.pointId}>#{n.pointId} ({n.x}, {n.y}): {pointLabel(n, true)}{' '}
                {canEdit && <Button size="sm" onClick={() => void removeStale(n.pointId)}>{t('agv.pointRemove')}</Button>}</li>
            ))}
          </ul>
        </div>
      )}
      {beyond.length > 0 && (
        <div className="notice notice-warn" role="status" data-notice="beyond">
          <p>{t('agv.mapBeyond', { n: beyond.length })}</p>
          <ul>
            {beyond.map((p) => <li key={p.amr.robotCode}><button type="button" className="link-button mono" onClick={() => show(p)}>{p.amr.robotCode}</button>{' — '}{p.amr.posX}, {p.amr.posY} mm</li>)}
          </ul>
        </div>
      )}
      {missed.length > 0 && (
        <div className="notice notice-warn" role="status">
          <p>{t('agv.mapNotDrawn', { n: missed.length })}</p>
          <ul>
            {missed.map((p) => (
              <li key={p.amr.robotCode}><button type="button" className="link-button mono" onClick={() => pickAmr(p.amr.robotCode)}>{p.amr.robotCode}</button>
                {' — '}{t(`agv.mapWhy_${p.kind}` as MsgKey, { code: p.amr.mapCode ?? '–', map: mapCodesOf(map, fleet.mapCode).join(', ') })}</li>
            ))}
          </ul>
        </div>
      )}
    </div>
  )
}
