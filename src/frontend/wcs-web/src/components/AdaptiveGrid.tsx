import type { CSSProperties, ReactNode } from 'react'
import { planLayout, type WidgetSpec } from '../lib/adaptiveLayout'
import { ErrorState, Loading } from './ui'

/**
 * CR-110 – a grid of widgets that follows the data. The rows are planned by planLayout (lib/adaptiveLayout): an empty widget that may hide is left out and
 * named in one short line, the others share the full width of their row, and the panels of a row have the same height (no white gap under the shorter one).
 * Below 1100 px every widget takes the whole width. Everything is computed on each render, so a widget comes back by itself when its data returns.
 */
export interface AdaptiveWidget extends WidgetSpec {
  title: string
  /** the panel of the widget; `alone` = it is the only widget of its row */
  render: (ctx: { alone: boolean }) => ReactNode
}

export function AdaptiveGrid({ widgets, collapsedNote, className = '' }: {
  widgets: AdaptiveWidget[]
  /** the short line that names the hidden widgets; nothing is shown when it is not given */
  collapsedNote?: (titles: string[]) => ReactNode
  className?: string
}) {
  const plan = planLayout(widgets)
  const byId = new Map(widgets.map((w) => [w.id, w]))
  const titles = plan.collapsed.map((id) => byId.get(id)!.title)
  return (
    <>
      {plan.rows.length > 0 && (
        <div className={`ag-grid ${className}`}>
          {plan.rows.flat().map((p) => (
            <div key={p.id} className={`ag-item${p.alone ? ' ag-alone' : ''}`} style={{ '--ag-span': p.span } as CSSProperties} data-widget={p.id} data-status={p.status}>
              {byId.get(p.id)!.render({ alone: p.alone })}
            </div>
          ))}
        </div>
      )}
      {titles.length > 0 && collapsedNote && <div className="ag-collapsed" role="status" data-collapsed={plan.collapsed.join(',')}>{collapsedNote(titles)}</div>}
    </>
  )
}

/** The body of one widget in its state: a compact spinner while loading, the error with a retry, or the content. Empty content is the widget's own concern. */
export function WidgetState({ loading, error, onRetry, children }: { loading: boolean; error: string | null; onRetry?: () => void; children: ReactNode }) {
  if (loading) return <div className="ag-compact"><Loading /></div>
  if (error) return <div className="ag-compact"><ErrorState message={error} onRetry={onRetry} /></div>
  return <>{children}</>
}
