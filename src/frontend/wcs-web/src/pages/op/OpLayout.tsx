import { useCallback, useEffect } from 'react'
import { Outlet, useNavigate } from 'react-router-dom'
import { api } from '../../api/client'
import { HubScope, type PageTab } from '../../components/PageTabs'
import { useFleet } from '../../fleet/fleetState'
import { useApi } from '../../hooks/useApi'
import { useT, type MsgKey } from '../../i18n'
import { OCCUPYING_STATES } from '../../i18n/vi'
import { reportedAmrs } from '../../lib/fleetModel'
import { classifyStatus } from '../../lib/rcsStatus'
import { withoutRedirected } from '../../lib/work'
import { needsAction } from '../../lib/stationBoard'
import '../../styles/ops.css'

/** CR-156: the tabs of the operator screen. Each tab is an existing page (same component, same API, same permission); nothing new decides anything. */
const OP_TABS: PageTab[] = [
  { to: '/op/map', label: 'op.tabMap' },
  { to: '/op/orders', label: 'op.tabOrders' },
  { to: '/op/recon', label: 'op.tabRecon' },
  { to: '/op/stations', label: 'op.tabStations' },
  { to: '/op/inventory', label: 'op.tabInventory' },
]

const TASK_EVENTS = ['TaskCreated', 'TaskStateChanged', 'TaskDeleted'] as const
const ORDER_EVENTS = ['OrderChanged'] as const
const STATION_REFRESH_MS = 5000

/**
 * CR-156 (project owner 2026-12-13): "OP vận hành" - the one screen the floor operator works on. A strip of counters (what runs, what waits, what needs reconciliation, which
 * station needs a person, which AMR reports a fault) sits above the tabs; each counter opens the tab where it is handled. It only reads data the existing pages already read
 * and starts nothing: every action stays inside the existing page of its tab, with the same role rules.
 */
export function OpLayout() {
  return <HubScope strip={{ menu: 'nav.op', tabs: OP_TABS }}><OpStrip /><Outlet /></HubScope>
}

function OpStrip() {
  const t = useT()
  const navigate = useNavigate()
  const fleet = useFleet()
  const tasks = useApi(useCallback(() => api.tasks(undefined, 0, 200), []), [...TASK_EVENTS])
  const orders = useApi(useCallback(() => api.routingOrders(undefined, 200), []), [...ORDER_EVENTS])
  const board = useApi(useCallback(() => api.stationBoard(), []), [...ORDER_EVENTS])
  const { reload } = board
  useEffect(() => {
    const timer = setInterval(reload, STATION_REFRESH_MS)
    return () => clearInterval(timer)
  }, [reload])

  const ts = tasks.data?.items ?? []
  const os = withoutRedirected(orders.data?.items ?? [])
  const known = !!tasks.data && !!orders.data
  const count = (task: (s: (typeof ts)[number]) => boolean, order: (o: (typeof os)[number]) => boolean) => ts.filter(task).length + os.filter(order).length
  const running = count((x) => OCCUPYING_STATES.includes(x.state), (o) => o.state === 'Accepted' || o.state === 'InProgress')
  const waiting = count((x) => x.state === 'Pending' || x.state === 'Validating' || x.state === 'Queued', (o) => o.state === 'Created' || o.state === 'Waiting')
  const recon = count((x) => x.requiresReconciliation, (o) => o.state === 'ReconciliationRequired' || !!o.racksHeld)
  const stations = (board.data ?? []).filter(needsAction).length
  const faults = reportedAmrs(fleet.data).filter((a) => classifyStatus(a.status).category === 'Fault').length

  const chip = (label: MsgKey, value: number | null, to: string, tab: MsgKey, bad: boolean) => (
    <button key={label} type="button" className={`op-chip${bad && value ? ' op-chip-bad' : ''}`} title={t('op.openTab', { tab: t(tab) })} onClick={() => void navigate(to)}>
      <span className="op-chip-n">{value ?? t('op.noData')}</span><span className="op-chip-l">{t(label)}</span>
    </button>
  )
  return (
    <section className="op-strip" aria-label={t('op.stripLabel')}>
      {chip('op.running', known ? running : null, '/op/orders', 'op.tabOrders', false)}
      {chip('op.waiting', known ? waiting : null, '/op/orders', 'op.tabOrders', false)}
      {chip('op.recon', known ? recon : null, '/op/recon', 'op.tabRecon', true)}
      {chip('op.stations', board.data ? stations : null, '/op/stations', 'op.tabStations', true)}
      {chip('op.amrFault', fleet.data ? faults : null, '/op/map', 'op.tabMap', true)}
    </section>
  )
}
