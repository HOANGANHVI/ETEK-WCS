import { Fragment, useCallback, useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import type { AmrLiveRun, SimHandshakeStation, SimMonitor, SimSignal, SimSignalEntry, SimStartResult, SimStation } from '../api/simTypes'
import { Async, Button, Pill } from '../components/ui'
import { useApi } from '../hooks/useApi'
import { hasMessage, useT, type MsgKey } from '../i18n'
import { formatDateTime } from '../i18n/format'
import { describeError } from '../i18n/vi'
import { describeReason } from '../i18n/reasons'
import { HANDSHAKE_SIGNALS, REGISTER_SIGNALS, canEvaluate, lastEntry, resultTone, waitingStations } from '../lib/plcHandshake'

/**
 * CR-040 / CR-077: the PLC is played one signal at a time. Every value sent is processed by WCS at once; where the handshake needs the PLC, the AMR and the order wait until the
 * right value is sent. WCS → PLC signals are shown only. Every state shown is read from the backend.
 */
export function PlcSimulationSignals({ active, real, onResult }: { active: boolean; real: boolean; onResult: (r: SimStartResult) => void }) {
  const t = useT()
  const stations = useApi(useCallback(() => api.simStations(), []), ['OrderChanged'])
  const monitor = useApi(useCallback(() => api.simMonitor(), []), ['OrderChanged'])
  const history = useApi(useCallback(() => api.simHistory(), []))
  const [id, setId] = useState('')
  const [ack, setAck] = useState(false)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string | null>(null)
  const [open, setOpen] = useState<number | null>(null)
  const amr = useApi(useCallback(() => api.amrLive(), []))
  const { reload } = monitor
  const reloadAmr = amr.reload
  useEffect(() => { const timer = setInterval(() => { reload(); reloadAmr() }, 1000); return () => clearInterval(timer) }, [reload, reloadAmr])
  const run = async (fn: () => Promise<unknown>) => {
    setBusy(true); setMessage(null)
    try { await fn() } catch (e) { setMessage(describeError(e)) } finally { setBusy(false); stations.reload(); monitor.reload(); history.reload() }
  }
  const m: SimMonitor = monitor.data ?? { stations: [], history: [] }
  const detailOf = (e: SimSignalEntry) => { const key = `linked.hs_${e.code}` as MsgKey; return hasMessage(key) ? t(key) : describeReason(e.detail) }

  return (
    <div className="card pad stack">
      <strong>{t('linked.simTitle')}</strong>
      <span className="muted">{t('linked.simIntro')}</span>
      {real && <div className="notice notice-warn" role="note">{t('linked.simRealBlocked')}</div>}
      <div className="notice notice-info" role="note">{t('linked.hsRules')}</div>
      {message && <div className="notice notice-info" role="status" data-response>{t('linked.simResponse')} {message}</div>}

      {waitingStations(m).length > 0 && (
        <div className="notice notice-warn" role="status" data-waiting>
          <strong>{t('linked.hsWaitingTitle')}</strong>
          <ul>
            {waitingStations(m).map((s) => (
              <li key={s.stationId}>
                <button type="button" className="link-button mono" onClick={() => setId(s.stationId)}>{s.stationId}</button>
                {' — '}{t('linked.hsWaiting', { operation: s.session!.operation, signal: s.session!.waitingSignal ?? '', value: String(s.session!.expected ?? ''), since: formatDateTime(s.session!.since) })}
                {s.session!.problem && <> · <span className="text-bad">{t('linked.hsFailed')}</span></>}
              </li>
            ))}
          </ul>
        </div>
      )}

      <Async state={stations} empty={{ title: t('linked.simNoStations') }} isEmpty={(s) => s.length === 0}>
        {(list: SimStation[]) => {
          const s = list.find((x) => x.stationId === id)
          const h = m.stations.find((x) => x.stationId === id)
          return (
            <>
              <select value={id} aria-label={t('linked.simStation')} onChange={(e) => { setId(e.target.value); setAck(false) }}>
                <option value="">{t('linked.simStation')}</option>
                {list.map((x) => {
                  const w = m.stations.find((y) => y.stationId === x.stationId)?.session
                  return <option key={x.stationId} value={x.stationId}>{x.stationId} · {x.locationCode} · {x.plcId}{w ? ` · ${t('linked.hsStationWaiting')}` : ''}{x.blocked ? ` · ${t('linked.simPlcOnline')}` : ''}</option>
                })}
              </select>
              {s && (
                <>
                  <div className={s.engine === 'Invalid' ? 'notice notice-bad' : 'muted'}>{t(`linked.engine_${s.engine ?? 'Unassigned'}` as never)}</div>
                  <div className="muted">{s.activeTransaction ? t('linked.simTx', { state: s.activeTransaction.state, step: s.activeTransaction.handshakeStep, request: s.activeTransaction.requestId ?? '—' }) : t('linked.simNoTx')}</div>
                  <StationState h={h} run={amr.data?.runs.find((r) => r.orderId === h?.order?.orderId) ?? null} />
                  <strong>{t('linked.hsInputs')}</strong>
                  <div className="table-wrap">
                    <table className="grid" data-table="inputs">
                      <thead><tr><th>{t('linked.simSignal')}</th><th>{t('linked.simAddress')}</th><th>{t('linked.hsType')}</th><th>{t('linked.simValue')}</th><th>{t('linked.hsSend')}</th><th>{t('linked.hsProcessing')}</th><th>{t('linked.simDescription')}</th></tr></thead>
                      <tbody>
                        {s.signals.map((x) => (
                          <SignalRow key={`${s.stationId}:${x.signal}`} signal={x} last={lastEntry(m, s.stationId, x.signal)} detailOf={detailOf} disabled={!active || busy || !!s.blocked}
                            onSet={(v) => void run(async () => {
                              const after = await api.simSetSignal(s.stationId, x.signal, v)
                              const r = after.received
                              setMessage(r ? `${x.signal} = ${r.value}: ${t(`linked.hsResult_${r.result}` as MsgKey)} – ${detailOf(r)}` : t('linked.simStored', { signal: x.signal }))
                            })} />
                        ))}
                      </tbody>
                    </table>
                  </div>
                  <strong>{t('linked.hsOutputs')}</strong>
                  <div className="table-wrap">
                    <table className="grid" data-table="outputs">
                      <thead><tr><th>{t('linked.simSignal')}</th><th>{t('linked.simAddress')}</th><th>{t('linked.hsType')}</th><th>{t('linked.simValue')}</th><th>{t('linked.simDescription')}</th></tr></thead>
                      <tbody>
                        {(s.outputs ?? []).map((x) => (
                          <tr key={x.signal} data-output={x.signal}>
                            <td><strong className="mono">{x.signal}</strong></td>
                            <td className="mono">{x.address ?? <span className="muted">{REGISTER_SIGNALS.includes(x.signal) ? t('linked.hsShared') : 'NEEDS_CONFIGURATION'}</span>}</td>
                            <td>{x.dataType}</td>
                            <td className="mono">
                              <span data-value>{x.signal === HANDSHAKE_SIGNALS.requestTransfer ? h?.requestTransfer ?? 0 : x.signal === HANDSHAKE_SIGNALS.transferCompleted ? h?.transferCompleted ?? 0 : <span className="muted">{t('linked.hsNotDefined')}</span>}</span>
                              {REGISTER_SIGNALS.includes(x.signal) && <div className="muted small">{t('linked.hsRegister', { value: String(h?.register ?? 0) })}</div>}
                            </td>
                            <td className="muted small">{x.description}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                  {canEvaluate(s) && <label><input type="checkbox" checked={ack} onChange={(e) => setAck(e.target.checked)} /> {t('linked.simAck')}</label>}
                  <div className="btn-row">
                    {canEvaluate(s) && <Button variant="primary" disabled={!active || real || busy || !ack || !!s.blocked} onClick={() => void run(async () => { const r = await api.simEvaluate(s.stationId, ack); onResult(r); setMessage(`${r.outcome} / ${r.code} – ${r.message}`) })}>{t('linked.simEvaluate')}</Button>}
                    <Button disabled={!active || busy || !!s.blocked} onClick={() => void run(async () => { await api.simReset(s.stationId); setMessage(t('linked.simResetDone')) })}>{t('linked.simReset')}</Button>
                  </div>
                </>
              )}
            </>
          )
        }}
      </Async>

      <strong>{t('linked.hsHistory')}</strong>
      {m.history.length === 0 ? <p className="muted">{t('linked.hsNoHistory')}</p> : (
        <div className="table-wrap capped">
          <table className="grid clickable" data-table="history">
            <thead><tr><th>{t('linked.colCreated')}</th><th>{t('linked.simStation')}</th><th>{t('linked.simSignal')}</th><th>{t('linked.simValue')}</th><th>{t('linked.hsDirection')}</th><th>{t('linked.cmdResult')}</th></tr></thead>
            <tbody>
              {m.history.map((e) => (
                <Fragment key={e.id}>
                  <tr onClick={() => setOpen(open === e.id ? null : e.id)} data-result={e.result}>
                    <td className="nowrap">{formatDateTime(e.at)}</td>
                    <td className="mono">{e.station}</td>
                    <td className="mono">{e.signal}</td>
                    <td className="mono">{e.value}</td>
                    <td className="nowrap">{t(e.direction === 'PlcToWcs' ? 'linked.hsFromPlc' : 'linked.hsToPlc')}</td>
                    <td><Pill tone={resultTone(e.result)}>{t(`linked.hsResult_${e.result}` as MsgKey)}</Pill></td>
                  </tr>
                  {open === e.id && (
                    <tr data-detail={e.id}><td colSpan={6}>
                      <div>{detailOf(e)}</div>
                      <div className="muted small mono">{e.code}{e.expected ? ` · ${t('linked.hsExpected', { value: e.expected })}` : ''}{e.step ? ` · ${e.step}` : ''}{e.requestId ? ` · Request_ID (${t('linked.hsInternal')}) ${e.requestId}` : ''}</div>
                      <div className="muted small" title={e.detail ?? undefined}>{describeReason(e.detail)}</div>
                      {e.orderId && <Link to={`/routing?order=${e.orderId}`}>{t('linked.hsOpenOrder')}</Link>}
                    </td></tr>
                  )}
                </Fragment>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <strong>{t('linked.simHistory')}</strong>
      <Async state={history} empty={{ title: t('linked.simNoHistory') }} isEmpty={(x) => x.length === 0}>
        {(rows) => (
          <div className="table-wrap capped">
            <table className="grid">
              <thead><tr><th>{t('linked.colCreated')}</th><th>{t('linked.simWho')}</th><th>{t('linked.simAction')}</th><th>{t('linked.simSignal')}</th><th>{t('linked.cmdResult')}</th></tr></thead>
              <tbody>
                {rows.map((x) => (
                  <tr key={x.id}>
                    <td className="nowrap">{formatDateTime(x.occurredAt)}</td>
                    <td>{x.actor ?? '—'}</td>
                    <td className="mono">{x.action}</td>
                    <td className="mono">{x.targetId ?? '—'}</td>
                    <td>{x.result}{x.afterJson ? <div className="muted small mono">{x.afterJson}</div> : null}{x.detail ? <div className="muted small" title={x.detail}>{describeReason(x.detail)}</div> : null}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Async>
    </div>
  )
}

/** The order of the station, the step it is in and what WCS waits for. */
function StationState({ h, run }: { h: SimHandshakeStation | undefined; run: AmrLiveRun | null }) {
  const t = useT()
  if (!h || (!h.session && !h.order)) return <p className="muted" data-station-state="idle">{t('linked.hsIdle')}</p>
  const o = h.order; const s = h.session
  return (
    <dl className="kv2" data-station-state={s?.stage ?? 'order'}>
      <dt>{t('linked.hsStep')}</dt><dd>{s ? <><strong>{s.operation}</strong> · {t(`linked.hsStage_${s.stage}` as MsgKey)}</> : '—'}</dd>
      <dt>{t('linked.hsWaitFor')}</dt><dd>{s?.waitingSignal ? <><span className="mono">{s.waitingSignal} = {s.expected}</span> · {t('linked.hsSince', { since: formatDateTime(s.since) })}</> : '—'}{s?.problem ? <div className="text-bad">{t('linked.hsFailed')}</div> : null}</dd>
      <dt>{t('linked.hsOrder')}</dt><dd>{o ? <><Link to={`/routing?order=${o.orderId}`}>{o.processCode}</Link> · {o.state}{o.stateReason ? ` · ${describeReason(o.stateReason)}` : ''}</> : '—'}</dd>
      <dt>Request_ID ({t('linked.hsInternal')})</dt><dd className="mono">{o?.requestId ?? '—'}</dd>
      <dt>AMR</dt><dd><span className="mono">{run?.robotCode ?? o?.robotCode ?? '—'}</span>{run ? ` · ${t(`agv.simAction_${run.action}` as MsgKey)}` : ''}</dd>
      <dt>{t('linked.hsRack')}</dt><dd><span className="mono">{o?.rackCode ?? '—'}</span>{o?.rackOnAmr ? ` · ${t('routing.rackOnAmr')}` : ''}{o ? ` · ${o.source ?? '—'} → ${o.destination ?? '…'}` : ''}</dd>
    </dl>
  )
}

function SignalRow({ signal, last, detailOf, disabled, onSet }: { signal: SimSignal; last: SimSignalEntry | undefined; detailOf: (e: SimSignalEntry) => string; disabled: boolean; onSet: (value: string) => void }) {
  const t = useT()
  const [draft, setDraft] = useState('')
  const quick = HANDSHAKE_SIGNALS.values(signal.signal)
  return (
    <tr data-signal={signal.signal}>
      <td><strong className="mono">{signal.signal}</strong>{!quick && !signal.readByIntake && <div className="muted small">{t('linked.simNotRead')}</div>}</td>
      <td className="mono">{signal.address ?? <span className="muted">NEEDS_CONFIGURATION</span>}</td>
      <td>{signal.dataType}</td>
      <td className="mono" data-value>{signal.dataType === 'Bool' ? (signal.value === 'true' ? 'ON' : signal.value === 'false' ? 'OFF' : '—') : signal.value ?? '—'}</td>
      <td className="nowrap">
        {signal.dataType === 'Bool'
          ? <><Button size="sm" disabled={disabled} onClick={() => onSet('true')}>ON</Button> <Button size="sm" disabled={disabled} onClick={() => onSet('false')}>OFF</Button></>
          : <>
              {quick?.map((v) => <Button key={v} size="sm" disabled={disabled} title={t(`linked.hsValue_${signal.signal}_${v}` as MsgKey)} onClick={() => onSet(String(v))}>{v}</Button>)}
              <input className="hs-input" value={draft} disabled={disabled} aria-label={signal.signal} onChange={(e) => setDraft(e.target.value)} />
              <Button size="sm" disabled={disabled || draft.trim() === ''} onClick={() => onSet(draft)}>{t('linked.simSet')}</Button>
              {quick && <div className="muted small">{quick.map((v) => `${v} = ${t(`linked.hsValue_${signal.signal}_${v}` as MsgKey)}`).join(' · ')}</div>}
            </>}
      </td>
      <td>{last ? <><Pill tone={resultTone(last.result)}>{t(`linked.hsResult_${last.result}` as MsgKey)}</Pill><div className="muted small">{detailOf(last)}</div></> : <span className="muted">—</span>}</td>
      <td className="muted small">{signal.description}</td>
    </tr>
  )
}
