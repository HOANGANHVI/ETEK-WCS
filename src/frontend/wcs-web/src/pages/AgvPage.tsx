import { CreateTaskDialog } from './TaskDialogs'
import { Link } from 'react-router-dom'
import { Button } from '../components/ui'
import { AmrMapPanel } from '../components/AmrMapPanel'
import { useCallback, useMemo, useState, type ReactNode } from 'react'
import { api } from '../api/client'
import { AgvCard } from '../components/AgvCard'
import { FleetPanel } from '../components/FleetPanel'
import { Async, PageHeader, Panel } from '../components/ui'
import { RcsWorkTable } from '../components/RcsWorkTable'
import type { RcsWork } from '../api/workTypes'
import { isWaitingToBeSent, isWithRcs, workOfAgv } from '../lib/work'
import { StackedSummary, type SummaryItem } from '../components/charts'
import { useApi } from '../hooks/useApi'
import { useClock } from '../hooks/useClock'
import { isActive, useCodeMaps } from '../hooks/useLookups'
import { useT } from '../i18n'
import { useFleet } from '../fleet/fleetState'

const EVENTS = ['TaskCreated', 'TaskStateChanged', 'AgvStatusChanged'] as const
const WORK_EVENTS = ['TaskCreated', 'TaskStateChanged', 'OrderChanged', 'RcsMessageRecorded'] as const

/** CR-156: `noCreate` hides the "create task" button (the operator screen does not create tasks). `compact` (the combined tab of the operator screen) leaves out the "recent tasks by AMR" panels: the order list stands next to the map. Without it the page is as before. */
export function AgvPage({ compact = false, noCreate = false, below }: { compact?: boolean; noCreate?: boolean; below?: ReactNode } = {}) {
  const t = useT()
  const now = useClock(5000).getTime()
  // CR-072
  const [creating, setCreating] = useState(false)
  const [createdNote, setCreatedNote] = useState<string | null>(null)
  const agvs = useApi(useCallback(() => api.agvs(), []), [...EVENTS])
  const fleet = useFleet()
  // CR-028 / CR-031: when the RCS chooses the AMR, or the list comes from the REAL RCS, there is ONE fleet list from the RCS: no AGV1 / AGV2 cards and no per-AGV history
  const managed = fleet.data?.dispatchMode === 'RcsManaged' || fleet.data?.source === 'Real'
  const tasks = useApi(useCallback(() => api.tasks(undefined, 0, 200), []), [...EVENTS])
  // CR-051: what both engines sent to the RCS; shown in the Legacy and in the RcsManaged / Real view
  const work = useApi(useCallback(() => api.rcsWork(false, undefined, 500), []), [...WORK_EVENTS])
  const sent = useMemo(() => (work.data ?? []).filter((w) => w.rcsState !== 'NotSent'), [work.data])
  const waiting = (work.data ?? []).filter(isWaitingToBeSent).length
  const other = sent.filter((w) => !(agvs.data ?? []).some((a) => workOfAgv([w], a).length > 0))
  const locations = useApi(useCallback(() => api.locations(), []))
  const codes = useCodeMaps(locations.data, agvs.data)
  const summary = useMemo<SummaryItem[]>(() => {
    const l = agvs.data ?? []
    const down = (a: (typeof l)[number]) => a.connectionStatus === 'Offline' || a.connectionStatus === 'Error'
    const busy = (a: (typeof l)[number]) => a.busy || workOfAgv(sent, a).some(isWithRcs)
    return [
      { key: 'work', label: t('agv.sumWorking'), tone: 'ok', value: l.filter((a) => !a.dispatchHold && !down(a) && a.connectionStatus === 'Online' && busy(a)).length },
      { key: 'ready', label: t('agv.sumReady'), tone: 'info', value: l.filter((a) => !a.dispatchHold && a.connectionStatus === 'Online' && !busy(a)).length },
      { key: 'hold', label: t('agv.sumHold'), tone: 'warn', value: l.filter((a) => a.dispatchHold).length },
      { key: 'down', label: t('agv.sumDown'), tone: 'bad', value: l.filter((a) => !a.dispatchHold && down(a)).length },
      { key: 'unk', label: t('agv.sumUnknown'), tone: 'muted', value: l.filter((a) => !a.dispatchHold && a.connectionStatus === 'Unknown').length },
    ]
  }, [agvs.data, sent, t])

  return (
    <>
      <PageHeader
        title={t('agv.pageTitle')}
        actions={noCreate ? undefined : <Button variant="primary" onClick={() => { setCreatedNote(null); setCreating(true) }}>{t('tasks.create')}</Button>}
      />
      {createdNote && <div className="notice notice-ok" role="status">{createdNote} <Link to="/tasks">{t('agv.taskOpenList')}</Link></div>}
      {creating && <CreateTaskDialog onClose={() => setCreating(false)} onCreated={() => { setCreating(false); setCreatedNote(t('agv.taskCreated')); tasks.reload(); work.reload() }}
        onOrderCreated={() => { setCreating(false); setCreatedNote(t('agv.taskCreated')); work.reload() }} />}
      {!managed && (
        <Panel title={t('agv.sumTitle')} subtitle={t('agv.sumSub', { n: agvs.data?.length ?? 0 })} className="mb">
          <StackedSummary items={summary} ariaLabel={t('agv.sumTitle')} emptyTitle={t('agv.sumEmpty')} />
        </Panel>
      )}
      <AmrMapPanel />
      {compact ? below : <Async state={fleet} empty={{ title: t('agv.fleetNoData') }}>{(f) => <FleetPanel fleet={f} />}</Async>}
      {!managed && <Async state={agvs} isEmpty={(d) => d.length === 0} empty={{ title: t('agv.emptyTitle'), hint: t('agv.emptyHint') }}>
        {(list) => (
          <div className="agv-grid wide">
            {list.map((a) => {
              const mine = (tasks.data?.items ?? []).filter((t) => t.agvId === a.id) // newest first
              const own = workOfAgv(sent, a)
              return <AgvCard key={a.id} agv={a} task={mine.find(isActive) ?? null} lastTask={mine[0] ?? null} code={codes.loc} now={now} onChanged={() => { agvs.reload(); tasks.reload() }}
                leg={own.find((w) => w.kind === 'OrderLeg' && isWithRcs(w)) ?? null} lastWorkAt={own[0]?.updatedAt ?? null} />
            })}
          </div>
        )}
      </Async>}

      {waiting > 0 && <div className="notice notice-info">{t('linked.rcsWaitingSend', { n: waiting })}</div>}
      {compact ? null : work.error ? <div className="notice notice-bad" role="alert">{t('linked.rcsUnavailable')}</div> : !managed ? (
        <div className="agv-history">
          {(agvs.data ?? []).map((a) => <WorkPanel key={a.id} title={t('agv.recentTasks', { code: a.code })} rows={workOfAgv(sent, a)} />)}
          {other.length > 0 && <WorkPanel title={t('linked.rcsOtherTitle')} rows={other} />}
        </div>
      ) : <div className="agv-history"><WorkPanel title={t('linked.rcsAllTitle')} rows={sent} /></div>}
    </>
  )
}

const WORK_PAGE_SIZE = 10

/** Recent work of one AMR (or the rest): 10 rows a page, newest first, a pager to see older ones. */
function WorkPanel({ title, rows }: { title: string; rows: RcsWork[] }) {
  const t = useT()
  const [page, setPage] = useState(1)
  const totalPages = Math.max(1, Math.ceil(rows.length / WORK_PAGE_SIZE))
  const current = Math.min(page, totalPages)   // the list can shrink while the page is open
  const shown = rows.slice((current - 1) * WORK_PAGE_SIZE, current * WORK_PAGE_SIZE)
  return (
    <Panel title={title} flush>
      {rows.length === 0 ? <div className="state state-empty"><div><strong>{t('linked.rcsNone')}</strong></div></div> : <RcsWorkTable rows={shown} />}
      {totalPages > 1 && (
        <div className="pad pager">
          <Button size="sm" disabled={current <= 1} onClick={() => setPage(current - 1)}>{t('logs.prev')}</Button>
          <span className="muted">{t('logs.page', { page: current, total: totalPages })}</span>
          <Button size="sm" disabled={current >= totalPages} onClick={() => setPage(current + 1)}>{t('logs.next')}</Button>
        </div>
      )}
    </Panel>
  )
}
