import type { RealRoute } from '../lib/realMotion'

/** CR-149: the way of each real AMR to the end of its current leg (dashed, like the simulation) and that end point. Display only. */
export function RealRoutes({ routes, upp }: { routes: RealRoute[]; upp: number }) {
  const line = (p: number[][]) => p.map((c, i) => `${i === 0 ? 'M' : 'L'}${c[0]} ${c[1]}`).join(' ')
  return (
    <g className="sim-routes real-routes">
      {routes.map((r) => (
        <g key={r.robotCode} data-real-route={r.robotCode} data-source={r.source}>
          <path className="sim-route ahead" d={line(r.line)} />
          <g className="real-dest" transform={`translate(${r.dest[0]} ${r.dest[1]}) scale(${upp})`}>
            <circle r={10} /><circle r={3} className="dot" />
          </g>
        </g>
      ))}
    </g>
  )
}
