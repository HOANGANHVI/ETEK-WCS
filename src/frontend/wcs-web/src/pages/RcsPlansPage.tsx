import { useCallback, useEffect, useState } from 'react'
import { api } from '../api/client'
import { ApiRequestError } from '../api/errors'
import type { RcsPlan, RcsPlanDefinition, RcsPlanLocation, RcsPlanPhase, RealPlcMode, PlanAttention } from '../api/rcsPlanTypes'
import { Button, Panel, Pill, PageTitle } from '../components/ui'
import { useApi } from '../hooks/useApi'
import { useT, type MsgKey } from '../i18n'
import { formatDateTime } from '../i18n/format'
import { processName } from '../i18n/processNames'
import { describeError } from '../i18n/vi'
import { describeReason } from '../i18n/reasons'
import '../styles/runtimeSettings.css'

const phase = (code: string): RcsPlanPhase => ({ positionCode: code, positionType: '00', arriveMethod: '', arrivePosition: '', taskSeq: '', leftMethod: '', leftPosition: '' })

/** CR-093 (project owner): what the RCS of the site reports is filled in, the Admin does not type it: the AMR arrives ("applyToAgv" / "applyFromAgv"), WCS continues sub task 2 / 4, and "release" says it left.
 *  The positions follow the location codes (CR-088). Every value stays changeable under "Advanced". */
const DEFAULTS = { pick: { arriveMethod: 'applyToAgv', taskSeq: '2', leftMethod: 'release' }, drop: { arriveMethod: 'applyFromAgv', taskSeq: '4', leftMethod: 'release' } }
const filled = (part: 'pick' | 'drop', p: RcsPlanPhase): RcsPlanPhase => ({ ...p, arriveMethod: p.arriveMethod || DEFAULTS[part].arriveMethod, taskSeq: p.taskSeq || DEFAULTS[part].taskSeq, leftMethod: p.leftMethod || DEFAULTS[part].leftMethod })
const emptyPlan = (): RcsPlanDefinition => ({ taskTyp: '', pick: filled('pick', phase('')), drop: filled('drop', phase('')), skipReceiveRequest: false, allowSimulatedPlcInReal: true, realPlc: 'Off' })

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

/** CR-095: the reason of a refused save; where the translation cannot name the field or the location, the server's own sentence follows it. */
const reason = (e: unknown) => (e instanceof ApiRequestError && (e.code === 'RCS_PLAN_INVALID' || e.code === 'RCS_PLAN_POSITIONS_MISSING') ? `${describeError(e)} (${e.message})` : describeError(e))

/** CR-088: one editor for the common configuration (code "*") and for the advanced settings of a process (CR-093: switch, PLC mode and AMR are set in the table; they are kept here as saved). */
function Editor({ code, initial, onSaved }: { code: string; initial: { enabled: boolean; plan: RcsPlanDefinition }; onSaved: () => void }) {
  const t = useT()
  const isCommon = code === '*'
  const [plan, setPlan] = useState(initial.plan)
  const [places, setPlaces] = useState<LocationRow[]>(() => Object.entries(initial.plan.locations ?? {}).map(([c, l]) => ({ code: c, ...l })).sort((a, b) => a.code.localeCompare(b.code)))
  const [amrs, setAmrs] = useState<AmrRow[]>(() => Object.entries(initial.plan.amrNumbers ?? {}).map(([robot, number]) => ({ robot, number })))
  const place = (i: number, patch: Partial<LocationRow>) => setPlaces(places.map((r, n) => (n === i ? { ...r, ...patch } : r)))
  const amr = (i: number, patch: Partial<AmrRow>) => setAmrs(amrs.map((r, n) => (n === i ? { ...r, ...patch } : r)))
  const [busy, setBusy] = useState(false)
  const [done, setDone] = useState(false)
  const [error, setError] = useState<string | null>(null)
  // CR-093: a common configuration that differs from what the site's RCS reports is said openly (the fields are folded away): wrong values mean no callback ever matches
  const differing = isCommon ? (['pick', 'drop'] as const).flatMap((part) => (['arriveMethod', 'taskSeq', 'leftMethod'] as const)
    .filter((f) => plan[part][f].trim().toLowerCase() !== DEFAULTS[part][f].toLowerCase())
    .map((f) => `${t(part === 'pick' ? 'rcsPlan.pick' : 'rcsPlan.drop')} · ${t(FIELDS.find(([name]) => name === f)![1])} = "${plan[part][f]}" (${DEFAULTS[part][f]})`)) : []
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
    try { await (isCommon ? api.saveRcsCommonPlan(body) : api.saveRcsPlan(code, initial.enabled, body)); setDone(true); onSaved() } catch (e) { setError(reason(e)) } finally { setBusy(false) }
  }
  return (
    <div data-plan-editor={code}>
      {isCommon && <label className="inline-check"><input type="checkbox" data-field="manualTrigger" checked={!!plan.manualTrigger} onChange={(e) => setPlan({ ...plan, manualTrigger: e.target.checked })} /> {t('rcsPlan.manualTriggerMode')}</label>}
      {isCommon && plan.manualTrigger && <p className="muted small">{t('rcsPlan.manualTriggerHint')}</p>}
      {!isCommon && <label className="inline-check"><input type="checkbox" data-field="useCommon" checked={!!plan.useCommon} onChange={(e) => setPlan({ ...plan, useCommon: e.target.checked })} /> {t('rcsPlan.useCommon')}</label>}
      <label className="field"><span className="field-label">{t(plan.useCommon ? 'rcsPlan.taskTypOwn' : 'rcsPlan.taskTyp')}</span><input data-field="taskTyp" value={plan.taskTyp} maxLength={16} onChange={(e) => setPlan({ ...plan, taskTyp: e.target.value })} /></label>
      {differing.length > 0 && <div className="notice notice-warn" data-not-default>
        {t('rcsPlan.notDefault')}
        <ul>{differing.map((d) => <li key={d}>{d}</li>)}</ul>
        <Button size="sm" data-use-defaults onClick={() => { setDone(false); setPlan({ ...plan, pick: { ...plan.pick, ...DEFAULTS.pick }, drop: { ...plan.drop, ...DEFAULTS.drop } }) }}>{t('rcsPlan.useDefaults')}</Button>
      </div>}
      {isCommon && <div className="btn-row">
        <Button variant="primary" disabled={busy} data-save-plan onClick={() => void save()}>{t('rcsPlan.save')}</Button>
        {done && <span className="notice notice-ok" role="status">{t('rcsPlan.saved')}</span>}
      </div>}
      <details data-advanced={code} open={!isCommon}>
      <summary>{t('rcsPlan.advanced')}</summary>
      {!plan.useCommon && <>
        <PhaseFields name="pick" methodsOnly={isCommon} title={t('rcsPlan.pick')} value={plan.pick} onChange={(pick) => setPlan({ ...plan, pick })} />
        <PhaseFields name="drop" methodsOnly={isCommon} title={t('rcsPlan.drop')} value={plan.drop} onChange={(drop) => setPlan({ ...plan, drop })} />
        {check('skipReceiveRequest', 'rcsPlan.skipReceive')}
        {check('allowSimulatedPlcInReal', 'rcsPlan.allowSim')}
      </>}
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
          <select aria-label={t('rcsPlan.amrs')} value={r.number} onChange={(e) => amr(i, { number: Number(e.target.value) })}>{[1, 2, 3, 4, 5, 6, 7, 8, 9].map((n) => <option key={n} value={n}>AGV{n}</option>)}</select>
          <Button size="sm" onClick={() => setAmrs(amrs.filter((_, n) => n !== i))}>{t('rcsPlan.removeRow')}</Button>
        </div>
      ))}
      <div className="btn-row"><Button onClick={() => setAmrs([...amrs, { robot: '', number: 1 }])}>{t('rcsPlan.addAmr')}</Button></div>
      </>}

      </details>
      {!isCommon && <div className="btn-row">
        <Button variant="primary" disabled={busy} data-save-plan onClick={() => void save()}>{t('rcsPlan.saveAdvanced')}</Button>
        {done && <span className="notice notice-ok" role="status">{t('rcsPlan.saved')}</span>}
      </div>}
      {error && <div className="notice notice-bad" role="alert">{error}</div>}
    </div>
  )
}

/** CR-101: stations that still hold the request of an order that failed or was cancelled. Nothing is created until an Admin says so. */
/** CR-107: the steps an operator should look at, read every two seconds (reading sends nothing). The buttons are those of the step panel: each needs a reason. */
function Attention() {
  const t = useT()
  const list = useApi(useCallback(() => api.planAttention(), []))
  const reload = list.reload
  useEffect(() => { const timer = window.setInterval(reload, 2000); return () => window.clearInterval(timer) }, [reload])
  const [reason, setReason] = useState('')
  const [error, setError] = useState<string | null>(null)
  const act = async (a: PlanAttention, action: string) => {
    setError(null)
    try { await api.legPlanManual(a.legId, a.phase, action, reason.trim()); setReason(''); reload() } catch (e) { setError(describeError(e)) }
  }
  const rows = list.data ?? []
  const safety = rows.filter((a) => a.safety)
  const btn = (a: PlanAttention, action: string, label: MsgKey, variant?: 'danger' | 'primary') =>
    <Button size="sm" variant={variant} disabled={!reason.trim()} data-attention-action={action} onClick={() => void act(a, action)}>{t(label)}</Button>
  return (
    <Panel title={`${t('rcsPlan.attention')} (${rows.length})`}>
      {safety.map((a) => <div key={a.legId} className="notice notice-bad" role="alert" data-safety={a.station}>{t('rcsPlan.safetyAlert', { station: a.station })}</div>)}
      {rows.length === 0 ? <p className="muted small">{t('rcsPlan.attentionEmpty')}</p> : <>
        <label className="inline-filter">{t('rcsPlan.reason')} <input type="text" data-attention-reason value={reason} maxLength={500} onChange={(e) => setReason(e.target.value)} /></label>
        <div className="rs-scroll">
          <table className="rs-table" data-table="plan-attention">
            <thead><tr><th>{t('rcsPlan.station')}</th><th>{t('rcsPlan.process')}</th><th>{t('rcsPlan.attentionKind')}</th><th>{t('rcsPlan.note')}</th><th /></tr></thead>
            <tbody>{rows.map((a) => <tr key={`${a.legId}:${a.phase}`} data-attention={a.kind}>
              <td>{a.station} · {t(`rcsPlan.phase_${a.phase}` as MsgKey, { station: '' })}</td><td>{a.processCode}<div className="muted small mono">{a.requestKey}</div></td>
              <td><Pill tone={a.kind === 'Overdue' || a.kind === 'ManualTrigger' ? 'warn' : 'bad'}>{t(`rcsPlan.attention_${a.kind}` as MsgKey, { s: a.waitSeconds ?? 0 })}</Pill></td>
              <td className="small" title={a.note ?? undefined}>{describeReason(a.note)}</td>
              <td className="btn-row">
                {a.kind === 'ManualTrigger' && btn(a, 'trigger', 'rcsPlan.manualTrigger', 'primary')}
                {a.kind === 'RequestLost' && btn(a, 'continue', 'rcsPlan.manualContinue', 'primary')}
                {(a.kind === 'Fault' || a.kind === 'Failed') && btn(a, 'reset', 'rcsPlan.manualReset', 'danger')}
                {(a.kind === 'ManualTrigger' || a.kind === 'RequestLost' || a.kind === 'Overdue' && (a.stage === 'AwaitArrival' || a.stage === 'AwaitPermission')) && btn(a, 'cancel', 'rcsPlan.manualCancel', 'danger')}
              </td>
            </tr>)}</tbody>
          </table>
        </div>
        <p className="muted small">{t('rcsPlan.attentionHint')}</p>
      </>}
      {error && <div className="notice notice-bad" role="alert">{error}</div>}
    </Panel>
  )
}

function PendingRequests() {
  const t = useT()
  const log = useApi(useCallback(() => api.rcsPlanPlc(), []))
  const reload = log.reload
  useEffect(() => { const timer = window.setInterval(reload, 3000); return () => window.clearInterval(timer) }, [reload])
  const [asking, setAsking] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const act = async (station: string, create: boolean) => {
    setAsking(null); setError(null)
    try { await (create ? api.acceptPlcRequest(station) : api.dismissPlcRequest(station)); reload() } catch (e) { setError(describeError(e)) }
  }
  const pending = log.data?.pending ?? []
  return (
    <Panel title={`${t('rcsPlan.pending')} (${pending.length})`}>
      {pending.length === 0 ? <p className="muted small">{t('rcsPlan.pendingEmpty')}</p> : (
        <div className="rs-scroll">
          <table className="rs-table" data-table="plc-pending">
            <thead><tr><th>{t('rcsPlan.station')}</th><th>{t('rcsPlan.value')}</th><th>{t('rcsPlan.process')}</th><th>{t('rcsPlan.changedAt')}</th><th>{t('rcsPlan.note')}</th><th /></tr></thead>
            <tbody>{pending.map((p) => <tr key={p.station} data-pending={p.station}>
              <td>{p.station}</td><td>{p.value}</td><td>{p.processCode}</td><td>{formatDateTime(p.at)}</td>
              <td><Pill tone={p.state === 'Manual' ? 'warn' : 'bad'}>{t(p.state === 'Manual' ? 'rcsPlan.pendingManual' : p.state === 'Cancelled' ? 'rcsPlan.pendingCancelled' : 'rcsPlan.pendingFailed')}</Pill> <span className="muted small" title={p.reason ?? undefined}>{describeReason(p.reason)}</span></td>
              <td>{p.state === 'Manual' && asking !== p.station
                ? <><Button size="sm" variant="primary" data-manual-create={p.station} onClick={() => setAsking(p.station)}>{t('rcsPlan.manualCreate')}</Button>{' '}<Button size="sm" data-dismiss onClick={() => void act(p.station, false)}>{t('rcsPlan.dismiss')}</Button></>
                : asking === p.station
                ? <><Button size="sm" variant="danger" data-pending-yes onClick={() => void act(p.station, true)}>{t('rcsPlan.pendingYes')}</Button>{' '}<Button size="sm" onClick={() => setAsking(null)}>{t('rcsPlan.close')}</Button></>
                : <><Button size="sm" variant="primary" data-recreate onClick={() => setAsking(p.station)}>{t('rcsPlan.recreate')}</Button>{' '}<Button size="sm" data-dismiss onClick={() => void act(p.station, false)}>{t('rcsPlan.dismiss')}</Button></>}</td>
            </tr>)}</tbody>
          </table>
        </div>
      )}
      {asking && <div className="notice notice-bad" role="alert" data-pending-confirm>{t('rcsPlan.acceptAsk', { station: asking })}</div>}
      {error && <div className="notice notice-bad" role="alert">{error}</div>}
    </Panel>
  )
}

/** CR-086: what WCS read from the physical PLC and what it wrote (in shadow: would have written). Read every three seconds; reading sends nothing. */
function PlcLog() {
  const t = useT()
  const log = useApi(useCallback(() => api.rcsPlanPlc(), []))
  const reload = log.reload
  // CR-097: an Admin takes the request value of a station as a new one; asked twice, because a task may then be sent
  const [asking, setAsking] = useState<string | null>(null)
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null)
  const accept = async (station: string) => {
    setAsking(null); setMessage(null)
    try { await api.acceptPlcRequest(station); setMessage({ ok: true, text: t('rcsPlan.acceptDone', { station }) }); reload() } catch (e) { setMessage({ ok: false, text: describeError(e) }) }
  }
  useEffect(() => { const timer = window.setInterval(reload, 3000); return () => window.clearInterval(timer) }, [reload])
  const data = log.data
  if (!data || (data.signals.length === 0 && data.writes.length === 0)) return <Panel title={t('rcsPlan.plcLog')}><p className="muted small">{t('rcsPlan.plcLogEmpty')}</p></Panel>
  return (
    <Panel title={t('rcsPlan.plcLog')}>
      {asking && <div className="notice notice-bad" role="alert" data-accept-confirm>{t('rcsPlan.acceptAsk', { station: asking })}{' '}
        <Button size="sm" variant="danger" data-accept-yes onClick={() => void accept(asking)}>{t('rcsPlan.acceptYes')}</Button>{' '}<Button size="sm" onClick={() => setAsking(null)}>{t('rcsPlan.close')}</Button></div>}
      {message && <div className={`notice ${message.ok ? 'notice-ok' : 'notice-bad'}`} role="status">{message.text}</div>}
      <div className="rs-scroll">
        <table className="rs-table" data-table="plc-signals">
          <thead><tr><th>{t('rcsPlan.station')}</th><th>{t('rcsPlan.signal')}</th><th>{t('rcsPlan.value')}</th><th>{t('rcsPlan.changedAt')}</th><th>{t('rcsPlan.note')}</th><th /></tr></thead>
          <tbody>{data.signals.map((s) => <tr key={s.station + s.signal} data-signal={`${s.station}:${s.signal}`}><td>{s.station}</td><td className="mono">{s.signal}</td><td>{s.value}</td><td>{formatDateTime(s.changedAt)}</td><td title={s.note ?? undefined}>{describeReason(s.note)}</td>
            <td>{s.signal === 'PLC_MissionRequest' && s.value !== 0 && <Button size="sm" data-accept={s.station} onClick={() => { setMessage(null); setAsking(s.station) }}>{t('rcsPlan.accept')}</Button>}</td></tr>)}</tbody>
        </table>
      </div>
      <div className="rs-scroll">
        <table className="rs-table" data-table="plc-writes">
          <thead><tr><th>{t('rcsPlan.changedAt')}</th><th>{t('rcsPlan.station')}</th><th>{t('rcsPlan.signal')}</th><th>{t('rcsPlan.value')}</th><th>{t('rcsPlan.writeState')}</th><th>{t('rcsPlan.note')}</th></tr></thead>
          <tbody>{data.writes.map((w) => <tr key={w.id} data-write={w.state}><td>{formatDateTime(w.updatedAt)}</td><td>{w.station}</td><td className="mono">{w.signal}</td><td>{w.value}</td>
            <td><Pill tone={w.state === 'Sent' ? 'ok' : w.state === 'Failed' || w.state === 'Unknown' ? 'bad' : 'muted'}>{t(`rcsPlan.write_${w.state}` as MsgKey)}</Pill></td><td title={w.detail ?? undefined}>{describeReason(w.detail)}</td></tr>)}</tbody>
        </table>
      </div>
    </Panel>
  )
}

/** CR-093: one line of a process - run on the real RCS, physical PLC mode, fixed AMR. Nothing is saved until "Save" of the line. */
function ProcessRow({ code, title, published, saved, knownAmrs, onSaved, onAdvanced }: { code: string; title: string; published: boolean; saved: RcsPlan | undefined; knownAmrs: string[]; onSaved: () => void; onAdvanced: () => void }) {
  const t = useT()
  const [enabled, setEnabled] = useState(saved?.enabled ?? false)
  const [realPlc, setRealPlc] = useState<RealPlcMode>(saved?.plan.realPlc ?? 'Off')
  const [fixed, setFixed] = useState(!!saved?.plan.agvCode)
  const [agv, setAgv] = useState(saved?.plan.agvCode ?? '')
  const [busy, setBusy] = useState(false)
  const [done, setDone] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const dirty = enabled !== (saved?.enabled ?? false) || realPlc !== (saved?.plan.realPlc ?? 'Off') || (fixed ? agv.trim() : '') !== (saved?.plan.agvCode ?? '')
  const missing = fixed && !agv.trim()
  const changed = () => setDone(false)
  const save = async () => {
    setBusy(true); setDone(false); setError(null)
    // CR-093: a process without a plan takes the common configuration; a saved plan keeps everything the line does not show
    const base: RcsPlanDefinition = saved?.plan ?? { ...emptyPlan(), useCommon: true }
    try { await api.saveRcsPlan(code, enabled, { ...base, realPlc, agvCode: fixed ? agv.trim() : null }); setDone(true); onSaved() } catch (e) { setError(reason(e)) } finally { setBusy(false) }
  }
  return (
    <>
      <tr data-plan-row={code}>
        <td><strong>{title}</strong>{!published && <> <Pill tone="warn">{t('rcsPlan.notPublished')}</Pill></>}{saved && !saved.plan.useCommon && <span className="muted small"> · {t('rcsPlan.ownSettings')}</span>}</td>
        <td><input type="checkbox" data-field="enabled" aria-label={`${t('rcsPlan.colEnabled')} ${code}`} disabled={!published && !enabled} checked={enabled} onChange={(e) => { setEnabled(e.target.checked); changed() }} /></td>
        <td><select data-field="realPlc" aria-label={`${t('rcsPlan.colPlc')} ${code}`} value={realPlc} onChange={(e) => { setRealPlc(e.target.value as RealPlcMode); changed() }}>
          <option value="Off">{t('rcsPlan.plc_Off')}</option><option value="Shadow">{t('rcsPlan.plc_Shadow')}</option><option value="Live">{t('rcsPlan.plc_Live')}</option>
        </select></td>
        <td><input type="checkbox" data-field="fixedAmr" aria-label={`${t('rcsPlan.colFixed')} ${code}`} checked={fixed} onChange={(e) => { setFixed(e.target.checked); changed() }} /></td>
        <td><input data-field="agvCode" aria-label={`${t('rcsPlan.agvCode')} ${code}`} size={6} maxLength={5} autoComplete="off" disabled={!fixed} value={fixed ? agv : ''} onChange={(e) => { setAgv(e.target.value); changed() }} /></td>
        <td>
          <Button size="sm" variant="primary" data-save-row disabled={busy || !dirty || missing} onClick={() => void save()}>{t('rcsPlan.saveRow')}</Button>{' '}
          <Button size="sm" data-advanced-row onClick={onAdvanced}>{t('rcsPlan.advanced')}</Button>
          {done && !dirty && <span className="muted small" role="status"> {t('rcsPlan.saved')}</span>}
        </td>
      </tr>
      {(error || missing || (dirty && realPlc === 'Live') || (fixed && !!agv.trim() && !knownAmrs.includes(agv.trim()))) && <tr><td colSpan={6}>
        {error && <div className="notice notice-bad" role="alert">{error}</div>}
        {missing && <div className="notice notice-warn">{t('rcsPlan.agvCodeMissing')}</div>}
        {dirty && realPlc === 'Live' && <div className="notice notice-bad" role="alert">{t('rcsPlan.liveWarning')}</div>}
        {fixed && !!agv.trim() && !knownAmrs.includes(agv.trim()) && <div className="notice notice-warn" data-agv-unknown>{t('rcsPlan.agvCodeUnknown')}</div>}
      </td></tr>}
    </>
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
  const list: RcsPlan[] = plans.data ?? []
  // CR-087: a process is shown with its name and where it is requested, not by its code alone
  const options = [...(processes.data ?? [])].sort((a, b) => a.code.localeCompare(b.code))
  const title = (c: string) => {
    const p = (processes.data ?? []).find((x) => x.code === c)
    return p ? `${c} – ${processName(c, p.name)}${p.triggerLocationCodes?.length ? ` (${p.triggerLocationCodes.join(', ')})` : ''}` : c
  }
  const saved = list.find((p) => p.processCode === code)
  // CR-088: a new plan uses the common configuration
  const initial = saved ?? { enabled: false, plan: { ...emptyPlan(), useCommon: true } }
  const commonPlan = common.data?.plan
  return (
    <div className="rs-page">
      <PageTitle>{t('rcsPlan.title')}</PageTitle>
      <p className="muted">{t('rcsPlan.intro')}</p>
      <Attention />
      <PendingRequests />
      <Panel title={t('rcsPlan.common')}>
        <p className="muted small">{t('rcsPlan.commonHint')}</p>
        {!common.loading && <Editor key={common.data?.updatedAt ?? 'new'} code="*" initial={{ enabled: false, plan: commonPlan ? { ...commonPlan, pick: filled('pick', commonPlan.pick), drop: filled('drop', commonPlan.drop) } : emptyPlan() }} onSaved={common.reload} />}
        {!common.loading && !common.data && <div className="notice notice-warn">{t('rcsPlan.commonMissing')}</div>}
      </Panel>
      <Panel title={t('rcsPlan.process')}>
        <p className="muted small">{t('rcsPlan.tableHint')}</p>
        <div className="rs-scroll">
          <table className="rs-table" data-table="plan-processes">
            <thead><tr><th>{t('rcsPlan.process')}</th><th>{t('rcsPlan.colEnabled')}</th><th>{t('rcsPlan.colPlc')}</th><th>{t('rcsPlan.colFixed')}</th><th>{t('rcsPlan.agvCode')}</th><th /></tr></thead>
            <tbody>
              {!plans.loading && !processes.loading && options.map((p) => {
                const row = list.find((x) => x.processCode === p.code)
                return <ProcessRow key={`${p.code}:${row?.updatedAt ?? ''}`} code={p.code} title={title(p.code)} published={p.publishedVersion != null} saved={row} knownAmrs={knownAmrs} onSaved={plans.reload} onAdvanced={() => setCode(p.code)} />
              })}
            </tbody>
          </table>
        </div>
      </Panel>
      {code && !processes.loading && !plans.loading && <Panel title={`${t('rcsPlan.advanced')}: ${title(code)}`}>
        <div className="btn-row"><Button size="sm" data-close-advanced onClick={() => setCode('')}>{t('rcsPlan.close')}</Button></div>
        <Editor key={`${code}:${saved?.updatedAt ?? ''}`} code={code} initial={initial} onSaved={plans.reload} />
      </Panel>}
      <PlcLog />
    </div>
  )
}
