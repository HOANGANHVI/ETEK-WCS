import { useEffect, useRef, type ReactNode, type SVGProps } from 'react'
import { bodyAngle, lengthOf, pointAt, type Point } from '../lib/track'
import type { GlideMap } from '../lib/realMotion'

/**
 * CR-149: places a real AMR and slides it from where it is drawn to the position of each new RCS answer, along <paramref name="trackTo"/>, over one polling interval. The AMR is
 * drawn about one answer behind the RCS (it never goes past the reported position) and does not jump. A move longer than <paramref name="jump"/> (drawing units) or a first
 * answer is placed at once. Display only.
 */
export function RealMover({ at, reported, upp, duration, jump, trackTo, body, code, glide, children, ...rest }: Omit<SVGProps<SVGGElement>, 'children'> & {
  at: Point
  /** Heading the RCS reports (degrees clockwise on the screen), or null. */
  reported: number | null
  upp: number; duration: number; jump: number
  trackTo: (from: Point, to: Point) => Point[]
  /** Where this AMR is drawn and the part of its slide still to go, shared with the route layer so the route starts at the drawn AMR (not at the newest report). */
  code?: string; glide?: GlideMap
  body: ReactNode; children?: ReactNode
}) {
  const outer = useRef<SVGGElement>(null)
  const turn = useRef<SVGGElement>(null)
  const s = useRef({ track: [at] as Point[], len: 0, start: 0, first: true, duration, pos: at as Point, angle: reported ?? 0, zoom: upp, facing: reported ?? 0 })
  useEffect(() => { s.current.zoom = upp }, [upp])
  useEffect(() => { if (reported !== null) s.current.facing = reported }, [reported])

  const x = at[0]; const y = at[1]
  useEffect(() => {
    const c = s.current
    const target: Point = [x, y]
    const was = c.first; c.first = false
    if (Math.hypot(c.pos[0] - x, c.pos[1] - y) < 1e-6) return
    if (was || Math.hypot(c.pos[0] - x, c.pos[1] - y) > jump) { c.track = [target]; c.len = 0; c.pos = target; c.start = performance.now() - duration; return }
    c.track = trackTo(c.pos, target); c.len = lengthOf(c.track); c.start = performance.now(); c.duration = Math.max(duration, 500)
    // eslint-disable-next-line react-hooks/exhaustive-deps -- a new answer (x, y) is the only trigger
  }, [x, y])

  useEffect(() => {
    let frame = 0; let last = performance.now()
    const draw = (now: number) => {
      const c = s.current
      const dt = Math.min(Math.max(now - last, 0), 100); last = now
      const t = Math.min(1, Math.max(0, (now - c.start) / c.duration))
      const done = c.len * t
      c.pos = c.track.length > 1 ? pointAt(c.track, done) : c.track[0]
      if (code && glide) glide.set(code, { track: c.track, len: c.len, done })
      c.angle = bodyAngle(c.angle, c.track.length > 1 ? c.track : [c.pos, c.pos], done, c.zoom, c.facing, dt)
      outer.current?.setAttribute('transform', `translate(${c.pos[0]} ${c.pos[1]}) scale(${c.zoom})`)
      turn.current?.setAttribute('transform', `rotate(${c.angle})`)
      frame = requestAnimationFrame(draw)
    }
    draw(last)
    return () => { cancelAnimationFrame(frame); if (code && glide) glide.delete(code) }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- the loop is set up once; code and the shared map do not change for a mounted AMR
  }, [])

  return (
    <g ref={outer} {...rest}>
      <g ref={turn}>{body}</g>
      {children}
    </g>
  )
}
