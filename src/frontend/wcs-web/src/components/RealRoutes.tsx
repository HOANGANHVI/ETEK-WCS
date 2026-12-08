import { useEffect, useRef } from 'react'
import { routeFromDrawn, type GlideMap, type RealRoute } from '../lib/realMotion'

/** CR-149: the way of each real AMR to the end of its current leg (dashed, like the simulation) and that end point. Display only. */
export function RealRoutes({ routes, upp, glide }: { routes: RealRoute[]; upp: number; glide?: GlideMap }) {
  const line = (p: number[][]) => p.map((c, i) => `${i === 0 ? 'M' : 'L'}${c[0]} ${c[1]}`).join(' ')
  const root = useRef<SVGGElement>(null)
  // the line starts at the AMR as it is drawn (it slides behind the newest report), so the two stay joined
  useEffect(() => {
    if (!glide) return
    let frame = 0
    const tick = () => {
      for (const r of routes) {
        const el = root.current?.querySelector(`path[data-route-of="${CSS.escape(r.robotCode)}"]`)
        if (el) el.setAttribute('d', line(routeFromDrawn(r.line, glide.get(r.robotCode))))
      }
      frame = requestAnimationFrame(tick)
    }
    frame = requestAnimationFrame(tick)
    return () => cancelAnimationFrame(frame)
  }, [routes, glide])
  return (
    <g className="sim-routes real-routes" ref={root}>
      {routes.map((r) => (
        <g key={r.robotCode} data-real-route={r.robotCode} data-source={r.source}>
          <path className="sim-route ahead" data-route-of={r.robotCode} d={line(r.line)} />
          <g className="real-dest" transform={`translate(${r.dest[0]} ${r.dest[1]}) scale(${upp})`}>
            <circle r={10} /><circle r={3} className="dot" />
          </g>
        </g>
      ))}
    </g>
  )
}
