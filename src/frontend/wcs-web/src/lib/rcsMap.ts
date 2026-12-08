import type { FleetAmr, FleetView } from '../api/fleetTypes'
import type { MapDataRow, RcsMapView } from '../api/rcsMapTypes'

/** CR-065: pure geometry of the AMR map. "Drawing coordinates" are the units of the file, with y turned downwards for SVG when the file's y points up. */
export interface Bounds { minX: number; minY: number; maxX: number; maxY: number }

export function boundsOf(map: RcsMapView): Bounds {
  const xs: number[] = []; const ys: number[] = []
  for (const p of dataPositions(map)) { xs.push(p.x); ys.push(p.y) }   // CR-075: the map is as large as everything its files describe
  for (const p of map.geometry.points) { xs.push(p.x); ys.push(p.y) }
  for (const e of map.geometry.edges) for (const c of e.ctrl) { xs.push(c[0]); ys.push(c[1]) }
  return xs.reduce((b, x, i) => ({ minX: Math.min(b.minX, x), maxX: Math.max(b.maxX, x), minY: Math.min(b.minY, ys[i]), maxY: Math.max(b.maxY, ys[i]) }),
    { minX: Infinity, minY: Infinity, maxX: -Infinity, maxY: -Infinity })
}

export interface DataPosition { code: string; x: number; y: number; row: MapDataRow }

/** CR-075: the positions the Map Data IDs of the Excel file name ("123500CC129324" = x 123500 mm, map code CC, y 129324 mm), in drawing units. */
export function dataPositions(map: RcsMapView): DataPosition[] {
  return (map.geometry.mapData?.rows ?? []).flatMap((row) => {
    const m = /^(\d+)([A-Za-z]+)(\d+)$/.exec(row.mapDataId?.trim() ?? '')
    return m ? [{ code: m[2].toUpperCase(), x: Number(m[1]) / map.info.mmPerUnit, y: Number(m[3]) / map.info.mmPerUnit, row }] : []
  })
}

/**
 * CR-128: the map without the points an Admin hid: a hidden road point goes with its roads and its Excel rows, a hidden Excel-only position with its row.
 * A hidden point that is no longer where it was (current = false) hides nothing.
 */
export function withoutHidden(map: RcsMapView): RcsMapView {
  const hidden = map.hidden ?? []
  if (hidden.length === 0) return map
  const points = new Set(hidden.filter((h) => h.kind === 'Point' && h.current).map((h) => Number(h.key)))
  const data = new Set(hidden.filter((h) => h.kind === 'Data').map((h) => h.key.toUpperCase()))
  const g = map.geometry
  return {
    ...map,
    geometry: {
      ...g,
      points: g.points.filter((p) => !points.has(p.id)),
      edges: g.edges.filter((e) => !points.has(e.from) && !points.has(e.to)),
      mapData: g.mapData ? { ...g.mapData, rows: g.mapData.rows.filter((r) => !(r.pointId !== null && points.has(r.pointId)) && !(r.pointId === null && !!r.mapDataId && data.has(r.mapDataId.trim().toUpperCase()))) } : g.mapData,
    },
  }
}

/** CR-128: the drawing area of what is still shown, in the drawing coordinates of the whole map (so that hiding a point never moves the others). */
export function visibleBounds(shown: RcsMapView, full: Bounds): Bounds {
  const b = boundsOf(shown)
  if (!Number.isFinite(b.minX)) return full
  return shown.info.yAxisUp ? { minX: b.minX, maxX: b.maxX, minY: full.minY + full.maxY - b.maxY, maxY: full.minY + full.maxY - b.minY } : b
}

export const drawY = (map: RcsMapView, b: Bounds, y: number): number => (map.info.yAxisUp ? b.minY + b.maxY - y : y)

const num = (v: string | null): number | null => { if (v === null || v.trim() === '') return null; const n = Number(v); return Number.isFinite(n) ? n : null }

/** CR-066: for every point the distance to its nearest neighbour, so that the click areas of two points never overlap. Sweep over x. */
export function nearestDistances(points: { id: number; x: number; y: number }[]): Map<number, number> {
  const s = [...points].sort((a, b) => a.x - b.x)
  const out = new Map<number, number>()
  s.forEach((p, i) => {
    let best = Infinity
    for (let j = i + 1; j < s.length && s[j].x - p.x < best; j++) best = Math.min(best, Math.hypot(s[j].x - p.x, s[j].y - p.y))
    for (let j = i - 1; j >= 0 && p.x - s[j].x < best; j--) best = Math.min(best, Math.hypot(s[j].x - p.x, s[j].y - p.y))
    out.set(p.id, best)
  })
  return out
}

/** CR-066: the short text of a named or linked point: the location code, then the name. */
export const pointLabel = (n: { name: string | null; locationCode: string | null }, full: boolean): string =>
  full ? [n.locationCode, n.name].filter(Boolean).join(' · ') : n.locationCode ?? n.name ?? ''

/**
 * The mapCode values that mean this map: its MapID, its MapQRCode (CR-068: the RCS API guide shows mapCode as the short code written in the Map Data IDs),
 * the codes an Admin added, and (CR-075) every map code written in the Map Data IDs of the Excel file imported with it.
 */
export const mapCodesOf = (map: RcsMapView, declared?: string | null): string[] =>
  [...new Set([declared ?? '', map.info.mapId, map.info.mapQrCode ?? '', ...map.info.rcsMapCodes, ...dataPositions(map).map((p) => p.code)].filter(Boolean))]

/** Green only when the RCS link answers and this AMR was in the latest answer; everything else is grey. */
export const isLive = (a: FleetAmr, fleet: FleetView, loadFailed: boolean): boolean => !loadFailed && fleet.connection === 'Connected' && a.state === 'Fresh'

export type Placement =
  | { kind: 'drawn'; amr: FleetAmr; x: number; y: number; rotate: number | null; beyond: boolean }
  | { kind: 'otherMap' | 'noPosition'; amr: FleetAmr }

/**
 * Where an AMR goes on the map. An AMR of this map with a position is always drawn (CR-075); another mapCode or a missing coordinate is listed instead.
 * beyond = it stands outside the area the map files describe, so the whole-map view may not show it. rotate = degrees clockwise on the screen for a marker that points to the right; null = the RCS reports no direction.
 */
export function placeAmr(map: RcsMapView, b: Bounds, amr: FleetAmr, declared?: string | null): Placement {   // CR-146: declared = the MAP ID the fleet query sent
  const codes = mapCodesOf(map, declared).map((c) => c.toUpperCase())
  if (!amr.mapCode || !codes.includes(amr.mapCode.trim().toUpperCase())) return { kind: 'otherMap', amr }
  const px = num(amr.posX); const py = num(amr.posY)
  if (px === null || py === null) return { kind: 'noPosition', amr }
  const x = px / map.info.mmPerUnit; const y = py / map.info.mmPerUnit
  const edge = Math.max(b.maxX - b.minX, b.maxY - b.minY) * 0.03   // the padding of the whole-map view
  const beyond = x < b.minX - edge || x > b.maxX + edge || y < b.minY - edge || y > b.maxY + edge
  const dir = num(amr.robotDir)
  const rotate = dir === null ? null : -((map.info.headingClockwise ? -dir : dir) + map.info.headingOffsetDeg)
  return { kind: 'drawn', amr, x, y: drawY(map, b, y), rotate, beyond }
}
