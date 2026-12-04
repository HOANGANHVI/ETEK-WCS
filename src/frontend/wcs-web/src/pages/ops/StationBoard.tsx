import { useCallback, useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../../api/client'
import type { StationBoardRow } from '../../api/routingTypes'
import { Modal } from '../../components/Modal'
import { Button, Pill } from '../../components/ui'
import { useApi } from '../../hooks/useApi'
import { useT, type MsgKey } from '../../i18n'
import { describeError } from '../../i18n/vi'
import { describeReason } from '../../i18n/reasons'

const REFRESH_MS = 3000

type Tone = 'ok' | 'warn' | 'bad' | 'info' | 'muted'

/** CR-127: red = an error at the station, amber = a person is needed or the step waits too long, blue = running, grey = idle. */
function stationTone(r: StationBoardRow): Tone {
  if (r.state === 'Fault' || r.state === 'Failed' || r.state === 'Error') return 'bad'
  if (r.state === 'RequestLost' || r.state === 'ManualTrigger' || r.overdue) return 'warn'
  return r.state === 'Running' ? 'info' : 'muted'
}

const needsAction = (r: StationBoardRow): boolean => stationTone(r) === 'bad' || stationTone(r) === 'warn'

const show = (v: number | null) => (v === null ? '–' : String(v))

/**
 * CR-127 (project owner 2026-12-04): every PLC station as one tile, for the operator at the station (works on a tablet). A tile that needs action is red or amber and carries ONE
 * button: it resets a failed step or cancels a step the AMR has not entered (cancelTask, AGV_ / Mission_Feedback = 0), or cancels the order with the RCS when the AMR is in the station
 * (then reconciliation). Every press asks to confirm that the site is safe. Nothing here moves a rack or changes inventory.
 */
export function StationBoard() {
  const t = useT()
  const board = useApi(useCallback(() => api.stationBoard(), []), ['OrderChanged'])
  const [chosen, setChosen] = useState<StationBoardRow | null>(null)
  const [reason, setReason] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [done, setDone] = useState<string | null>(null)
  const { reload } = board
  useEffect(() => {
    const timer = setInterval(reload, REFRESH_MS)
    return () => clearInterval(timer)
  }, [reload])

  const open = (r: StationBoardRow) => { setChosen(r); setReason(t('ops.sbReasonDefault')); setError(null); setDone(null) }
  const confirm = async () => {
    if (!chosen || busy || !reason.trim()) return
    setBusy(true); setError(null)
    try { await api.stationClear(chosen.station, reason.trim()); setDone(chosen.station); setChosen(null); reload() }
    catch (e) { setError(describeError(e)) }
    finally { setBusy(false) }
  }

  const rows = board.data ?? []
  const attention = rows.filter(needsAction).length
  return (
    <section className="panel station-board" aria-label={t('ops.sbTitle')}>
      <div className="station-board-head">
        <h3>{t('ops.sbTitle')}</h3>
        {board.data && <Pill tone={attention > 0 ? 'bad' : 'ok'}>{attention > 0 ? t('ops.sbNeed', { n: attention }) : t('ops.sbAllOk')}</Pill>}
      </div>
      <p className="muted small">{t('ops.sbNote')}</p>
      {board.error && !board.data && <div className="notice notice-bad" role="alert">{board.error}</div>}
      {done && <div className="notice notice-ok" role="status">{t('ops.sbDone', { station: done })}</div>}
      {board.data && rows.length === 0 && <p className="muted">{t('ops.sbNone')}</p>}
      <div className="station-grid">
        {rows.map((r) => (
          <article key={r.station} className={`station-tile tone-${stationTone(r)}`} data-station={r.station}>
            <header>
              <strong className="station-name">{r.station}</strong>
              <span className="muted small">{r.location !== r.station ? `${r.location} · ` : ''}{r.plcId}</span>
            </header>
            <div className="station-state">
              <Pill tone={stationTone(r)}>{t(`ops.sbState_${r.state}` as MsgKey)}</Pill>
              {r.overdue && r.waitSeconds !== null && <Pill tone="warn">{t('ops.sbOverdue', { s: r.waitSeconds })}</Pill>}
              {r.safety && <Pill tone="bad">{t('ops.sbSafety')}</Pill>}
            </div>
            {r.orderId && (
              <p className="small">
                <Link to={`/routing?order=${r.orderId}`} className="mono">{r.requestKey}</Link>
                {r.phase && <span className="muted"> · {t('ops.sbStep', { phase: r.phase, stage: r.stage ?? '' })}</span>}
              </p>
            )}
            {r.note && <p className="small muted station-note" title={r.note}>{describeReason(r.note)}</p>}
            <p className="small mono muted">{t('ops.sbSignals', { req: show(r.request), ready: show(r.ready), done: show(r.completed), agv: show(r.agv), fb: show(r.feedback) })}</p>
            {r.action && needsAction(r) && (
              <Button variant="danger" className="station-btn" onClick={() => open(r)}>{t(`ops.sbBtn_${r.action}` as MsgKey)}</Button>
            )}
            {r.action && !needsAction(r) && (
              <Button size="sm" className="station-btn" onClick={() => open(r)}>{t(`ops.sbBtn_${r.action}` as MsgKey)}</Button>
            )}
          </article>
        ))}
      </div>
      {chosen && chosen.action && (
        <Modal title={t('ops.sbConfirmTitle', { station: chosen.station })} onClose={() => setChosen(null)}
          footer={<><Button onClick={() => setChosen(null)}>{t('routing.closeDialog')}</Button>
            <Button variant="danger" disabled={busy || !reason.trim()} onClick={() => void confirm()}>{t('routing.confirm')}</Button></>}>
          <p>{t(`ops.sbConfirm_${chosen.action}` as MsgKey, { station: chosen.station })}</p>
          {error && <div className="notice notice-error" role="alert">{error}</div>}
          <label>{t('ops.sbReason')}<input type="text" value={reason} maxLength={500} onChange={(e) => setReason(e.target.value)} /></label>
        </Modal>
      )}
    </section>
  )
}
