import { useCallback, useEffect, useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { api } from '../api/client'
import type { Trip, TripStep, TripTemplate, TripTemplateInput } from '../api/rcsTripTypes'
import { Button, Panel, Pill } from '../components/ui'
import { HubTabsHere } from '../components/hubContext'
import { useApi } from '../hooks/useApi'
import { useT, type MsgKey } from '../i18n'
import { formatDateTime } from '../i18n/format'
import { describeError } from '../i18n/vi'
import '../styles/runtimeSettings.css'

/** One action at a time; the error of the server is shown where the action was asked. */
function useAction() {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const run = async (action: () => Promise<unknown>) => {
    setBusy(true); setError(null)
    try { await action() } catch (e) { setError(describeError(e)) } finally { setBusy(false) }
  }
  return { busy, error, run }
}

function ErrorNote({ text }: { text: string | null }) {
  return text ? <div className="notice notice-bad" role="alert">{text}</div> : null
}

interface StepForm { label: string; taskSeq: string; waitPosition: string; checks: string }
interface Form { name: string; taskTyp: string; agvCode: string; path: { positionCode: string; type: string }[]; steps: StepForm[] }
const blankStep = (): StepForm => ({ label: '', taskSeq: '', waitPosition: '', checks: '' })
const blank = (): Form => ({ name: '', taskTyp: '', agvCode: '', path: [{ positionCode: '', type: '00' }, { positionCode: '', type: '00' }], steps: [blankStep()] })
const toForm = (t: TripTemplate): Form => ({ name: t.name, taskTyp: t.taskTyp, agvCode: t.agvCode ?? '', path: t.path.map((p) => ({ ...p })), steps: t.steps.map((s) => ({ label: s.label, taskSeq: s.taskSeq, waitPosition: s.waitPosition ?? '', checks: s.checks.join('\n') })) })
const toInput = (f: Form): TripTemplateInput => ({
  name: f.name, taskTyp: f.taskTyp, agvCode: f.agvCode.trim() || null, path: f.path,
  steps: f.steps.map((s) => ({ label: s.label, taskSeq: s.taskSeq, waitPosition: s.waitPosition.trim() || null, checks: s.checks.split('\n').map((c) => c.trim()).filter(Boolean) })),
})

function TemplateEditor({ initial, onSaved, onClose }: { initial: Form; onSaved: () => void; onClose: () => void }) {
  const t = useT()
  const [f, setF] = useState(initial)
  const { busy, error, run } = useAction()
  const point = (i: number, patch: Partial<Form['path'][number]>) => setF({ ...f, path: f.path.map((p, n) => (n === i ? { ...p, ...patch } : p)) })
  const step = (i: number, patch: Partial<StepForm>) => setF({ ...f, steps: f.steps.map((s, n) => (n === i ? { ...s, ...patch } : s)) })
  const text = (label: MsgKey, value: string, onChange: (v: string) => void) => <label className="field"><span className="field-label">{t(label)}</span><input value={value} autoComplete="off" onChange={(e) => onChange(e.target.value)} /></label>
  return (
    <div className="trip-editor">
      <div className="rs-grid">
        {text('trip.name', f.name, (name) => setF({ ...f, name }))}
        {text('trip.taskTyp', f.taskTyp, (taskTyp) => setF({ ...f, taskTyp }))}
        {text('trip.agvCode', f.agvCode, (agvCode) => setF({ ...f, agvCode }))}
      </div>
      <h3>{t('trip.path')}</h3>
      {f.path.map((p, i) => (
        <div className="rs-save" key={i} data-point={i}>
          {text('trip.positionCode', p.positionCode, (positionCode) => point(i, { positionCode }))}
          {text('trip.type', p.type, (type) => point(i, { type }))}
          <Button size="sm" disabled={f.path.length <= 2} onClick={() => setF({ ...f, path: f.path.filter((_, n) => n !== i) })}>{t('trip.remove')}</Button>
        </div>
      ))}
      <div className="btn-row"><Button onClick={() => setF({ ...f, path: [...f.path, { positionCode: '', type: '00' }] })}>{t('trip.addPoint')}</Button></div>
      <h3>{t('trip.steps')}</h3>
      {f.steps.map((s, i) => (
        <fieldset key={i} data-step-form={i}>
          <legend>{i + 1}</legend>
          <div className="rs-grid">
            {text('trip.stepLabel', s.label, (label) => step(i, { label }))}
            {text('trip.taskSeq', s.taskSeq, (taskSeq) => step(i, { taskSeq }))}
            {text('trip.waitPosition', s.waitPosition, (waitPosition) => step(i, { waitPosition }))}
          </div>
          <label className="field"><span className="field-label">{t('trip.checks')}</span><textarea rows={3} value={s.checks} onChange={(e) => step(i, { checks: e.target.value })} /></label>
          <Button size="sm" disabled={f.steps.length <= 1} onClick={() => setF({ ...f, steps: f.steps.filter((_, n) => n !== i) })}>{t('trip.remove')}</Button>
        </fieldset>
      ))}
      <div className="btn-row"><Button onClick={() => setF({ ...f, steps: [...f.steps, blankStep()] })}>{t('trip.addStep')}</Button></div>
      <div className="btn-row">
        <Button variant="primary" disabled={busy} onClick={() => void run(async () => { await api.saveTripTemplate(toInput(f)); onSaved() })}>{t('trip.saveTemplate')}</Button>
        <Button disabled={busy} onClick={onClose}>{t('common.close')}</Button>
      </div>
      <ErrorNote text={error} />
    </div>
  )
}

function StepCard({ trip, step, onTrip }: { trip: Trip; step: TripStep; onTrip: (x: Trip) => void }) {
  const t = useT()
  const [ticked, setTicked] = useState<number[]>([])
  const [noCallback, setNoCallback] = useState(false)
  const [reason, setReason] = useState('')
  const { busy, error, run } = useAction()
  const next = trip.nextStepId === step.id
  const held = (step.state === 'Rejected' || step.state === 'Unknown') && trip.state !== 'Closed'
  const done = step.state === 'Accepted' || step.state === 'Confirmed'
  const ready = ticked.length === step.checks.length && (step.callbackAtPosition || noCallback)
  return (
    <Panel title={t('trip.step', { order: step.order, label: step.label })}>
      <div data-step={step.order} data-state={step.state}>
        <p><Pill tone={done ? 'ok' : held ? 'bad' : next ? 'warn' : 'muted'}>{t(`trip.stepState_${step.state}` as MsgKey)}</Pill> <span className="muted small">{t('trip.stepInfo', { seq: step.taskSeq, position: step.waitPosition ?? '—', reqCode: step.reqCode })}</span></p>
        {step.approvedBy && <p className="small">{t('trip.approvedBy', { by: step.approvedBy, at: formatDateTime(step.approvedAt) })}{!step.callbackSeenAtApproval && <> · <strong>{t('trip.approvedWithoutCallback')}</strong></>}</p>}
        {step.responseMessage && <p className="small">{t('trip.lastMessage')}: {step.responseCode} {step.responseMessage}</p>}
        {step.resolvedBy && <p className="small">{t('trip.resolvedBy', { by: step.resolvedBy, note: step.resolutionNote ?? '' })}</p>}
        {step.state === 'Accepted' && <p className="muted small">{t('trip.acceptedNote')}</p>}
        {next && (
          <>
            <p className={step.callbackAtPosition ? 'notice notice-ok' : 'notice notice-warn'} data-callback={step.callbackAtPosition ? 'yes' : 'no'}>{t(step.callbackAtPosition ? 'trip.callbackYes' : 'trip.callbackNo')}</p>
            {step.checks.map((c, i) => <label className="inline-check" key={i}><input type="checkbox" data-check={i} checked={ticked.includes(i)} onChange={(e) => setTicked(e.target.checked ? [...ticked, i] : ticked.filter((x) => x !== i))} /> {c}</label>)}
            {!step.callbackAtPosition && <label className="inline-check"><input type="checkbox" data-no-callback checked={noCallback} onChange={(e) => setNoCallback(e.target.checked)} /> <strong>{t('trip.acceptNoCallback')}</strong></label>}
            <div className="btn-row">
              <Button variant="danger" disabled={busy || !ready} onClick={() => {
                if (!window.confirm(t('trip.approveConfirm', { seq: step.taskSeq }))) return
                void run(async () => onTrip(await api.approveTripStep(trip.id, step.id, ticked, !step.callbackAtPosition && noCallback)))
              }}>{t('trip.approve')}</Button>
            </div>
          </>
        )}
        {held && (
          <div className="rs-save">
            <label className="field"><span className="field-label">{t('trip.reason')}</span><input value={reason} maxLength={500} onChange={(e) => setReason(e.target.value)} /></label>
            <Button variant="danger" disabled={busy || !reason.trim() || trip.state !== 'Running'} onClick={() => void run(async () => onTrip(await api.resendTripStep(trip.id, step.id, reason.trim())))}>{t('trip.resendStep')}</Button>
            <Button disabled={busy || !reason.trim()} onClick={() => void run(async () => onTrip(await api.confirmTripStep(trip.id, step.id, reason.trim())))}>{t('trip.confirmStep')}</Button>
          </div>
        )}
        <ErrorNote text={error} />
      </div>
    </Panel>
  )
}

function TripDetail({ id, onChanged }: { id: string; onChanged: () => void }) {
  const t = useT()
  const [trip, setTrip] = useState<Trip | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [reason, setReason] = useState('')
  const [taskId, setTaskId] = useState('')
  const [note, setNote] = useState('')
  const { busy, error, run } = useAction()
  const load = useCallback(() => api.trip(id).then((x) => { setTrip(x); setLoadError(null) }).catch((e) => setLoadError(describeError(e))), [id])
  const open = !!trip && trip.state !== 'Closed'
  useEffect(() => { void load() }, [load])
  useEffect(() => {   // callbacks arrive by themselves: an open trip is read again every two seconds (reading sends nothing)
    if (!open) return
    const timer = window.setInterval(() => void load(), 2000)
    return () => window.clearInterval(timer)
  }, [open, load])
  if (!trip) return loadError ? <ErrorNote text={loadError} /> : null
  const set = (x: Trip) => { setTrip(x); onChanged() }
  const createHeld = trip.state === 'CreateUnknown' || trip.state === 'CreateRejected'
  return (
    <div data-trip={trip.state}>
      <Panel title={t('trip.trip', { name: trip.templateName })}>
        <p><Pill tone={trip.state === 'Running' ? 'warn' : trip.state === 'Closed' ? (trip.result === 'Passed' ? 'ok' : 'bad') : 'bad'}>{t(`trip.state_${trip.state}` as MsgKey)}</Pill>{trip.result && <> {t(`trip.result_${trip.result}` as MsgKey)}</>}</p>
        <p className="small">{t('trip.createdBy', { by: trip.createdBy, at: formatDateTime(trip.createdAt), reason: trip.reason })}</p>
        <p className="small"><strong>{trip.taskTyp}</strong> · {trip.path.map((p) => `${p.positionCode} (${p.type})`).join(' → ')}{trip.agvCode ? ` · AMR ${trip.agvCode}` : ''}</p>
        <p>{t('trip.taskId')}: <code className="mono" data-task-id>{trip.rcsTaskId ?? '—'}</code></p>
        {trip.lastRcsStatus && <p className="small">{t('trip.rcsStatus')}: <strong data-rcs-status>{trip.lastRcsStatus}</strong> · {formatDateTime(trip.statusCheckedAt)}</p>}
        {trip.lastMessage && <p className="small">{t('trip.lastMessage')}: {trip.lastMessage}</p>}
        {trip.state === 'Closed' && <p>{t('trip.closed', { by: trip.closedBy ?? '', note: trip.closeNote ?? '' })}</p>}
        {createHeld && (
          <div className="rs-save">
            <label className="field"><span className="field-label">{t('trip.reason')}</span><input value={reason} maxLength={500} onChange={(e) => setReason(e.target.value)} /></label>
            <Button variant="danger" disabled={busy || !reason.trim()} onClick={() => void run(async () => set(await api.resendTripCreate(trip.id, reason.trim())))}>{t('trip.resendCreate')}</Button>
            {trip.state === 'CreateUnknown' && <>
              <label className="field"><span className="field-label">{t('trip.enterTaskId')}</span><input value={taskId} maxLength={64} onChange={(e) => setTaskId(e.target.value)} /></label>
              <Button disabled={busy || !reason.trim() || !taskId.trim()} onClick={() => void run(async () => set(await api.setTripTaskId(trip.id, taskId.trim(), reason.trim())))}>{t('trip.useTaskId')}</Button>
            </>}
          </div>
        )}
        {trip.rcsTaskId && <div className="btn-row"><Button disabled={busy} onClick={() => void run(async () => set(await api.tripStatus(trip.id)))}>{t('trip.checkStatus')}</Button></div>}
      </Panel>

      {trip.steps.map((s) => <StepCard key={s.id} trip={trip} step={s} onTrip={set} />)}

      {open && (
        <Panel title={t('trip.close')}>
          {trip.rcsTaskId && (
            <div className="rs-save">
              <label className="field"><span className="field-label">{t('trip.reason')}</span><input value={reason} maxLength={500} data-cancel-reason onChange={(e) => setReason(e.target.value)} /></label>
              <Button variant="danger" disabled={busy || !reason.trim()} onClick={() => { if (window.confirm(t('trip.cancelConfirm'))) void run(async () => set(await api.cancelTripTask(trip.id, reason.trim()))) }}>{t('trip.cancelTask')}</Button>
              <span className="muted small">{t('trip.cancelHint')}</span>
            </div>
          )}
          <div className="rs-save">
            <label className="field"><span className="field-label">{t('trip.closeNote')}</span><input value={note} maxLength={500} data-close-note onChange={(e) => setNote(e.target.value)} /></label>
            <Button variant="primary" disabled={busy || !note.trim() || trip.steps.some((s) => s.state !== 'Accepted' && s.state !== 'Confirmed')} onClick={() => void run(async () => set(await api.closeTrip(trip.id, true, note.trim())))}>{t('trip.closePassed')}</Button>
            <Button disabled={busy || !note.trim()} onClick={() => void run(async () => set(await api.closeTrip(trip.id, false, note.trim())))}>{t('trip.closeFailed')}</Button>
          </div>
        </Panel>
      )}
      <ErrorNote text={error ?? loadError} />

      <Panel title={t('trip.callbacks')}>
        {trip.callbacks.length === 0 ? <p className="muted small">{t('trip.noCallbacks')}</p> : (
          <div className="rs-scroll">
            <table className="rs-table" data-table="callbacks">
              <thead><tr><th>{t('trip.time')}</th><th>{t('trip.method')}</th><th>{t('trip.position')}</th><th>{t('trip.robot')}</th><th>reqCode</th><th>{t('trip.detail')}</th></tr></thead>
              <tbody>{trip.callbacks.map((c, i) => <tr key={i}><td>{formatDateTime(c.at)}</td><td><strong>{c.method}</strong>{c.repeats > 0 && ` ×${c.repeats + 1}`}</td><td>{c.position}</td><td>{c.robotCode}</td><td className="mono">{c.reqCode}</td><td><details><summary>JSON</summary><pre className="mono small">{c.body}</pre></details></td></tr>)}</tbody>
            </table>
          </div>
        )}
      </Panel>
      <Panel title={t('trip.exchanges')}>
        <div className="rs-scroll">
          <table className="rs-table" data-table="exchanges">
            <thead><tr><th>{t('trip.time')}</th><th>API</th><th>reqCode</th><th>{t('trip.result')}</th><th>{t('trip.detail')}</th></tr></thead>
            <tbody>{trip.exchanges.map((x, i) => <tr key={i}><td>{formatDateTime(x.at)}</td><td>{x.api}</td><td className="mono">{x.reqCode}</td><td>{x.outcome} {x.rcsCode} {x.rcsMessage}</td><td><details><summary>JSON</summary><pre className="mono small">{x.request}{'\n\n'}{x.response}</pre></details></td></tr>)}</tbody>
          </table>
        </div>
      </Panel>
    </div>
  )
}

/** CR-082: one file with everything needed to analyse a test elsewhere. */
function LogExport() {
  const t = useT()
  const [hours, setHours] = useState(24)
  const [file, setFile] = useState<string | null>(null)
  const { busy, error, run } = useAction()
  return (
    <Panel title={t('trip.logTitle')}>
      <p className="small">{t('trip.logHint')}</p>
      <div className="rs-save">
        <label className="field"><span className="field-label">{t('trip.logHours')}</span>
          <select value={hours} data-field="log-hours" onChange={(e) => setHours(Number(e.target.value))}>{[1, 4, 24, 72, 168].map((h) => <option key={h} value={h}>{h}</option>)}</select>
        </label>
        <Button variant="primary" disabled={busy} data-export-log onClick={() => void run(async () => setFile(await api.downloadTripLog(hours)))}>{t('trip.logButton')}</Button>
        {file && <span className="notice notice-ok" role="status">{t('trip.logSaved', { file })}</span>}
      </div>
      <ErrorNote text={error} />
    </Panel>
  )
}

/** CR-082 (Admin): create a task on the real RCS and approve each continueTask by hand. */
export function RcsTripPage() {
  const t = useT()
  const [params, setParams] = useSearchParams()
  const templates = useApi(useCallback(() => api.tripTemplates(), []))
  const trips = useApi(useCallback(() => api.trips(), []))
  const [editing, setEditing] = useState<Form | null>(null)
  const [templateId, setTemplateId] = useState('')
  const [reason, setReason] = useState('')
  const [confirmed, setConfirmed] = useState(false)
  const { busy, error, run } = useAction()
  const list = templates.data ?? []
  const openTrip = (trips.data ?? []).find((x) => x.state !== 'Closed')
  const selected = params.get('trip') ?? openTrip?.id ?? null
  const chosen = list.find((x) => x.id === templateId) ?? list[0]
  return (
    <div className="rs-page">
      <h1>{t('trip.title')}</h1>
      <HubTabsHere />
      <div className="notice notice-warn" role="note">{t('trip.intro')} <strong>{t('trip.safety')}</strong></div>

      <LogExport />

      <Panel title={t('trip.start')}>
        {openTrip ? <p className="muted">{t('trip.openExists')}</p> : !chosen ? <p className="muted">{t('trip.noTemplate')}</p> : (
          <>
            <label className="field"><span className="field-label">{t('trip.startTemplate')}</span>
              <select value={chosen.id} data-field="template" onChange={(e) => { setTemplateId(e.target.value); setConfirmed(false) }}>{list.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}</select>
            </label>
            <p className="small"><strong>{chosen.taskTyp}</strong> · {chosen.path.map((p) => `${p.positionCode} (${p.type})`).join(' → ')} · taskSeq {chosen.steps.map((s) => s.taskSeq).join(', ')}</p>
            <label className="field"><span className="field-label">{t('trip.startReason')}</span><input value={reason} maxLength={500} data-field="start-reason" onChange={(e) => setReason(e.target.value)} /></label>
            <label className="inline-check"><input type="checkbox" data-field="start-confirm" checked={confirmed} onChange={(e) => setConfirmed(e.target.checked)} /> <strong>{t('trip.startConfirm')}</strong></label>
            <div className="btn-row">
              <Button variant="danger" disabled={busy || !confirmed || !reason.trim()} onClick={() => void run(async () => {
                const trip = await api.startTrip(chosen.id, true, reason.trim())
                setReason(''); setConfirmed(false); setParams({ trip: trip.id }); trips.reload()
              })}>{t('trip.startButton')}</Button>
            </div>
          </>
        )}
        <ErrorNote text={error} />
      </Panel>

      {selected && <TripDetail key={selected} id={selected} onChanged={trips.reload} />}

      <Panel title={t('trip.templates')}>
        {editing ? <TemplateEditor initial={editing} onSaved={() => { setEditing(null); templates.reload() }} onClose={() => setEditing(null)} /> : (
          <>
            <ul>
              {list.map((x) => (
                <li key={x.id}><strong>{x.name}</strong> · {x.taskTyp} · {x.path.map((p) => p.positionCode).join(' → ')}{' '}
                  <Button size="sm" onClick={() => setEditing(toForm(x))}>{t('trip.edit')}</Button>{' '}
                  <Button size="sm" variant="danger" disabled={busy} onClick={() => { if (window.confirm(t('trip.deleteConfirm', { name: x.name }))) void run(async () => { await api.deleteTripTemplate(x.id); templates.reload() }) }}>{t('trip.deleteTemplate')}</Button>
                </li>
              ))}
            </ul>
            <div className="btn-row"><Button onClick={() => setEditing(blank())}>{t('trip.newTemplate')}</Button></div>
          </>
        )}
        <ErrorNote text={templates.error ? describeError(templates.error) : null} />
      </Panel>

      <Panel title={t('trip.history')}>
        {(trips.data ?? []).length === 0 ? <p className="muted small">{t('trip.none')}</p> : (
          <ul>
            {(trips.data ?? []).map((x) => (
              <li key={x.id}>{formatDateTime(x.createdAt)} · <strong>{x.templateName}</strong> · {t(`trip.state_${x.state}` as MsgKey)}{x.result && ` · ${t(`trip.result_${x.result}` as MsgKey)}`} · <span className="mono">{x.rcsTaskId ?? '—'}</span>{' '}
                <Button size="sm" onClick={() => setParams({ trip: x.id })}>{t('trip.open')}</Button></li>
            ))}
          </ul>
        )}
      </Panel>
    </div>
  )
}
