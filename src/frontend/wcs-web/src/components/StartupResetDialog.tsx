import { useEffect, useState } from 'react'
import { api } from '../api/client'
import { useAuth, hasRole } from '../auth/AuthContext'
import { useT } from '../i18n'
import { describeError } from '../i18n/vi'
import { Modal } from './Modal'
import { Button } from './ui'

type Counts = { openOrders: number; openTransactions: number; openLegacyTasks: number; activeReservations: number; racks: number }
type State = { hasOldData: boolean; counts: Counts; confirmText: string }
type Result = { before: Counts; after: Counts; ordersCancelled: number; notes: string[] }

/** CR-141: at the start of a session an Administrator who finds data of an earlier run is asked to keep it or start fresh. Keeping changes nothing; starting fresh needs the typed word and is audited. */
export function StartupResetDialog() {
  const t = useT()
  const { user } = useAuth()
  const admin = hasRole(user, 'Admin')
  const [state, setState] = useState<State | null>(null)
  const [typed, setTyped] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [result, setResult] = useState<Result | null>(null)
  const [confirming, setConfirming] = useState(false)

  useEffect(() => {
    if (!admin || sessionStorage.getItem('wcs.startup.answered') === '1') return
    api.startupState().then((s) => { if (s.hasOldData) setState(s) }).catch(() => { /* a prompt only */ })
  }, [admin])

  const close = () => { sessionStorage.setItem('wcs.startup.answered', '1'); setState(null); setResult(null) }
  if (!state && !result) return null

  const reset = async () => {
    setBusy(true); setError(null)
    try { setResult(await api.startupReset(typed.trim())); setState(null); sessionStorage.setItem('wcs.startup.answered', '1') }
    catch (e) { setError(describeError(e)) }
    finally { setBusy(false) }
  }

  if (result) {
    return (
      <Modal title={t('startup.doneTitle')} onClose={close} footer={<Button variant="primary" onClick={close}>{t('common.close')}</Button>}>
        <p>{t('startup.doneBody', { orders: result.ordersCancelled, racks: result.before.racks })}</p>
        {result.notes.length > 0 && <><p className="muted">{t('startup.notes')}</p><ul>{result.notes.map((n) => <li key={n}>{n}</li>)}</ul></>}
      </Modal>
    )
  }
  const c = state!.counts
  return (
    <Modal title={t('startup.title')} onClose={close}
      footer={confirming ? (
        <>
          <Button onClick={() => { setConfirming(false); setTyped(''); setError(null) }} disabled={busy}>{t('startup.back')}</Button>
          <Button variant="danger" onClick={() => void reset()} disabled={busy || typed.trim() !== state!.confirmText}>{t('startup.reset')}</Button>
        </>
      ) : (
        <>
          <Button variant="primary" onClick={close}>{t('startup.keep')}</Button>
          <Button variant="danger" onClick={() => setConfirming(true)}>{t('startup.fresh')}</Button>
        </>
      )}>
      <p>{t('startup.intro')}</p>
      <ul>
        <li>{t('startup.openOrders', { n: c.openOrders })}</li>
        <li>{t('startup.openTransactions', { n: c.openTransactions })}</li>
        <li>{t('startup.reservations', { n: c.activeReservations })}</li>
        <li>{t('startup.racks', { n: c.racks })}</li>
      </ul>
      {confirming ? (
        <>
          <div className="notice notice-bad" role="alert">{t('startup.warn')}</div>
          <label>{t('startup.typeToConfirm', { word: state!.confirmText })}
            <input value={typed} onChange={(e) => setTyped(e.target.value)} autoFocus autoComplete="off" />
          </label>
          {error && <div className="notice notice-bad" role="alert">{error}</div>}
        </>
      ) : <p className="muted">{t('startup.keepHint')}</p>}
    </Modal>
  )
}
