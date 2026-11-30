import { useState, type FormEvent } from 'react'
import { api } from '../../api/client'
import type { TraceHit } from '../../api/traceTypes'
import { Button, Panel } from '../../components/ui'
import { useT, type MsgKey } from '../../i18n'
import { describeError } from '../../i18n/vi'
import { ExecutionTimeline, preciseTime, TraceDetailView } from './ExecutionTimeline'

/** CR-080: find the history of a transport order / task by any of its identifiers, and the callbacks nobody owns. Admin only. */
export function TracePage() {
  const t = useT()
  const [text, setText] = useState('')
  const [hits, setHits] = useState<TraceHit[] | null>(null)
  const [selected, setSelected] = useState<TraceHit | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const run = async (e: FormEvent) => {
    e.preventDefault(); setBusy(true); setError(null); setSelected(null)
    try { setHits(await api.traceSearch(text.trim())) } catch (x) { setHits(null); setError(describeError(x)) } finally { setBusy(false) }
  }
  return (
    <div className="stack">
      <Panel title={t('trace.searchTitle')} subtitle={t('trace.searchHint')}>
        <form className="btn-row" onSubmit={(e) => void run(e)}>
          <input type="search" value={text} onChange={(e) => setText(e.target.value)} placeholder={t('trace.searchPh')} aria-label={t('trace.searchPh')} />
          <Button type="submit" variant="primary" disabled={busy || text.trim().length < 3}>{t('trace.searchRun')}</Button>
        </form>
        {error && <div className="notice notice-error" role="alert">{error}</div>}
        {hits && (hits.length === 0 ? <p className="muted">{t('trace.searchNone')}</p> : (
          <div className="table-wrap">
            <table className="grid">
              <thead><tr><th>{t('trace.colTime')}</th><th>{t('trace.searchOwner')}</th><th>{t('trace.colSummary')}</th><th>{t('trace.searchMatched')}</th><th /></tr></thead>
              <tbody>
                {hits.map((h) => (
                  <tr key={`${h.ownerType}:${h.ownerId ?? h.eventId}`}>
                    <td className="nowrap num mono">{h.at ? preciseTime(h.at) : '—'}</td>
                    <td>{t(`trace.owner_${h.ownerType}` as MsgKey)}</td>
                    <td className="mono trace-wrap">{h.label}</td>
                    <td className="mono">{h.matchedBy}</td>
                    <td><Button size="sm" onClick={() => setSelected(h)}>{t('trace.searchOpen')}</Button></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ))}
      </Panel>
      {selected && (
        <Panel title={selected.label} subtitle={selected.ownerId ?? undefined}>
          {selected.ownerId && (selected.ownerType === 'Order' || selected.ownerType === 'Task')
            ? <ExecutionTimeline key={selected.ownerId} kind={selected.ownerType === 'Order' ? 'orders' : 'tasks'} id={selected.ownerId} isAdmin />
            : selected.eventId ? <TraceDetailView key={selected.eventId} id={selected.eventId} /> : null}
        </Panel>
      )}
    </div>
  )
}
