import { useCallback, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import { useApi } from '../hooks/useApi'
import { useT } from '../i18n'
import { formatDateTime } from '../i18n/format'
import { describeError, TASK_STATE_VI } from '../i18n/vi'
import { ORDER_STATE_LABEL } from '../i18n/routing'
import type { TaskState } from '../api/types'
import { blockerAction, blockerLink } from '../lib/rackBlock'
import { Button } from './ui'

/**
 * CR-157: what holds a location (reservations and open orders that use it), also when no rack stands there, with a link to each order, a cancel button where the order may be cancelled
 * (the server applies the same rule as everywhere: not while a leg runs or the rack is on the AMR) and, for a Buffer with an open request to reconcile, the Admin's button to close it.
 * Nothing is decided here; an Admin sees it (the server refuses anyone else).
 */
export function LocationHolders({ code, isBuffer, canAct = false, onChanged }: { code: string; isBuffer: boolean; canAct?: boolean; onChanged?: () => void }) {
  const t = useT()
  const holders = useApi(useCallback(() => api.locationHolders(code), [code]), ['InventoryChanged', 'OrderChanged', 'TaskStateChanged'])
  const mismatches = useApi(useCallback(() => (isBuffer ? api.bufferMismatches() : Promise.resolve([])), [isBuffer]), ['InventoryChanged'])
  const [busy, setBusy] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const open = (mismatches.data ?? []).find((m) => m.locationCode === code && m.status === 'Open')
  const run = async (key: string, action: () => Promise<unknown>) => {
    setBusy(key); setError(null)
    try { await action(); holders.reload(); mismatches.reload(); onChanged?.() } catch (e) { setError(describeError(e)) } finally { setBusy(null) }
  }
  const list = holders.data ?? []
  if (holders.error) return <div className="notice notice-bad" role="alert">{holders.error}</div>
  if (list.length === 0 && !open) return null
  return (
    <section className="location-holders" data-section="holders">
      <h3 className="mini-title">{t('linked.holdersTitle')}</h3>
      {error && <div className="notice notice-bad" role="alert">{error}</div>}
      {list.length === 0 ? <p className="muted small">{t('linked.holdersNone')}</p> : (
        <ul className="event-list">
          {list.map((b) => (
            <li key={b.id}>
              <span>
                <span className="mono">{b.reference}</span> · {b.process ?? '—'} · {b.kind === 'Order' ? ORDER_STATE_LABEL[b.state] ?? b.state : TASK_STATE_VI[b.state as TaskState] ?? b.state}
              </span>
              <span className="btn-row">
                <Link to={blockerLink(b)}>{t(b.kind === 'Order' ? 'linked.rackOpenOrder' : 'linked.rackOpenTask')}</Link>
                {canAct && b.kind === 'Order' && blockerAction(b) === 'cancelOrder' && (
                  <Button size="sm" variant="danger" disabled={busy !== null} onClick={() => void run(b.id, () => api.routingCancel(b.id))}>{t('linked.holdersCancel')}</Button>
                )}
              </span>
            </li>
          ))}
        </ul>
      )}
      {open && (
        <div className="notice notice-warn" role="status">
          {t(canAct ? 'linked.holdersReconOpen' : 'linked.holdersReconOpenView')}{' '}
          {canAct && <Button size="sm" variant="primary" disabled={busy !== null} onClick={() => void run(open.id, () => api.bufferMismatchResolve(open.id, ''))}>{t('linked.holdersCloseRecon')}</Button>}
          <div className="small" data-recon-detail>{t('linked.holdersReconDetail', { inv: t(open.inventoryOccupied ? 'linked.holdersOccupied' : 'linked.holdersEmpty'), n: open.rackCount, sensor: t(open.sensorOccupied ? 'linked.holdersOccupied' : 'linked.holdersEmpty'), at: formatDateTime(open.detectedAt) })}</div>
        </div>
      )}
    </section>
  )
}
