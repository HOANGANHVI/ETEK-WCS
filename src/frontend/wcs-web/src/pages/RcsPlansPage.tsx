import { useCallback, useState } from 'react'
import { api } from '../api/client'
import type { RcsPlan, RcsPlanDefinition, RcsPlanPhase } from '../api/rcsPlanTypes'
import { Button, Panel } from '../components/ui'
import { useApi } from '../hooks/useApi'
import { useT, type MsgKey } from '../i18n'
import { formatDateTime } from '../i18n/format'
import { describeError } from '../i18n/vi'
import '../styles/runtimeSettings.css'

const phase = (code: string): RcsPlanPhase => ({ positionCode: code, positionType: '00', arriveMethod: '', arrivePosition: '', taskSeq: '', leftMethod: '', leftPosition: '' })
const FIELDS: [keyof RcsPlanPhase, MsgKey][] = [['positionCode', 'rcsPlan.positionCode'], ['positionType', 'rcsPlan.positionType'], ['arriveMethod', 'rcsPlan.arriveMethod'], ['arrivePosition', 'rcsPlan.arrivePosition'],
  ['taskSeq', 'rcsPlan.taskSeq'], ['leftMethod', 'rcsPlan.leftMethod'], ['leftPosition', 'rcsPlan.leftPosition']]

function PhaseFields({ title, value, onChange, name }: { title: string; name: string; value: RcsPlanPhase; onChange: (p: RcsPlanPhase) => void }) {
  const t = useT()
  return (
    <fieldset data-plan-phase={name}>
      <legend>{title}</legend>
      <div className="rs-grid">
        {FIELDS.map(([f, label]) => <label className="field" key={f}><span className="field-label">{t(label)}</span><input data-field={f} value={value[f]} autoComplete="off" onChange={(e) => onChange({ ...value, [f]: e.target.value })} /></label>)}
      </div>
    </fieldset>
  )
}

function Editor({ code, initial, onSaved }: { code: string; initial: { enabled: boolean; plan: RcsPlanDefinition }; onSaved: () => void }) {
  const t = useT()
  const [enabled, setEnabled] = useState(initial.enabled)
  const [plan, setPlan] = useState(initial.plan)
  const [busy, setBusy] = useState(false)
  const [done, setDone] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const check = (key: 'skipReceiveRequest' | 'allowSimulatedPlcInReal' | 'sendAgvCode', label: MsgKey) =>
    <label className="inline-check"><input type="checkbox" data-field={key} checked={plan[key]} onChange={(e) => setPlan({ ...plan, [key]: e.target.checked })} /> {t(label)}</label>
  const save = async () => {
    setBusy(true); setDone(false); setError(null)
    try { await api.saveRcsPlan(code, enabled, plan); setDone(true); onSaved() } catch (e) { setError(describeError(e)) } finally { setBusy(false) }
  }
  return (
    <div data-plan-editor={code}>
      <label className="inline-check"><input type="checkbox" data-field="enabled" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} /> <strong>{t('rcsPlan.enabled')}</strong></label>
      <label className="field"><span className="field-label">{t('rcsPlan.taskTyp')}</span><input data-field="taskTyp" value={plan.taskTyp} maxLength={16} onChange={(e) => setPlan({ ...plan, taskTyp: e.target.value })} /></label>
      <PhaseFields name="pick" title={t('rcsPlan.pick')} value={plan.pick} onChange={(pick) => setPlan({ ...plan, pick })} />
      <PhaseFields name="drop" title={t('rcsPlan.drop')} value={plan.drop} onChange={(drop) => setPlan({ ...plan, drop })} />
      {check('skipReceiveRequest', 'rcsPlan.skipReceive')}
      {check('allowSimulatedPlcInReal', 'rcsPlan.allowSim')}
      {check('sendAgvCode', 'rcsPlan.sendAgv')}
      <div className="btn-row">
        <Button variant="primary" disabled={busy} data-save-plan onClick={() => void save()}>{t('rcsPlan.save')}</Button>
        {done && <span className="notice notice-ok" role="status">{t('rcsPlan.saved')}</span>}
      </div>
      {error && <div className="notice notice-bad" role="alert">{error}</div>}
    </div>
  )
}

/** CR-083 (Admin): which processes run on the real RCS with their own plan. Nothing here sends anything. */
export function RcsPlansPage() {
  const t = useT()
  const plans = useApi(useCallback(() => api.rcsPlans(), []))
  const processes = useApi(useCallback(() => api.processes(), []))
  const [code, setCode] = useState('')
  const list: RcsPlan[] = plans.data ?? []
  const options = (processes.data ?? []).map((p) => p.code).sort()
  const saved = list.find((p) => p.processCode === code)
  const process = (processes.data ?? []).find((p) => p.code === code)
  // a new plan starts with the trigger location of the process as a suggestion; every field is saved only as the Admin leaves it
  const initial = saved ?? {
    enabled: false,
    plan: { taskTyp: '', pick: phase(process?.triggerLocationCodes?.[0] ?? ''), drop: phase(''), skipReceiveRequest: true, allowSimulatedPlcInReal: true, sendAgvCode: false },
  }
  return (
    <div className="rs-page">
      <h1>{t('rcsPlan.title')}</h1>
      <p className="muted">{t('rcsPlan.intro')}</p>
      <Panel title={t('rcsPlan.process')}>
        {list.length === 0 ? <p className="muted small">{t('rcsPlan.none')}</p> : (
          <ul>{list.map((p) => <li key={p.processCode}><strong>{p.processCode}</strong> · {p.plan.taskTyp} · {p.plan.pick.positionCode} → {p.plan.drop.positionCode} · {t(p.enabled ? 'rcsPlan.stateOn' : 'rcsPlan.stateOff')} · <span className="muted small">{formatDateTime(p.updatedAt)} {p.updatedBy}</span>{' '}<Button size="sm" onClick={() => setCode(p.processCode)}>{t('rcsPlan.edit')}</Button></li>)}</ul>
        )}
        <label className="field"><span className="field-label">{t('rcsPlan.chooseProcess')}</span>
          <select value={code} data-field="process" onChange={(e) => setCode(e.target.value)}><option value="">—</option>{options.map((c) => <option key={c} value={c}>{c}</option>)}</select>
        </label>
        {code && !processes.loading && !plans.loading && <Editor key={code} code={code} initial={initial} onSaved={plans.reload} />}
      </Panel>
    </div>
  )
}
