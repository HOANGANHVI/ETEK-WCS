import { TimelineSection } from './trace/ExecutionTimeline'
import { useCallback, useMemo, useState } from 'react'
import { Link, useSearchParams, useNavigate } from 'react-router-dom'
import { api } from '../api/client'
import { useAuth } from '../auth/AuthContext'
import { TASK_STATES, type TaskState, type TransportTask } from '../api/types'
import { CreateTaskDialog, DeleteTaskDialog, EditTaskDialog } from './TaskDialogs'
import { ReconciliationPanel } from './ReconciliationPanel'
import { RequestOverview } from '../components/RequestOverview'
import { HistoryDialog, type HistoryItem } from './HistoryDialog'
import { USER_EDITABLE } from './taskRules'
import { OrderDetailPanel, OrderStatePill } from './RoutingPage'
import { ORDER_STATES, type OrderState } from '../api/routingTypes'
import { ORDER_STATE_LABEL } from '../i18n/routing'
import { filterWork, orderCode, orderRobots, orderRoute, withoutRedirected, workRows } from '../lib/work'
import { Async, Button, FlowStepper, PageHeader, Panel, Pill, TaskStatePill } from '../components/ui'
import { StackedSummary, type SummaryItem } from '../components/charts'
import { DEMO_MODE, ENGINEERING_TOOLS } from '../config'
import { useApi } from '../hooks/useApi'
import { useCodeMaps } from '../hooks/useLookups'
import { useT, type MsgKey } from '../i18n'
import { describeHistory } from '../i18n/logCatalog'
import { formatDateTime, formatTime } from '../i18n/format'
import { useAgvLabel } from '../lib/agvLabels'
import {
  AGV_ROLE_VI, DEVICE_EVENT_RE, OCCUPYING_STATES, describeError, flowInfo, HISTORY_EVENT_VI, LEG_VI, SOURCE_VI, TASK_STATE_VI, taskCode,
} from '../i18n/vi'

const CANCELLABLE: TaskState[] = [
  'Pending', 'Validating', 'Queued', 'Dispatching', 'Accepted', 'Executing', 'WaitingForPlc', 'WaitingForDestination', 'Continuing',
]
const EVENTS = ['TaskCreated', 'TaskStateChanged', 'TaskDeleted'] as const
const ORDER_EVENTS = ['OrderChanged'] as const
const HISTORY_CAP = 2000
const HISTORY_PAGE = 20

type Dialog = { kind: 'create' } | { kind: 'edit'; task: TransportTask } | { kind: 'delete'; task: TransportTask } | null

/** CR-156: `noCreate` hides the "create" button (the operator screen does not create tasks). `initialReconOnly` opens the page on the items that need reconciliation (the "Đối soát" tab of the operator screen); `compact` (the combined tab) leaves out the summary and the flow column. Without them the page is as before. */
export function TasksPage({ initialReconOnly = false, compact = false, noCreate = false }: { initialReconOnly?: boolean; compact?: boolean; noCreate?: boolean } = {}) {
  const tr = useT()
  const agvLabel = useAgvLabel()
  const { user } = useAuth()
  const isAdmin = user?.role === 'Admin'
  const [dialog, setDialog] = useState<Dialog>(null)
  const [params, setParams] = useSearchParams()
  const navigate = useNavigate()
  // CR-051: "task:<state>" or "order:<state>"; each engine keeps its own states
  const [stateFilter, setStateFilter] = useState('')
  const [kindFilter, setKindFilter] = useState<'' | 'task' | 'order'>('')
  const taskState = stateFilter.startsWith('task:') ? (stateFilter.slice(5) as TaskState) : undefined
  const orderState = stateFilter.startsWith('order:') ? (stateFilter.slice(6) as OrderState) : undefined
  const showTasks = kindFilter !== 'order' && !orderState
  const showOrders = kindFilter !== 'task' && !taskState
  const [agvFilter, setAgvFilter] = useState('')
  const [search, setSearch] = useState('')
  const [reconOnly, setReconOnly] = useState(initialReconOnly)
  const [cancelFor, setCancelFor] = useState<string | null>(null)
  // CR-114: the current list or the history; the Admin selects finished items and moves them to the history (or back)
  const [view, setView] = useState<'active' | 'history'>('active')
  const history = view === 'history'
  const canManage = isAdmin && !DEMO_MODE
  const [picked, setPicked] = useState<ReadonlySet<string>>(new Set())
  const [historyDialog, setHistoryDialog] = useState<{ mode: 'archive' | 'restore'; items: HistoryItem[] } | null>(null)
  const urlId = params.get('id')
  const urlOrder = params.get('order')

  // CR-155: the history is read page by page (200 each, up to HISTORY_CAP) so that the search / AGV filters work on all of it, not only on the newest 200; the list is shown 20 rows a page
  const tasks = useApi(useCallback(async () => {
    const first = await api.tasks(taskState, 0, 200, history)
    if (!history) return first
    const items = [...first.items]
    while (items.length < first.total && items.length < HISTORY_CAP) { const next = await api.tasks(taskState, items.length, 200, true); if (next.items.length === 0) break; items.push(...next.items) }
    return { ...first, items }
  }, [taskState, history]), [...EVENTS])
  const orders = useApi(useCallback(async () => {
    const first = await api.routingOrders(orderState, 200, 0, history)
    if (!history) return first
    const items = [...first.items]
    while (items.length < first.total && items.length < HISTORY_CAP) { const next = await api.routingOrders(orderState, 200, items.length, true); if (next.items.length === 0) break; items.push(...next.items) }
    return { ...first, items }
  }, [orderState, history]), [...ORDER_EVENTS])
  const allOrders = useApi(useCallback(() => api.routingOrders(undefined, 200), []), [...ORDER_EVENTS])
  const agvs = useApi(useCallback(() => api.agvs(), []))
  const locations = useApi(useCallback(() => api.locations(), []))
  const codes = useCodeMaps(locations.data, agvs.data)
  const allTasks = useApi(useCallback(() => api.tasks(undefined, 0, 200), []), [...EVENTS])   // unfiltered, for the status summary only
  const listed = useMemo(() => workRows(showTasks ? tasks.data?.items ?? [] : [], showOrders ? (history ? orders.data?.items ?? [] : withoutRedirected(orders.data?.items ?? [], orderState)) : []), [tasks.data, orders.data, showTasks, showOrders, orderState, history])
  const robotSel = agvFilter.startsWith('robot:') ? agvFilter.slice(6) : null
  const agvSel = robotSel ? '' : agvFilter
  const rows = useMemo(() => filterWork(listed, { agvId: agvSel, agvRobotCode: agvs.data?.find((a) => a.id === agvSel)?.rcsRobotCode ?? null, robotCode: robotSel, search, reconOnly: reconOnly && !history, taskCodeOf: taskCode }),
    [listed, agvs.data, agvSel, robotSel, search, reconOnly, history])
  // the robot codes of the work shown that no WCS AGV names: the RCS chose them, so they are offered as they are
  const robotCodes = useMemo(() => {
    const known = new Set((agvs.data ?? []).map((a) => a.rcsRobotCode).filter((c): c is string => !!c))
    const seen = new Set<string>()
    for (const r of listed) for (const c of r.kind === 'task' ? [r.task.robotCode] : r.order.legs.map((l) => l.robotCode)) if (c && !known.has(c)) seen.add(c)
    return [...seen].sort()
  }, [listed, agvs.data])
  const [page, setPage] = useState(1)
  const totalPages = history ? Math.max(1, Math.ceil(rows.length / HISTORY_PAGE)) : 1
  const curPage = Math.min(page, totalPages)
  const shown = history ? rows.slice((curPage - 1) * HISTORY_PAGE, curPage * HISTORY_PAGE) : rows
  const loadedCount = (showTasks ? tasks.data?.items.length ?? 0 : 0) + (showOrders ? orders.data?.items.length ?? 0 : 0)

  const summary = useMemo<SummaryItem[]>(() => {
    const items = allTasks.data?.items ?? []
    const placed = withoutRedirected(allOrders.data?.items ?? [])
    const n = (f: (s: TaskState) => boolean, o: OrderState[]) => items.filter((x) => f(x.state)).length + placed.filter((x) => o.includes(x.state)).length
    return [
      { key: 'run', label: tr('tasks.sumInProgress'), tone: 'info', value: n((x) => OCCUPYING_STATES.includes(x), ['Accepted', 'InProgress']) },
      { key: 'queue', label: tr('tasks.sumQueued'), tone: 'warn', value: n((x) => x === 'Pending' || x === 'Validating' || x === 'Queued', ['Created', 'Waiting']) },
      { key: 'done', label: tr('tasks.sumCompleted'), tone: 'ok', value: n((x) => x === 'Completed', ['Completed']) },
      { key: 'fail', label: tr('tasks.sumFailed'), tone: 'bad', value: n((x) => x === 'Failed', ['Failed', 'ReconciliationRequired']) },
      { key: 'cancel', label: tr('tasks.sumCancelled'), tone: 'muted', value: n((x) => x === 'Cancelled', ['Cancelled']) },
    ]
  }, [allTasks.data, allOrders.data, tr])

  // Nothing chosen yet: show the newest task so the detail area is never an empty void.
  const first = !urlId && !urlOrder ? rows[0] : undefined
  const selectedOrder = urlOrder ?? (first?.kind === 'order' ? first.id : null)
  const selectedId = selectedOrder ? null : urlId ?? first?.id ?? null

  const select = (id: string, cancel = false) => { setParams({ id }); setCancelFor(cancel ? id : null) }
  const selectOrder = (id: string) => { setParams({ order: id }); setCancelFor(null) }
  const total = (showTasks ? tasks.data?.total ?? 0 : 0) + (showOrders ? orders.data?.total ?? 0 : 0)
  // CR-114: what the Admin may pick: in the list, a finished item the server allows in the history; in the history, every item
  const itemOf = (row: (typeof rows)[number]): HistoryItem | null => {
    const ok = history || (row.kind === 'order' ? row.order.canArchive : row.task.canArchive)
    return ok ? { kind: row.kind, id: row.id, code: row.kind === 'order' ? orderCode(row.id) : taskCode(row.id) } : null
  }
  const pickable = canManage ? shown.map(itemOf).filter((x): x is HistoryItem => x !== null) : []
  const pickedItems = pickable.filter((i) => picked.has(`${i.kind}:${i.id}`))
  const togglePick = (i: HistoryItem) => setPicked((old) => { const next = new Set(old); const k = `${i.kind}:${i.id}`; if (next.has(k)) next.delete(k); else next.add(k); return next })
  const allPicked = pickable.length > 0 && pickedItems.length === pickable.length
  const switchView = (v: 'active' | 'history') => { setView(v); setPicked(new Set()); setParams({}); setSearch(''); setAgvFilter(''); setReconOnly(false); setStateFilter(''); setKindFilter(''); setPage(1) }
  const archivedLine = (at?: string | null, by?: string | null, why?: string | null) => at
    ? <div className="muted small">{tr('tasks.archivedInfo', { at: formatDateTime(at), by: by ?? '—' })}{why ? ` · ${/^AUTO_(\d+)D$/.test(why) ? tr('tasks.archivedAuto', { days: why.replace(/\D/g, '') }) : why}` : ''}</div>
    : null

  return (
    <>
      {!compact && <PageHeader
        title={tr('tasks.title')}
        description={tr('linked.roleTasks')}
        actions={noCreate ? undefined : <Button variant="primary" onClick={() => setDialog({ kind: 'create' })}>{tr('tasks.create')}</Button>}
      />}
      {!compact && <Panel title={tr('tasks.sumTitle')} subtitle={tr('tasks.sumSub', { n: (allTasks.data?.items.length ?? 0) + (allOrders.data?.items.length ?? 0) })} className="mb">
        <StackedSummary variant="kpi" items={summary} ariaLabel={tr('tasks.sumTitle')} emptyTitle={tr('tasks.sumEmpty')} />
      </Panel>}
      <div className={`task-layout ${selectedId || selectedOrder ? 'with-detail' : ''}`}>
        <Panel
          title={tr('tasks.listPanel')}
          subtitle={tasks.data ? tr('tasks.listCount', { shown: rows.length, total }) : undefined}
          flush
          actions={
            <>
              <div className="range-switch" role="group" aria-label={tr('tasks.viewAria')}>
                <button type="button" className={history ? '' : 'active'} aria-pressed={!history} onClick={() => switchView('active')}>{tr('tasks.viewActive')}</button>
                <button type="button" className={history ? 'active' : ''} aria-pressed={history} onClick={() => switchView('history')}>{tr('tasks.viewHistory')}</button>
              </div>
              {canManage && pickedItems.length > 0 && (
                <Button size="sm" variant={history ? 'primary' : 'danger'} onClick={() => setHistoryDialog({ mode: history ? 'restore' : 'archive', items: pickedItems })}>
                  {tr(history ? 'tasks.restoreSelected' : 'tasks.archiveSelected', { n: pickedItems.length })}
                </Button>
              )}
              <input type="search" placeholder={tr('tasks.searchCode')} aria-label={tr('tasks.searchCode')} value={search} onChange={(e) => { setSearch(e.target.value); setPage(1) }} />
              {isAdmin && !DEMO_MODE && !history && <label className="inline-check"><input type="checkbox" checked={reconOnly} onChange={(e) => setReconOnly(e.target.checked)} /> {tr('tasks.needsRecon')}</label>}
              <select aria-label={tr('tasks.filterAgv')} value={agvFilter} onChange={(e) => { setAgvFilter(e.target.value); setPage(1) }}>
                <option value="">{tr('tasks.allAgv')}</option>
                {(agvs.data ?? []).map((a) => <option key={a.id} value={a.id}>{a.code}</option>)}
                {robotCodes.map((c) => <option key={c} value={`robot:${c}`}>{agvLabel(c)}</option>)}
              </select>
              <select aria-label={tr('linked.workFilterKind')} value={kindFilter} onChange={(e) => { setKindFilter(e.target.value as '' | 'task' | 'order'); setStateFilter(''); setPage(1) }}>
                <option value="">{tr('linked.workAllKinds')}</option>
                <option value="task">{tr('linked.workKindTask')}</option>
                <option value="order">{tr('linked.workKindOrder')}</option>
              </select>
              <select aria-label={tr('tasks.filterState')} value={stateFilter} onChange={(e) => { setStateFilter(e.target.value); setPage(1) }}>
                <option value="">{tr('tasks.allStates')}</option>
                {kindFilter !== 'order' && <optgroup label={tr('linked.workStatesTask')}>{TASK_STATES.map((s) => <option key={s} value={`task:${s}`}>{TASK_STATE_VI[s]}</option>)}</optgroup>}
                {kindFilter !== 'task' && <optgroup label={tr('linked.workStatesOrder')}>{ORDER_STATES.map((s) => <option key={s} value={`order:${s}`}>{ORDER_STATE_LABEL[s]}</option>)}</optgroup>}
              </select>
            </>
          }
        >
          {orders.error && <div className="notice notice-bad" role="alert">{tr('linked.workOrdersUnavailable')}</div>}
          <Async state={tasks} isEmpty={() => listed.length === 0 && !orders.loading} empty={history ? { title: tr('tasks.historyNone'), hint: tr('tasks.historyNoneHint') } : { title: tr('tasks.none'), hint: stateFilter || kindFilter ? tr('tasks.noneHintFiltered') : tr('tasks.noneHint') }}>
            {() => rows.length === 0 ? (
              <div className="state state-empty"><div><strong>{tr('tasks.noMatch')}</strong></div></div>
            ) : (
              <>
              <div className="table-wrap task-table">
                <table className="grid clickable">
                  <thead>
                    <tr>{canManage && <th className="pick-col"><input type="checkbox" aria-label={tr('tasks.selectAll')} disabled={pickable.length === 0} checked={allPicked}
                      onChange={() => setPicked(allPicked ? new Set() : new Set(pickable.map((i) => `${i.kind}:${i.id}`)))} /></th>}<th>{tr('tasks.colCode')}</th><th>{tr('tasks.colCreated')}</th>{!compact && <th>{tr('tasks.colFlow')}</th>}<th>{tr('tasks.colAgv')}</th><th>{tr('tasks.colSource')}</th><th>{tr('tasks.colDestination')}</th><th>{tr('tasks.colState')}</th><th>{tr('tasks.colActions')}</th></tr>
                  </thead>
                  <tbody>
                    {shown.map((row) => {
                      if (row.kind === 'order') {
                        const o = row.order, route = orderRoute(o)
                        return (
                          <tr key={o.id} data-request={o.requestKey} className={o.id === selectedOrder ? 'selected' : ''} onClick={() => selectOrder(o.id)}>
                            {canManage && <PickCell item={itemOf(row)} picked={picked} onToggle={togglePick} label={(c) => tr('tasks.selectRow', { code: c })} />}
                            <td className="nowrap" title={o.requestKey}><span className="mono">{orderCode(o.id)}</span><div className="muted small">{tr('linked.workKindOrder')} · {o.requestedBy ?? '—'}</div>{archivedLine(o.archivedAt, o.archivedBy, o.archiveReason)}</td>
                            <td className="nowrap num">{formatTime(o.createdAt)}</td>
                            {!compact && <td className="nowrap"><strong>{o.processCode}</strong></td>}
                            <td>{orderRobots(o, codes.agv) || '—'}</td>
                            <td>{route.source}</td>
                            <td>{route.destination ?? '—'}</td>
                            <td><OrderStatePill state={o.state} />{(o.state === 'ReconciliationRequired' || o.racksHeld) && <span className="flag" title={tr('tasks.reconFlag')}> ⚠</span>}</td>
                            <td className="nowrap" onClick={(e) => e.stopPropagation()}>
                              <Button size="sm" onClick={() => selectOrder(o.id)}>{tr('tasks.btnDetail')}</Button>{' '}
                              <Link to={`/routing?order=${o.id}`}>{tr('linked.workOpenRouting')}</Link>
                              {canManage && !history && o.canArchive && <>{' '}<Button size="sm" title={tr('tasks.btnArchiveTitle')} onClick={() => setHistoryDialog({ mode: 'archive', items: [{ kind: 'order', id: o.id, code: orderCode(o.id) }] })}>{tr('tasks.btnArchive')}</Button></>}
                              {canManage && history && <>{' '}<Button size="sm" onClick={() => setHistoryDialog({ mode: 'restore', items: [{ kind: 'order', id: o.id, code: orderCode(o.id) }] })}>{tr('tasks.btnRestore')}</Button></>}
                            </td>
                          </tr>
                        )
                      }
                      const t = row.task
                      return (
                      <tr key={t.id} data-request={t.requestKey} className={t.id === selectedId ? 'selected' : ''} onClick={() => select(t.id)}>
                        {canManage && <PickCell item={itemOf(row)} picked={picked} onToggle={togglePick} label={(c) => tr('tasks.selectRow', { code: c })} />}
                        <td className="nowrap" title={t.requestKey}><span className="mono">{taskCode(t.id)}</span><div className="muted small">{tr('linked.workKindTask')} · {t.requestedBy ?? '—'}</div>{archivedLine(t.archivedAt, t.archivedBy, t.archiveReason)}</td>
                        <td className="nowrap num">{formatTime(t.createdAt)}</td>
                        {!compact && <td className="nowrap"><strong>{flowInfo(t.flow).code}</strong></td>}
                        <td>{t.robotCode ? agvLabel(t.robotCode) : codes.agv(t.agvId)}{t.rcsDispatchState && t.rcsDispatchState !== 'Assigned' && !['Completed', 'Failed', 'Cancelled'].includes(t.state) && <> <Pill tone={t.rcsDispatchState === 'SyncError' ? 'bad' : 'muted'} dot={false}>{tr(`tasks.dispatchState_${t.rcsDispatchState}` as MsgKey)}</Pill></>}</td>
                        <td>{codes.loc(t.sourceLocationId ?? t.requestLocationId)}</td>
                        <td>{codes.loc(t.destinationLocationId)}</td>
                        <td><TaskStatePill state={t.state} />{t.requiresReconciliation && <span className="flag" title={tr('tasks.reconFlag')}> ⚠</span>}</td>
                        <td className="nowrap" onClick={(e) => e.stopPropagation()}>
                          <Button size="sm" onClick={() => select(t.id)}>{tr('tasks.btnDetail')}</Button>{' '}
                          {USER_EDITABLE.includes(t.state) && <><Button size="sm" onClick={() => setDialog({ kind: 'edit', task: t })}>{tr('tasks.btnEdit')}</Button>{' '}<Button size="sm" variant="danger" onClick={() => setDialog({ kind: 'delete', task: t })}>{tr('tasks.btnDelete')}</Button>{' '}</>}
                          {isAdmin && !USER_EDITABLE.includes(t.state) && CANCELLABLE.includes(t.state) && <Button size="sm" variant="danger" onClick={() => select(t.id, true)}>{tr('tasks.btnCancel')}</Button>}
                          {canManage && !history && t.canArchive && <Button size="sm" title={tr('tasks.btnArchiveTitle')} onClick={() => setHistoryDialog({ mode: 'archive', items: [{ kind: 'task', id: t.id, code: taskCode(t.id) }] })}>{tr('tasks.btnArchive')}</Button>}
                          {canManage && history && <Button size="sm" onClick={() => setHistoryDialog({ mode: 'restore', items: [{ kind: 'task', id: t.id, code: taskCode(t.id) }] })}>{tr('tasks.btnRestore')}</Button>}
                        </td>
                      </tr>
                      )
                    })}
                  </tbody>
                </table>
              </div>
              {history && (
              <div className="pad pager">
                {loadedCount < total && <span className="muted small">{tr('tasks.historyCapped', { shown: loadedCount, total })}</span>}
                <Button size="sm" disabled={curPage <= 1} onClick={() => setPage(curPage - 1)}>{tr('logs.prev')}</Button>
                <span className="muted">{tr('logs.page', { page: curPage, total: totalPages })}</span>
                <Button size="sm" disabled={curPage >= totalPages} onClick={() => setPage(curPage + 1)}>{tr('logs.next')}</Button>
              </div>
              )}
              </>
            )}
          </Async>
        </Panel>

        {selectedOrder && <OrderDetailPanel key={selectedOrder} id={selectedOrder} className="task-detail" />}
        {selectedId && (
          <TaskDetail key={selectedId} id={selectedId} codes={codes} askCancel={isAdmin && cancelFor === selectedId} isAdmin={isAdmin}
            onCancelDone={() => setCancelFor(null)} onEdit={(t) => setDialog({ kind: 'edit', task: t })} onDelete={(t) => setDialog({ kind: 'delete', task: t })} />
        )}
        {/* CR-113: under the list, beside the detail (the detail runs down beside both) */}
        <RequestOverview className="task-overview" />
      </div>

      {historyDialog && <HistoryDialog mode={historyDialog.mode} items={historyDialog.items} onClose={() => setHistoryDialog(null)}
        onDone={() => { setPicked(new Set()); setParams({}); tasks.reload(); orders.reload(); allTasks.reload(); allOrders.reload() }} />}
      {dialog?.kind === 'create' && <CreateTaskDialog onClose={() => setDialog(null)} onCreated={(t) => { setDialog(null); setParams({ id: t.id }); tasks.reload() }} onOrderCreated={() => { setDialog(null); void navigate('/routing') }} />}
      {dialog?.kind === 'edit' && <EditTaskDialog task={dialog.task} stationCode={codes.loc(dialog.task.requestLocationId)} onClose={() => setDialog(null)} onChanged={() => tasks.reload()} />}
      {dialog?.kind === 'delete' && <DeleteTaskDialog task={dialog.task} onClose={() => setDialog(null)} onChanged={() => tasks.reload()} />}
    </>
  )
}

/** CR-114: the selection box of one row (empty cell when the item cannot be picked). Clicking it never opens the detail. */
function PickCell({ item, picked, onToggle, label }: { item: HistoryItem | null; picked: ReadonlySet<string>; onToggle: (i: HistoryItem) => void; label: (code: string) => string }) {
  return (
    <td className="pick-col" onClick={(e) => e.stopPropagation()}>
      {item && <input type="checkbox" aria-label={label(item.code)} checked={picked.has(`${item.kind}:${item.id}`)} onChange={() => onToggle(item)} />}
    </td>
  )
}

interface DetailProps {
  id: string
  codes: ReturnType<typeof useCodeMaps>
  askCancel: boolean
  isAdmin: boolean
  onCancelDone: () => void
  onEdit: (t: TransportTask) => void
  onDelete: (t: TransportTask) => void
}

function TaskDetail({ id, codes, askCancel, isAdmin, onCancelDone, onEdit, onDelete }: DetailProps) {
  const tr = useT()
  const agvLabel = useAgvLabel()
  const task = useApi(useCallback(() => api.task(id), [id]), [...EVENTS])
  const history = useApi(useCallback(() => api.taskHistory(id), [id]), [...EVENTS])
  const health = useApi(useCallback(() => api.health(), []))
  const agvs = useApi(useCallback(() => api.agvs(), []))
  const [busy, setBusy] = useState(false)
  const [reason, setReason] = useState('')
  const [confirming, setConfirming] = useState(false)
  const [actionError, setActionError] = useState<string | null>(null)
  const [actionMsg, setActionMsg] = useState<string | null>(null)

  const run = async (action: () => Promise<unknown>, ok?: string) => {
    setBusy(true); setActionError(null); setActionMsg(null)
    try { await action(); if (ok) setActionMsg(ok); task.reload(); history.reload() }
    catch (e) { setActionError(describeError(e)) }
    finally { setBusy(false) }
  }

  return (
    <Panel title={tr('tasks.detailTitle', { code: taskCode(id) })} className="task-detail">
      <Async state={task} empty={{ title: tr('tasks.notFound') }}>
        {(t: TransportTask) => {
          const agv = (agvs.data ?? []).find((a) => a.id === t.agvId)
          const flow = flowInfo(t.flow)
          const editable = USER_EDITABLE.includes(t.state)
          // Cancelling a task an AGV already took, and the simulator step, are Admin-only (also enforced by the API).
          const canCancel = isAdmin && !editable && CANCELLABLE.includes(t.state)
          const simulator = ENGINEERING_TOOLS && isAdmin && health.data?.integration.mode === 'Simulator'
          // CR-081: the operator confirmation of a physical Pick / Drop (Admin; the server applies the same rules as for any other source)
          const confirmLeg: 'pick' | 'drop' | null = !isAdmin || DEMO_MODE || !['Executing', 'CancelPending'].includes(t.state) ? null : !t.pickConfirmedAt ? 'pick' : !t.dropConfirmedAt ? 'drop' : null
          const events = history.data ?? []
          const deviceEvents = events.filter((h) => h.source === 'PLC' || h.source === 'RCS' || DEVICE_EVENT_RE.test(h.event))
          return (
            <>
              {t.requiresReconciliation && (
                <div className="notice notice-warn">{tr('tasks.reconNotice')}</div>
              )}
              {t.archivedAt && <div className="notice">{tr('tasks.archivedNotice', { at: formatDateTime(t.archivedAt), by: t.archivedBy ?? '—' })}</div>}

              <section className="detail-sec">
                <h3>{tr('tasks.secGeneral')}</h3>
                <dl className="kv2">
                  <dt>{tr('tasks.rowFlow')}</dt><dd><strong>{flow.code}</strong> · {flow.label}</dd>
                  <dt>{tr('tasks.rowState')}</dt><dd><TaskStatePill state={t.state} /> <span className="muted" title={t.stateReason ?? undefined}>{describeHistory(t.stateReasonCode, t.stateReasonArgs, t.stateReason)}</span></dd>
                  <dt>{tr('tasks.rowStation')}</dt><dd>{codes.loc(t.requestLocationId)}</dd>
                  <dt>{tr('tasks.rowRequestKey')}</dt><dd className="mono">{t.requestKey}</dd>
                  <dt>{tr('tasks.rowCreated')}</dt><dd>{formatDateTime(t.createdAt)}</dd>
                  <dt>{tr('tasks.rowUpdated')}</dt><dd>{formatDateTime(t.updatedAt)}</dd>
                  <dt>{tr('tasks.rowFinished')}</dt><dd>{formatDateTime(t.finishedAt)}</dd>
                </dl>
              </section>

              <section className="detail-sec">
                <h3>{tr('tasks.secAgv')}</h3>
                <dl className="kv2">
                  <dt>{tr('tasks.rowAgv')}</dt><dd><strong>{t.robotCode ? agvLabel(t.robotCode) : codes.agv(t.agvId)}</strong>{agv && <> · {AGV_ROLE_VI[agv.role]}</>}{t.rcsDispatchState && <> · {tr(`tasks.dispatchState_${t.rcsDispatchState}` as MsgKey)}</>}</dd>
                  <dt>{tr('tasks.rowLeg')}</dt><dd>{LEG_VI[t.leg] ?? t.leg}</dd>
                  <dt>{tr('tasks.rowPlcPermission')}</dt><dd>{t.plcPermissionGranted ? <Pill tone="ok">{tr('tasks.plcGranted')}</Pill> : <Pill tone="muted">{tr('tasks.plcNotGranted')}</Pill>}</dd>
                  <dt>{tr('tasks.rowRcsRequest')}</dt><dd className="mono">{t.rcsRequestCode}</dd>
                  <dt>{tr('tasks.rowRcsTask')}</dt><dd className="mono">{t.rcsTaskCode ?? tr('tasks.rcsNotAccepted')}</dd>
                </dl>
              </section>

              {!DEMO_MODE && <TimelineSection key={t.id} kind="tasks" id={t.id} isAdmin={isAdmin} />}

              <section className="detail-sec">
                <h3>{tr('tasks.secFlow')}</h3>
                <FlowStepper task={t} />
                <div className="route route-line">
                  <div><small>{tr('tasks.from')}</small><strong>{codes.loc(t.sourceLocationId ?? t.requestLocationId)}</strong></div>
                  <span className="route-arrow" aria-hidden="true">➜</span>
                  <div><small>{tr('tasks.to')}</small><strong>{codes.loc(t.destinationLocationId)}</strong></div>
                  <div><small>{tr('tasks.pickedAt')}</small><strong>{formatTime(t.pickConfirmedAt)}</strong></div>
                  <div><small>{tr('tasks.droppedAt')}</small><strong>{formatTime(t.dropConfirmedAt)}</strong></div>
                </div>
              </section>

              {(editable || canCancel || confirmLeg || (simulator && !['Completed', 'Failed', 'Cancelled'].includes(t.state))) && (
                <section className="detail-sec">
                  <h3>{tr('tasks.secActions')}</h3>
                  {askCancel || confirming ? (
                    <div className="cancel-box">
                      <label>{tr('tasks.cancelReasonLabel')}
                        <input type="search" value={reason} onChange={(e) => setReason(e.target.value)} placeholder={tr('tasks.cancelReasonPh')} />
                      </label>
                      <div className="btn-row">
                        <Button variant="danger" disabled={busy || !reason.trim()} onClick={() => void run(() => api.cancelTask(t.id, reason.trim()), tr('tasks.cancelSent')).then(() => { setReason(''); setConfirming(false); onCancelDone() })}>{tr('tasks.confirmCancel')}</Button>
                        <Button onClick={() => { setReason(''); setConfirming(false); onCancelDone() }}>{tr('tasks.skip')}</Button>
                      </div>
                    </div>
                  ) : (
                    <div className="btn-row">
                      {editable && <Button disabled={busy} onClick={() => onEdit(t)}>{tr('tasks.editTask')}</Button>}
                      {editable && <Button variant="danger" disabled={busy} onClick={() => onDelete(t)}>{tr('tasks.deleteTask')}</Button>}
                      {canCancel && <Button variant="danger" disabled={busy} onClick={() => setConfirming(true)}>{tr('tasks.cancelTask')}</Button>}
                      {confirmLeg && <Button disabled={busy} data-confirm={confirmLeg} onClick={() => {
                        if (!window.confirm(tr(confirmLeg === 'pick' ? 'tasks.confirmPickBody' : 'tasks.confirmDropBody'))) return
                        void run(async () => { const r = await api.taskConfirm(t.id, confirmLeg); if (r.outcome === 'Rejected' || r.outcome === 'Ignored') throw new Error(r.message) }, tr('tasks.confirmRecorded'))
                      }}>{tr(confirmLeg === 'pick' ? 'tasks.confirmPick' : 'tasks.confirmDrop')}</Button>}
                      {simulator && <Button variant="primary" disabled={busy} onClick={() => void run(() => api.simulateNext(t.id))}>{tr('tasks.simNext')}</Button>}
                    </div>
                  )}
                  {actionMsg && <div className="notice notice-info">{actionMsg}</div>}
                  {actionError && <div className="notice notice-bad" role="alert">{actionError}</div>}
                </section>
              )}

              {isAdmin && !DEMO_MODE && t.requiresReconciliation && ['Failed', 'Cancelled', 'Completed'].includes(t.state) && (
                <ReconciliationPanel task={t} onChanged={() => { task.reload(); history.reload() }} />
              )}

              <section className="detail-sec">
                <h3>{tr('tasks.secHistory')}</h3>
                <Async state={history} isEmpty={(d) => d.length === 0} empty={{ title: tr('tasks.noHistory') }}>
                  {(rows) => (
                    <ol className="timeline">
                      {rows.map((h) => {
                        const change = h.fromState && h.toState && h.fromState !== h.toState
                        return (
                          <li key={h.id}>
                            <span className="tl-time num">{formatTime(h.occurredAt)}</span>
                            <span className="tl-body">
                              {change ? (
                                <span className="tl-change">
                                  <TaskStatePill state={h.fromState as TaskState} /><span aria-hidden="true">➜</span><TaskStatePill state={h.toState as TaskState} />
                                </span>
                              ) : <strong>{HISTORY_EVENT_VI[h.event] ?? h.event}</strong>}
                              {h.detail && <small title={h.detail}>{describeHistory(h.detailCode, h.detailArgs, h.detail)} <span className="muted">· {SOURCE_VI[h.source] ?? h.source}</span></small>}
                            </span>
                          </li>
                        )
                      })}
                    </ol>
                  )}
                </Async>
              </section>

              <section className="detail-sec">
                <h3>{tr('tasks.secDevice')}</h3>
                {deviceEvents.length === 0 ? (
                  <p className="muted">{tr('tasks.noDevice')}</p>
                ) : (
                  <ul className="event-list">
                    {deviceEvents.map((h) => (
                      <li key={h.id}>
                        <span className="num muted">{formatTime(h.occurredAt)}</span>
                        <Pill tone="info" dot={false}>{SOURCE_VI[h.source] ?? h.source}</Pill>
                        <span>{h.toState && h.fromState !== h.toState ? `→ ${TASK_STATE_VI[h.toState as TaskState] ?? h.toState}` : HISTORY_EVENT_VI[h.event] ?? h.event}{h.detail ? ` · ${describeHistory(h.detailCode, h.detailArgs, h.detail)}` : ''}</span>
                      </li>
                    ))}
                  </ul>
                )}
              </section>
            </>
          )
        }}
      </Async>
    </Panel>
  )
}
