// CR-110: the adaptive dashboard layout, checked on hand-made widget states (no backend). Run: npm run adaptive:test
import { GRID_COLUMNS, isShown, planLayout, statusOf, type WidgetSpec, type WidgetStatus } from '../src/lib/adaptiveLayout.ts'
import dashboard from '../src/i18n/messages/dashboard.ts'

const results: string[] = []
const check = (name: string, ok: boolean, info = '') => { results.push(`${ok ? 'PASS' : 'FAIL'} ${name}${ok || !info ? '' : ' - ' + info}`); if (!ok) process.exitCode = 1 }

// the dashboard analytics: trend 8 + rate 4, cycle 7 + utilization 5 (hidden when empty); health: live 7 + log 5 (kept)
const analytics = (trend: WidgetStatus, rate: WidgetStatus, cycle: WidgetStatus, util: WidgetStatus): WidgetSpec[] => [
  { id: 'trend', span: 8, minSpan: 5, status: trend, whenEmpty: 'hide' }, { id: 'rate', span: 4, minSpan: 3, status: rate, whenEmpty: 'hide' },
  { id: 'cycle', span: 7, minSpan: 4, status: cycle, whenEmpty: 'hide' }, { id: 'util', span: 5, minSpan: 3, status: util, whenEmpty: 'hide' },
]
const health = (log: WidgetStatus): WidgetSpec[] => [{ id: 'live', span: 7, status: 'ready', whenEmpty: 'keep' }, { id: 'activity', span: 5, status: log, whenEmpty: 'keep' }]
const shape = (ws: WidgetSpec[]) => planLayout(ws).rows.map((r) => r.map((p) => `${p.id}:${p.span}`).join('+')).join(' | ')
const full = (ws: WidgetSpec[]) => planLayout(ws).rows.every((r) => r.reduce((s, p) => s + p.span, 0) === GRID_COLUMNS)

// 1. all data
check('all data: the current structure is kept (8+4, 7+5)', shape(analytics('ready', 'ready', 'ready', 'ready')) === 'trend:8+rate:4 | cycle:7+util:5', shape(analytics('ready', 'ready', 'ready', 'ready')))
check('all data: no row leaves an empty cell', full(analytics('ready', 'ready', 'ready', 'ready')))
check('all data: nothing collapsed', planLayout(analytics('ready', 'ready', 'ready', 'ready')).collapsed.length === 0)

// 2. partial data
const noUtil = analytics('ready', 'ready', 'ready', 'empty')
check('CR-111 no AGV utilization: the lone cycle chart joins the first row (not stretched over the whole width)', shape(noUtil) === 'trend:5+rate:3+cycle:4', shape(noUtil))
check('no AGV utilization: it is named as collapsed', planLayout(noUtil).collapsed.join() === 'util')
const noCycle = analytics('ready', 'ready', 'empty', 'ready')
check('CR-111 no cycle data: the utilization joins the first row; the free column goes to the trend', shape(noCycle) === 'trend:6+rate:3+util:3', shape(noCycle))
const noCharts = analytics('empty', 'empty', 'empty', 'ready')
check('only the utilization has data: one full-width widget', shape(noCharts) === 'util:12' && planLayout(noCharts).collapsed.join() === 'trend,rate,cycle', shape(noCharts))
const twoLeft = analytics('ready', 'empty', 'ready', 'empty')
check('CR-111 trend and cycle only: one row at 7 + 5 (minimums 5 + 4 fit)', shape(twoLeft) === 'trend:7+cycle:5' && full(twoLeft), shape(twoLeft))
const noRate = analytics('ready', 'empty', 'ready', 'ready')
check('CR-111 a lone first widget joins the next row (trend + cycle + utilization)', shape(noRate) === 'trend:5+cycle:4+util:3', shape(noRate))
check('CR-111 a widget without a minimum width is never squeezed: it stays alone at full width', shape([{ id: 'a', span: 8, status: 'ready', whenEmpty: 'keep' }, { id: 'b', span: 4, status: 'ready', whenEmpty: 'keep' }, { id: 'c', span: 12, status: 'ready', whenEmpty: 'keep' }]) === 'a:8+b:4 | c:12')
check('CR-111 merged rows still add up to 12 in every case', ['ready', 'empty'].flatMap((a) => ['ready', 'empty'].flatMap((b) => ['ready', 'empty'].flatMap((c) => ['ready', 'empty'].map((d) => analytics(a as WidgetStatus, b as WidgetStatus, c as WidgetStatus, d as WidgetStatus))))).every(full))
const rateUtil = analytics('empty', 'ready', 'empty', 'ready')
check('two small widgets share one row and fill it', shape(rateUtil) === 'rate:5+util:7' && full(rateUtil), shape(rateUtil))

// 3/4. little or no data
const none = analytics('empty', 'empty', 'empty', 'empty')
check('no analytics data: no row at all, all four named', planLayout(none).rows.length === 0 && planLayout(none).collapsed.length === 4)
check('health is always shown, even with an empty log', shape(health('empty')) === 'live:7+activity:5' && planLayout(health('empty')).collapsed.length === 0)
check('a kept widget alone takes the whole width and is marked alone', (() => { const p = planLayout([{ id: 'stock', span: 12, status: 'empty', whenEmpty: 'keep' }]).rows; return p.length === 1 && p[0][0].span === 12 && p[0][0].alone })())

// loading / error are never taken for "no data"
check('loading is shown (not hidden)', isShown({ id: 'x', span: 4, status: 'loading', whenEmpty: 'hide' }) && shape(analytics('loading', 'loading', 'loading', 'loading')) === 'trend:8+rate:4 | cycle:7+util:5')
check('an error is shown (not hidden)', isShown({ id: 'x', span: 4, status: 'error', whenEmpty: 'hide' }))
check('statusOf: no data yet = loading; no data and an error = error', statusOf({ data: null, error: null }, null) === 'loading' && statusOf({ data: null, error: 'x' }, null) === 'error')
check('statusOf: data that has nothing = empty; data with content = ready (a refresh error keeps the data)', statusOf({ data: [], error: null }, false) === 'empty' && statusOf({ data: [1], error: 'x' }, true) === 'ready')

// recovery: the plan is a function of the states only, so data that comes back restores the full layout
check('data that comes back restores the layout', shape(none) === '' && shape(analytics('ready', 'ready', 'ready', 'ready')) === 'trend:8+rate:4 | cycle:7+util:5')

// spans are kept in range and rows always add up to 12
const odd: WidgetSpec[] = [{ id: 'a', span: 0, status: 'ready', whenEmpty: 'keep' }, { id: 'b', span: 20, status: 'ready', whenEmpty: 'keep' }, { id: 'c', span: 3, status: 'ready', whenEmpty: 'keep' }, { id: 'd', span: 3, status: 'ready', whenEmpty: 'keep' }, { id: 'e', span: 5, status: 'ready', whenEmpty: 'keep' }]
check('odd spans are clamped and every row adds up to 12', full(odd), shape(odd))

// texts
const vi = dashboard.vi as Record<string, string>, en = dashboard.en as Record<string, string>
const keys = ['secStart', 'startTitle', 'startSub', 'collapsedTitle', 'noActivityPeriod', 'noActivityPeriodHint', 'kpiFleetNoData', 'kpiFleetLost', 'kpiFleetError', 'startStockText']
check('CR-110 texts exist in Vietnamese and English', keys.every((k) => !!vi[k] && !!en[k]), keys.filter((k) => !vi[k] || !en[k]).join())
console.log(results.join('\n'))
