import { useCallback, useState } from 'react'
import { api } from '../../api/client'
import { Modal } from '../../components/Modal'
import { Button, Panel, Pill } from '../../components/ui'
import { useApi } from '../../hooks/useApi'
import { useT } from '../../i18n'
import { formatDateTime } from '../../i18n/format'
import { describeError } from '../../i18n/vi'

/**
 * CR-148: "Stop accepting requests" for the operations page (Admin). It only drives the Maintenance flag that already exists (CR-026, /api/system/maintenance):
 * the server keeps refusing new work and lets running work finish. Nothing of task creation, the PLC or the RCS is changed here.
 */
export function IntakeSwitch() {
  const t = useT()
  const maint = useApi(useCallback(() => api.maintenance(), []), ['MaintenanceChanged'])
  const [reason, setReason] = useState('')
  const [confirm, setConfirm] = useState<boolean | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const m = maint.data
  const stopped = m?.enabled === true
  const apply = async (enabled: boolean) => {
    setBusy(true); setError(null)
    try { await api.setMaintenance(enabled, enabled ? reason.trim() || null : null); setConfirm(null); setReason(''); maint.reload() }
    catch (e) { setError(describeError(e)); setConfirm(null) }
    finally { setBusy(false) }
  }
  return (
    <Panel title={t('ops.intakeTitle')} info={t('ops.intakeInfo')} className={stopped ? 'transfer-maint-on' : undefined}>
      {error && <div className="notice notice-bad" role="alert">{error}</div>}
      <div className="btn-row">
        <Pill tone={stopped ? 'warn' : 'ok'}>{stopped ? t('ops.intakeStopped') : t('ops.intakeOpen')}</Pill>
        {m?.updatedAt && m.changedBy && <span className="muted small">{t('transfer.maintBy', { user: m.changedBy, time: formatDateTime(m.updatedAt) })}</span>}
      </div>
      <p className="muted small">{stopped ? t('ops.intakeStoppedHint') : t('ops.intakeOpenHint')}</p>
      {stopped && m?.reason && <p className="small">{t('transfer.bannerReason', { reason: m.reason })}</p>}
      {!stopped && (
        <label className="field"><span>{t('transfer.maintReason')}</span>
          <input value={reason} maxLength={300} onChange={(e) => setReason(e.target.value)} /></label>
      )}
      <div className="btn-row">
        <Button variant={stopped ? 'primary' : 'danger'} disabled={busy || m === null} onClick={() => setConfirm(!stopped)}>{stopped ? t('ops.intakeResume') : t('ops.intakeStop')}</Button>
      </div>
      {confirm !== null && (
        <Modal title={confirm ? t('ops.intakeStop') : t('ops.intakeResume')} onClose={() => setConfirm(null)}
          footer={<><Button onClick={() => setConfirm(null)}>{t('common.close')}</Button><Button variant={confirm ? 'danger' : 'primary'} disabled={busy} onClick={() => void apply(confirm)}>{confirm ? t('ops.intakeStop') : t('ops.intakeResume')}</Button></>}>
          <p>{confirm ? t('ops.intakeConfirmStop') : t('ops.intakeConfirmResume')}</p>
        </Modal>
      )}
    </Panel>
  )
}
