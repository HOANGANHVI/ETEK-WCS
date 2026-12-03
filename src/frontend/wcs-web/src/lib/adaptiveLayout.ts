/**
 * CR-110 – adaptive widget layout. A pure function (no React, no DOM) so every case can be tested.
 *
 * Each widget says how wide it would like to be (columns of a 12-column grid), what state its data is in and what it does when it has no data.
 * The plan packs the visible widgets in their order into rows; the free columns of a row are given to the widgets of that row, so a row never
 * keeps an empty cell. A widget alone in its row takes the whole width. Widgets hidden because they are empty are returned in `collapsed`, so the
 * page can still name them in one short line.
 */
export const GRID_COLUMNS = 12

/** loading = first load not done; error = the load failed and nothing is known; empty = loaded, nothing to show; ready = something to show. */
export type WidgetStatus = 'loading' | 'error' | 'empty' | 'ready'

/** hide = an empty widget disappears (named in the collapsed list); keep = it stays and shows a compact empty state (important information). */
export type WhenEmpty = 'hide' | 'keep'

export interface WidgetSpec {
  id: string
  /** preferred width in columns (1-12) */
  span: number
  status: WidgetStatus
  whenEmpty: WhenEmpty
}

export interface PlacedWidget {
  id: string
  /** the width it gets, 1-12; the spans of one row add up to 12 */
  span: number
  row: number
  /** the only widget of its row */
  alone: boolean
  status: WidgetStatus
}

export interface LayoutPlan {
  rows: PlacedWidget[][]
  /** ids of the widgets hidden because they have no data, in their order */
  collapsed: string[]
}

const clamp = (n: number) => Math.max(1, Math.min(GRID_COLUMNS, Math.round(n)))

/** A widget is shown unless it is empty and allowed to hide. Loading and error stay visible (never mistaken for "no data"). */
export const isShown = (w: WidgetSpec): boolean => !(w.status === 'empty' && w.whenEmpty === 'hide')

/** Gives the free columns of a row to its widgets in proportion to what they asked for; the rounding rest goes to the widest. */
function fill(row: WidgetSpec[]): number[] {
  const asked = row.map((w) => clamp(w.span))
  const total = asked.reduce((s, x) => s + x, 0)
  if (total >= GRID_COLUMNS) return asked
  const spans = asked.map((x) => Math.floor((x * GRID_COLUMNS) / total))
  let rest = GRID_COLUMNS - spans.reduce((s, x) => s + x, 0)
  const order = asked.map((x, i) => [x, i]).sort((a, b) => b[0] - a[0] || a[1] - b[1]).map(([, i]) => i)
  for (let k = 0; rest > 0; k = (k + 1) % order.length, rest--) spans[order[k]]++
  return spans
}

export function planLayout(widgets: readonly WidgetSpec[]): LayoutPlan {
  const shown = widgets.filter(isShown)
  const collapsed = widgets.filter((w) => !isShown(w)).map((w) => w.id)
  const groups: WidgetSpec[][] = []
  let current: WidgetSpec[] = [], used = 0
  for (const w of shown) {
    const s = clamp(w.span)
    if (current.length > 0 && used + s > GRID_COLUMNS) { groups.push(current); current = []; used = 0 }
    current.push(w); used += s
  }
  if (current.length > 0) groups.push(current)
  const rows = groups.map((g, r) => {
    const spans = fill(g)
    return g.map((w, i) => ({ id: w.id, span: spans[i], row: r, alone: g.length === 1, status: w.status }))
  })
  return { rows, collapsed }
}

/** The status of a widget from the shared load state of its data and whether the loaded data has anything to show. */
export function statusOf(state: { data: unknown; error: string | null }, hasContent: boolean | null): WidgetStatus {
  if (state.data === null || state.data === undefined) return state.error ? 'error' : 'loading'
  return hasContent ? 'ready' : 'empty'
}
