import { useCallback, useEffect, useState } from 'react'
import { api } from '../api/client'
import type { LegPlan, LegPlanPhase } from '../api/rcsPlanTypes'
import { Button, Pill } from './ui'
import { useT, type MsgKey } from '../i18n'
import { formatDateTime } from '../i18n/format'
import { describeError } from '../i18n/vi'
import { describeReason } from '../i18n/reasons'

type PlanAction = 'arrived' | 'left' | 'retry' | 'trigger' | 'continue' | 'cancel' | 'reset'

function Phase({ plan, p, open, onPlan, reload }: { plan: LegPlan; p: LegPlanPhase; open: boolean; onPlan: (x: LegPlan) => void; reload: () => void }) {
  const t = useT()
  const [reason, setReason] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const run = async (fn: () => Promise<unknown>) => {
    setBusy(true); setError(null)
    try { await fn(); setReason(''); reload() } catch (e) { setError(describeError(e)) } finally { setBusy(false) }
  }
  const manual = (action: PlanAction, label: MsgKey, variant?: 'danger' | 'primary') =>
    <Button size="sm" variant={variant} disabled={busy || !reason.trim()} data-manual={action} onClick={() => void run(async () => onPlan(await api.legPlanManual(plan.legId, p.phase, action, reason.trim())))}>{t(label)}</Button>
  const held = p.continueState === 'Rejected' || p.continueState === 'Unknown'
  const action = p.stage === 'AwaitArrival' ? 'arrived' : p.stage === 'Continuing' ? 'left' : p.stage === 'Failed' ? 'retry' : null
  // CR-107: the operator lets the AMR in (manual trigger), lets a paused step go on, cancels a step before the AMR is let in, or resets a failed station
  const extra = p.stage === 'AwaitManualTrigger' || p.stage === 'Paused' || p.stage === 'Failed' || p.stage === 'AwaitArrival' || p.stage === 'AwaitPermission'
  return (
    <div className="plan-phase" data-phase={p.phase} data-stage={p.stage}>
      <p>
        <strong>{t(`rcsPlan.phase_${p.phase}` as MsgKey, { station: p.station })}</strong>{' '}
        <Pill tone={p.stage === 'Completed' ? 'ok' : p.stage === 'Failed' || held ? 'bad' : p.stage === 'AwaitArrival' ? 'muted' : 'warn'}>{t(`rcsPlan.stage_${p.stage}` as MsgKey, { value: p.phase === 'Pick' ? 1 : 2 })}</Pill>
        {p.overdue && <>{' '}<Pill tone="bad" data-overdue>{t('rcsPlan.overdue', { s: p.waitSeconds ?? 0 })}</Pill></>}
      </p>
      <ul className="small">
        {p.arrivedAt && <li>{t('rcsPlan.arrived', { at: formatDateTime(p.arrivedAt), by: p.arrivedBy ?? '' })}</li>}
        {p.permittedAt && <li>{t('rcsPlan.permitted', { at: formatDateTime(p.permittedAt), by: p.permittedBy ?? '' })}</li>}
        <li>{t('rcsPlan.continueLine', { seq: p.taskSeq, state: p.continueState ?? t('rcsPlan.continueNotSent') })}{p.continueMessage && ` · ${p.continueMessage}`}{p.continueBlocked && ` · ${p.continueBlocked}`}</li>
        {p.leftAt && <li>{t('rcsPlan.left', { at: formatDateTime(p.leftAt), by: p.leftBy ?? '' })}</li>}
        {p.completedAt && <li>{t('rcsPlan.completed', { at: formatDateTime(p.completedAt) })}</li>}
        {p.note && <li title={p.note}>{describeReason(p.note)}</li>}
      </ul>
      {open && (action || held || extra) && (
        <div className="btn-row">
          <label className="inline-filter">{t('rcsPlan.reason')} <input type="text" value={reason} maxLength={500} onChange={(e) => setReason(e.target.value)} /></label>
          {action === 'arrived' && manual('arrived', 'rcsPlan.manualArrived')}
          {action === 'left' && !held && manual('left', 'rcsPlan.manualLeft')}
          {action === 'retry' && manual('retry', 'rcsPlan.manualRetry')}
          {p.stage === 'AwaitManualTrigger' && manual('trigger', 'rcsPlan.manualTrigger', 'primary')}
          {p.stage === 'Paused' && manual('continue', 'rcsPlan.manualContinue', 'primary')}
          {p.stage === 'Failed' && manual('reset', 'rcsPlan.manualReset', 'danger')}
          {(p.stage === 'AwaitArrival' || p.stage === 'AwaitPermission' || p.stage === 'AwaitManualTrigger' || p.stage === 'Paused') && manual('cancel', 'rcsPlan.manualCancel', 'danger')}
          {held && p.continueId && <>
            <Button size="sm" variant="danger" disabled={busy || !reason.trim()} data-manual="resend" onClick={() => void run(() => api.rcsContinueDecision(p.continueId!, 'resend', reason.trim()))}>{t('rcsPlan.resend')}</Button>
            <Button size="sm" disabled={busy || !reason.trim()} data-manual="confirm" onClick={() => void run(() => api.rcsContinueDecision(p.continueId!, 'confirm', reason.trim()))}>{t('rcsPlan.confirmSent')}</Button>
            {action === 'left' && manual('left', 'rcsPlan.manualLeft')}
          </>}
        </div>
      )}
      {error && <div className="notice notice-bad" role="alert">{error}</div>}
    </div>
  )
}

/** CR-083: the steps of a planned leg of an open Real order (Admin). Read every two seconds while the order is open; reading sends nothing. */
export function LegPlanSection({ legId, open }: { legId: string; open: boolean }) {
  const t = useT()
  const [plan, setPlan] = useState<LegPlan | null>(null)
  const load = useCallback(() => { api.legPlan(legId).then(setPlan).catch(() => { /* the section is shown only when there is a plan */ }) }, [legId])
  useEffect(() => {
    load()
    if (!open) return
    const timer = window.setInterval(load, 2000)
    return () => window.clearInterval(timer)
  }, [load, open])
  if (!plan) return null
  return (
    <section className="detail-sec" data-leg-plan>
      <h3>{t('rcsPlan.progress')} · {plan.processCode} · {plan.taskTyp}</h3>
      <p className="small">{t('rcsPlan.taskId')}: <code className="mono">{plan.rcsTaskId ?? t('rcsPlan.waiting')}</code></p>
      {plan.phases.map((p) => <Phase key={p.phase} plan={plan} p={p} open={open} onPlan={setPlan} reload={load} />)}
      {open && <p className="muted small">{t('rcsPlan.manualHint')}</p>}
    </section>
  )
}
