import { useCallback, useEffect, useState } from 'react'
import { api } from '../api/client'
import type { RcsPlan, RcsPlanDefinition, RcsPlanLocation, RcsPlanPhase, RealPlcMode } from '../api/rcsPlanTypes'
import { Button, Panel, Pill } from '../components/ui'
import { useApi } from '../hooks/useApi'
import { useT, type MsgKey } from '../i18n'
import { formatDateTime } from '../i18n/format'
import { processName } from '../i18n/processNames'
import { describeError } from '../i18n/vi'
import '../styles/runtimeSettings.css'

const phase = (code: string): RcsPlanPhase => ({ positionCode: code, positionType: '00', arriveMethod: '', arrivePosition: '', taskSeq: '', leftMethod: '', leftPosition: '' })
const FIELDS: [keyof RcsPlanPhase, MsgKey][] = [['positionCode', 'rcsPlan.positionCode'], ['positionType', 'rcsPlan.positionType'], ['arriveMethod', 'rcsPlan.arriveMethod'], ['arrivePosition', 'rcsPlan.arrivePosition'],
  ['taskSeq', 'rcsPlan.taskSeq'], ['leftMethod', 'rcsPlan.leftMethod'], ['leftPosition', 'rcsPlan.leftPosition']]

const METHOD_FIELDS = FIELDS.filter(([f]) => f === 'arriveMethod' || f === 'taskSeq' || f === 'leftMethod')

function PhaseFields({ title, value, onChange, name, methodsOnly }: { title: string; name: string; value: RcsPlanPhase; onChange: (p: RcsPlanPhase) => void; methodsOnly?: boolean }) {
  const t = useT()
  return (
    <fieldset data-plan-phase={name}>
      <legend>{title}</legend>
      <div className="rs-grid">
        {(methodsOnly ? METHOD_FIELDS : FIELDS).map(([f, label]) => <label className="field" key={f}><span className="field-label">{t(label)}</span><input data-field={f} value={value[f]} autoComplete="off" onChange={(e) => onChange({ ...value, [f]: e.target.value })} /></label>)}
      </div>
    </fieldset>
  )
}

interface LocationRow extends RcsPlanLocation { code: string }
interface AmrRow { robot: string; number: number }

/** CR-088: one editor for the common configuration (code "*") and for the plan of a process. */
function Editor({ code, initial, onSaved, knownAmrs }: { code: string; initial: { enabled: boolean; plan: RcsPlanDefinition }; onSaved: () => void; knownAmrs: string[] }) {
  const t = useT()
  const isCommon = code === '*'
  const [enabled, setEnabled] = useState(initial.enabled)
  const [plan, setPlan] = useState(initial.plan)
  const [places, setPlaces] = useState<LocationRow[]>(() => Object.entries(initial.plan.locations ?? {}).map(([c, l]) => ({ code: c, ...l })).sort((a, b) => a.code.localeCompare(b.code)))
  const [amrs, setAmrs] = useState<AmrRow[]>(() => Object.entries(initial.plan.amrNumbers ?? {}).map(([robot, number]) => ({ robot, number })))
  const place = (i: number, patch: Partial<LocationRow>) => setPlaces(places.map((r, n) => (n === i ? { ...r, ...patch } : r)))
  const amr = (i: number, patch: Partial<AmrRow>) => setAmrs(amrs.map((r, n) => (n === i ? { ...r, ...patch } : r)))
  const [busy, setBusy] = useState(false)
  const [done, setDone] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const check = (key: 'skipReceiveRequest' | 'allowSimulatedPlcInReal', label: MsgKey) =>
    <label className="inline-check"><input type="checkbox" data-field={key} checked={plan[key]} onChange={(e) => setPlan({ ...plan, [key]: e.target.checked })} /> {t(label)}</label>
  const save = async () => {
    setBusy(true); setDone(false); setError(null)
    // rows without a location code or robot code are not saved
    const body: RcsPlanDefinition = {
      ...plan,
      locations: Object.fromEntries(places.filter((r) => r.code.trim()).map((r) => [r.code.trim(), { positionCode: r.positionCode, positionType: r.positionType, waitPosition: r.waitPosition }])),
      amrNumbers: Object.fromEntries(amrs.filter((r) => r.robot.trim()).map((r) => [r.robot.trim(), r.number])),
    }
    try { await (isCommon ? api.saveRcsCommonPlan(body) : api.saveRcsPlan(code, enabled, body)); setDone(true); onSaved() } catch (e) { setError(describeError(e)) } finally { setBusy(false) }
  }
  return (
    <div data-plan-editor={code}>
      {!isCommon && <label className="inline-check"><input type="checkbox" data-field="enabled" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} /> <strong>{t('rcsPlan.enabled')}</strong></label>}
      {!isCommon && <label className="inline-check"><input type="checkbox" data-field="useCommon" checked={!!plan.useCommon} onChange={(e) => setPlan({ ...plan, useCommon: e.target.checked })} /> {t('rcsPlan.useCommon')}</label>}
      <label className="field"><span className="field-label">{t(plan.useCommon ? 'rcsPlan.taskTypOwn' : 'rcsPlan.taskTyp')}</span><input data-field="taskTyp" value={plan.taskTyp} maxLength={16} onChange={(e) => setPlan({ ...plan, taskTyp: e.target.value })} /></label>
      {!plan.useCommon && <>
        <PhaseFields name="pick" methodsOnly={isCommon} title={t('rcsPlan.pick')} value={plan.pick} onChange={(pick) => setPlan({ ...plan, pick })} />
        <PhaseFields name="drop" methodsOnly={isCommon} title={t('rcsPlan.drop')} value={plan.drop} onChange={(drop) => setPlan({ ...plan, drop })} />
        {check('skipReceiveRequest', 'rcsPlan.skipReceive')}
        {check('allowSimulatedPlcInReal', 'rcsPlan.allowSim')}
      </>}
      {!isCommon && <>
        <label className="field"><span className="field-label">{t('rcsPlan.agvCode')}</span><input data-field="agvCode" value={plan.agvCode ?? ''} maxLength={5} autoComplete="off" onChange={(e) => setPlan({ ...plan, agvCode: e.target.value })} /></label>
        <p className="muted small">{t('rcsPlan.agvCodeHint')}</p>
        {!!plan.agvCode?.trim() && !knownAmrs.includes(plan.agvCode.trim()) && <div className="notice notice-warn" data-agv-unknown>{t('rcsPlan.agvCodeUnknown')}</div>}
      </>}
      {!isCommon && <label className="field"><span className="field-label">{t('rcsPlan.realPlc')}</span>
        <select data-field="realPlc" value={plan.realPlc ?? 'Off'} onChange={(e) => setPlan({ ...plan, realPlc: e.target.value as RealPlcMode })}>
          <option value="Off">{t('rcsPlan.real_Off')}</option><option value="Shadow">{t('rcsPlan.real_Shadow')}</option><option value="Live">{t('rcsPlan.real_Live')}</option>
        </select>
      </label>
      }
      {!isCommon && plan.realPlc === 'Live' && <div className="notice notice-bad" role="alert">{t('rcsPlan.liveWarning')}</div>}

      <h3>{t(plan.useCommon || isCommon ? 'rcsPlan.exceptions' : 'rcsPlan.locations')}</h3>
      <p className="muted small">{t(plan.useCommon || isCommon ? 'rcsPlan.exceptionsHint' : 'rcsPlan.locationsHint')}</p>
      <div className="rs-scroll">
        <table className="rs-table" data-table="plan-locations">
          <thead><tr><th>{t('rcsPlan.locationCode')}</th><th>{t('rcsPlan.positionCode')}</th><th>{t('rcsPlan.positionType')}</th><th>{t('rcsPlan.waitPosition')}</th><th /></tr></thead>
          <tbody>
            {places.map((r, i) => (
              <tr key={i}>
                <td><input aria-label={t('rcsPlan.locationCode')} size={6} value={r.code} onChange={(e) => place(i, { code: e.target.value })} /></td>
                <td><input aria-label={t('rcsPlan.positionCode')} size={10} value={r.positionCode} onChange={(e) => place(i, { positionCode: e.target.value })} /></td>
                <td><input aria-label={t('rcsPlan.positionType')} size={3} value={r.positionType} onChange={(e) => place(i, { positionType: e.target.value })} /></td>
                <td><input aria-label={t('rcsPlan.waitPosition')} size={10} value={r.waitPosition} onChange={(e) => place(i, { waitPosition: e.target.value })} /></td>
                <td><Button size="sm" onClick={() => setPlaces(places.filter((_, n) => n !== i))}>{t('rcsPlan.removeRow')}</Button></td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <div className="btn-row"><Button data-add-location onClick={() => setPlaces([...places, { code: '', positionCode: '', positionType: '00', waitPosition: '' }])}>{t('rcsPlan.addLocation')}</Button></div>

      {!plan.useCommon && <>
      <h3>{t('rcsPlan.amrs')}</h3>
      {amrs.map((r, i) => (
        <div className="btn-row" key={i}>
          <input aria-label={t('rcsPlan.robotCode')} placeholder={t('rcsPlan.robotCode')} size={12} value={r.robot} onChange={(e) => amr(i, { robot: e.target.value })} />
          <select aria-label={t('rcsPlan.amrs')} value={r.number} onChange={(e) => amr(i, { number: Number(e.target.value) })}>{[1, 2, 3].map((n) => <option key={n} value={n}>AGV{n}</option>)}</select>
          <Button size="sm" onClick={() => setAmrs(amrs.filter((_, n) => n !== i))}>{t('rcsPlan.removeRow')}</Button>
        </div>
      ))}
      <div className="btn-row"><Button onClick={() => setAmrs([...amrs, { robot: '', number: 1 }])}>{t('rcsPlan.addAmr')}</Button></div>
      </>}

      <div className="btn-row">
        <Button variant="primary" disabled={busy} data-save-plan onClick={() => void save()}>{t('rcsPlan.save')}</Button>
        {done && <span className="notice notice-ok" role="status">{t('rcsPlan.saved')}</span>}
      </div>
      {error && <div className="notice notice-bad" role="alert">{error}</div>}
    </div>
  )
}

/** CR-086: what WCS read from the physical PLC and what it wrote (in shadow: would have written). Read every three seconds; reading sends nothing. */
function PlcLog() {
  const t = useT()
  const log = useApi(useCallback(() => api.rcsPlanPlc(), []))
  const reload = log.reload
  useEffect(() => { const timer = window.setInterval(reload, 3000); return () => window.clearInterval(timer) }, [reload])
  const data = log.data
  if (!data || (data.signals.length === 0 && data.writes.length === 0)) return <Panel title={t('rcsPlan.plcLog')}><p className="muted small">{t('rcsPlan.plcLogEmpty')}</p></Panel>
  return (
    <Panel title={t('rcsPlan.plcLog')}>
      <div className="rs-scroll">
        <table className="rs-table" data-table="plc-signals">
          <thead><tr><th>{t('rcsPlan.station')}</th><th>{t('rcsPlan.signal')}</th><th>{t('rcsPlan.value')}</th><th>{t('rcsPlan.changedAt')}</th><th>{t('rcsPlan.note')}</th></tr></thead>
          <tbody>{data.signals.map((s) => <tr key={s.station + s.signal}><td>{s.station}</td><td className="mono">{s.signal}</td><td>{s.value}</td><td>{formatDateTime(s.changedAt)}</td><td>{s.note}</td></tr>)}</tbody>
        </table>
      </div>
      <div className="rs-scroll">
        <table className="rs-table" data-table="plc-writes">
          <thead><tr><th>{t('rcsPlan.changedAt')}</th><th>{t('rcsPlan.station')}</th><th>{t('rcsPlan.signal')}</th><th>{t('rcsPlan.value')}</th><th>{t('rcsPlan.writeState')}</th><th>{t('rcsPlan.note')}</th></tr></thead>
          <tbody>{data.writes.map((w) => <tr key={w.id} data-write={w.state}><td>{formatDateTime(w.updatedAt)}</td><td>{w.station}</td><td className="mono">{w.signal}</td><td>{w.value}</td>
            <td><Pill tone={w.state === 'Sent' ? 'ok' : w.state === 'Failed' || w.state === 'Unknown' ? 'bad' : 'muted'}>{t(`rcsPlan.write_${w.state}` as MsgKey)}</Pill></td><td>{w.detail}</td></tr>)}</tbody>
        </table>
      </div>
    </Panel>
  )
}

/** CR-083 (Admin): which processes run on the real RCS with their own plan. Nothing here sends anything. */
export function RcsPlansPage() {
  const t = useT()
  const plans = useApi(useCallback(() => api.rcsPlans(), []))
  const processes = useApi(useCallback(() => api.processes(), []))
  const common = useApi(useCallback(() => api.rcsCommonPlan(), []))
  const agvs = useApi(useCallback(() => api.agvs(), []))
  const knownAmrs = (agvs.data ?? []).map((a) => a.rcsRobotCode).filter((c): c is string => !!c)
  const [code, setCode] = useState('')
  const empty: RcsPlanDefinition = { taskTyp: '', pick: phase(''), drop: phase(''), skipReceiveRequest: false, allowSimulatedPlcInReal: true, realPlc: 'Off' }
  const list: RcsPlan[] = plans.data ?? []
  // CR-087: a process is shown with its name and where it is requested, not by its code alone
  const options = [...(processes.data ?? [])].sort((a, b) => a.code.localeCompare(b.code))
  const title = (c: string) => {
    const p = (processes.data ?? []).find((x) => x.code === c)
    return p ? `${c} – ${processName(c, p.name)}${p.triggerLocationCodes?.length ? ` (${p.triggerLocationCodes.join(', ')})` : ''}` : c
  }
  const saved = list.find((p) => p.processCode === code)
  const process = (processes.data ?? []).find((p) => p.code === code)
  // CR-088: a new plan uses the common configuration; every field is saved only as the Admin leaves it
  const initial = saved ?? {
    enabled: false,
    plan: { ...empty, useCommon: true, pick: phase(process?.triggerLocationCodes?.[0] ?? '') },
  }
  return (
    <div className="rs-page">
      <h1>{t('rcsPlan.title')}</h1>
      <p className="muted">{t('rcsPlan.intro')}</p>
      <Panel title={t('rcsPlan.common')}>
        <p className="muted small">{t('rcsPlan.commonHint')}</p>
        {!common.loading && <Editor key={common.data?.updatedAt ?? 'new'} code="*" knownAmrs={knownAmrs} initial={{ enabled: false, plan: common.data?.plan ?? empty }} onSaved={common.reload} />}
      </Panel>
      <Panel title={t('rcsPlan.process')}>
        {list.length === 0 ? <p className="muted small">{t('rcsPlan.none')}</p> : (
          <ul>{list.map((p) => <li key={p.processCode}><strong>{title(p.processCode)}</strong> · {p.plan.useCommon ? t('rcsPlan.usesCommon') : p.plan.taskTyp} · {p.plan.agvCode ? `AMR ${p.plan.agvCode}` : t('rcsPlan.agvByRcs')} · {t(`rcsPlan.real_${p.plan.realPlc ?? 'Off'}` as MsgKey)} · {t(p.enabled ? 'rcsPlan.stateOn' : 'rcsPlan.stateOff')} · <span className="muted small">{formatDateTime(p.updatedAt)} {p.updatedBy}</span>{' '}<Button size="sm" onClick={() => setCode(p.processCode)}>{t('rcsPlan.edit')}</Button></li>)}</ul>
        )}
        <label className="field"><span className="field-label">{t('rcsPlan.chooseProcess')}</span>
          <select value={code} data-field="process" onChange={(e) => setCode(e.target.value)}><option value="">—</option>{options.map((p) => <option key={p.code} value={p.code}>{title(p.code)}</option>)}</select>
        </label>
        {code && <h3 data-process-title>{title(code)}</h3>}
        {code && !processes.loading && !plans.loading && <Editor key={code} code={code} knownAmrs={knownAmrs} initial={initial} onSaved={plans.reload} />}
      </Panel>
      <PlcLog />
    </div>
  )
}
