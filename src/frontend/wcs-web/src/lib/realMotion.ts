import type { RcsMapView } from '../api/rcsMapTypes'
import type { Leg } from '../api/routingTypes'
import { drawY, type Bounds } from './rcsMap'
import { locationPoints } from './simMap'
import { lengthOf, slice, type Point } from './track'

/**
 * CR-149: geometry for the real AMRs (display only). The RCS reports a position every few seconds; the drawing slides the AMR from one answer to the next along the roads of the
 * imported map instead of jumping. Nothing here is sent to the RCS, the PLC or the task engine. Positions are drawing units.
 */
export interface RoadGraph { pos: Map<number, Point>; adj: Map<number, { to: number; w: number }[]> }

const dist = (a: Point, b: Point) => Math.hypot(b[0] - a[0], b[1] - a[1])

/** The roads of the map as a graph (a road is taken as two-way: this is a drawing aid, not a traffic rule). */
export function roadGraph(map: RcsMapView, b: Bounds): RoadGraph {
  const pos = new Map<number, Point>(map.geometry.points.map((p) => [p.id, [p.x, drawY(map, b, p.y)] as Point]))
  const adj = new Map<number, { to: number; w: number }[]>()
  const add = (a: number, to: number, w: number) => { const l = adj.get(a); if (l) l.push({ to, w }); else adj.set(a, [{ to, w }]) }
  for (const e of map.geometry.edges) {
    const p = pos.get(e.from); const q = pos.get(e.to)
    if (!p || !q) continue
    const w = dist(p, q); add(e.from, e.to, w); add(e.to, e.from, w)
  }
  return { pos, adj }
}

function nearest(g: RoadGraph, p: Point): number | null {
  let best: number | null = null; let d = Infinity
  for (const [id, q] of g.pos) { const k = dist(p, q); if (k < d) { d = k; best = id } }
  return best
}

/** Shortest way between two road points (ids), or null when they are not connected. */
export function shortestRoad(g: RoadGraph, from: number, to: number): number[] | null {
  if (from === to) return [from]
  const best = new Map<number, number>([[from, 0]]); const prev = new Map<number, number>(); const open = new Set<number>([from]); const done = new Set<number>()
  while (open.size > 0) {
    let u = -1; let ud = Infinity
    for (const id of open) { const d = best.get(id)!; if (d < ud) { ud = d; u = id } }
    if (u === to) break
    open.delete(u); done.add(u)
    for (const { to: v, w } of g.adj.get(u) ?? []) {
      if (done.has(v)) continue
      const nd = ud + w
      if (nd < (best.get(v) ?? Infinity)) { best.set(v, nd); prev.set(v, u); open.add(v) }
    }
  }
  if (!prev.has(to)) return null
  const out = [to]
  while (out[0] !== from) out.unshift(prev.get(out[0])!)
  return out
}

/**
 * The line an AMR follows between two positions: along the roads when that is a reasonable way (not much longer than the straight one), else straight.
 * A short or odd answer never makes the AMR wander over the map.
 */
export function roadTrack(g: RoadGraph, from: Point, to: Point): Point[] {
  const straight = dist(from, to)
  if (straight < 1e-6) return [from, to]
  const a = nearest(g, from); const b = nearest(g, to)
  if (a === null || b === null || a === b) return [from, to]
  const ids = shortestRoad(g, a, b)
  if (!ids) return [from, to]
  const nodes = ids.map((i) => g.pos.get(i)!)
  // the nearest road point may lie behind the AMR or beyond its goal: leave it out when the AMR is already past it, so the track never steps back
  const dot = (o: Point, p: Point, q: Point) => (p[0] - o[0]) * (q[0] - o[0]) + (p[1] - o[1]) * (q[1] - o[1])
  while (nodes.length > 1 && dot(nodes[0], from, nodes[1]) > 0) nodes.shift()
  while (nodes.length > 1 && dot(nodes[nodes.length - 1], to, nodes[nodes.length - 2]) > 0) nodes.pop()
  const line: Point[] = [from, ...nodes, to]
  return lengthOf(line) <= straight * 1.6 ? line : [from, to]
}

/** The map points a list of codes names (a point id as text, or a location / call code of the map data); codes that name nothing are left out, none is guessed. */
export function routePointIds(map: RcsMapView, codes: readonly string[], points: Map<string, number> = locationPoints(map)): number[] {
  const known = new Set(map.geometry.points.map((p) => p.id))
  const out: number[] = []
  for (const raw of codes) {
    const s = raw.trim(); if (!s) continue
    let id = points.get(s.toUpperCase())
    if (id === undefined && /^\d+$/.test(s) && known.has(Number(s))) id = Number(s)
    if (id !== undefined && known.has(id) && out[out.length - 1] !== id) out.push(id)
  }
  return out
}

/** How far an AMR has slid along its current track; shared by the mover and the route layer. */
export interface Glide { track: Point[]; len: number; done: number }
export type GlideMap = Map<string, Glide>

/** The route as drawn now: from where the AMR is drawn, on to the position last reported, then the rest of the route (so no gap stays between the AMR and its line). */
export function routeFromDrawn(line: Point[], g: Glide | undefined): Point[] {
  if (!g || g.track.length < 2 || g.len <= 0 || g.done >= g.len) return line
  return [...slice(g.track, g.done, g.len), ...line.slice(1)]
}

export type RouteSource = 'rcs' | 'wcs'
export interface RealRoute { robotCode: string; line: Point[]; dest: Point; source: RouteSource }

/**
 * Route of one real AMR from where it is to the end of its current leg. The path the RCS reports comes first; when it names no point of this map, the WCS leg target (a location
 * code) is used; with neither, no route is drawn.
 */
export function realRoute(map: RcsMapView, g: RoadGraph, robotCode: string, at: Point, rcsPath: readonly string[], wcsTarget: string | null, points: Map<string, number>): RealRoute | null {
  const ids = routePointIds(map, rcsPath, points)
  const chain = (targets: number[]): Point[] | null => {
    let line: Point[] = [at]
    for (const id of targets) {
      const p = g.pos.get(id); if (!p) continue
      const last = line[line.length - 1]
      if (dist(last, p) < 1e-6) continue
      line = [...line, ...roadTrack(g, last, p).slice(1)]
    }
    return line.length > 1 ? line : null
  }
  const fromRcs = ids.length > 0 ? chain(ids) : null
  if (fromRcs) return { robotCode, line: fromRcs, dest: fromRcs[fromRcs.length - 1], source: 'rcs' }
  const w = wcsTarget ? routePointIds(map, [wcsTarget], points) : []
  const fromWcs = w.length > 0 ? chain(w) : null
  return fromWcs ? { robotCode, line: fromWcs, dest: fromWcs[fromWcs.length - 1], source: 'wcs' } : null
}

/**
 * CR-149: the end of the current leg of each AMR, from the legs WCS knows (RCS-managed legs name the AMR the RCS chose). Before the rack is picked the leg ends at its source location,
 * afterwards at its destination. A leg that has not started, has finished or names no AMR gives nothing.
 */
export function legTargets(orders: readonly { legs: readonly Leg[] }[]): Record<string, string> {
  const out: Record<string, string> = {}
  for (const o of orders) for (const l of o.legs) {
    if (!l.robotCode || (l.state !== 'InProgress' && l.state !== 'Waiting')) continue
    const picked = l.rackOnAgv || l.pickConfirmedAt !== null
    const target = picked ? l.destinationLocationCode : l.sourceLocationCode
    if (target) out[l.robotCode] = target
  }
  return out
}
