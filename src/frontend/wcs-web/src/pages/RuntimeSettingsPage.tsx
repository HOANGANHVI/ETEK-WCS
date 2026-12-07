import { useCallback, useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import type { DispatchModeName, PlcModeName, ProcessMapping, RealRcsSettings, RuntimeSettingsView, SettingsGroup } from '../api/runtimeSettingsTypes'
import { Async, Button, Panel, PageTitle, InfoTip } from '../components/ui'
import { useApi } from '../hooks/useApi'
import { useT } from '../i18n'
import { formatDateTime } from '../i18n/format'
import { describeError } from '../i18n/vi'
import { describeReason } from '../i18n/reasons'
import '../styles/runtimeSettings.css'

const TYPES = Array.from({ length: 14 }, (_, i) => String(i).padStart(2, '0'))
const LEG_PATHS = ['Source,Destination', 'Source', 'Destination', 'Destination,Source']
const emptyMapping = (path: string): ProcessMapping => ({ taskTyp: '', positionPath: path.split(','), podDir: '', podTyp: '', priority: '', taskMode: '' })

/** One save: the reason, the button and the outcome. Nothing is sent without a reason. */
function SaveBar({ onSave, disabled }: { onSave: (reason: string) => Promise<unknown>; disabled?: boolean }) {
  const t = useT()
  const [reason, setReason] = useState('')
  const [busy, setBusy] = useState(false)
  const [done, setDone] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const save = async () => {
    setBusy(true); setDone(false); setError(null)
    try { await onSave(reason.trim()); setDone(true); setReason('') } catch (e) { setError(describeError(e)) } finally { setBusy(false) }
  }
  return (
    <div className="rs-save">
      <label className="field"><span className="field-label">{t('runtime.reason')}</span><input type="text" value={reason} maxLength={500} onChange={(e) => setReason(e.target.value)} /></label>
      <Button variant="primary" disabled={busy || disabled || !reason.trim()} onClick={() => void save()}>{t('runtime.save')}</Button>
      {done && <span className="notice notice-ok" role="status">{t('runtime.saved')}</span>}
      {error && <div className="notice notice-bad" role="alert">{error}</div>}
    </div>
  )
}

function Origin({ group }: { group: SettingsGroup<unknown> }) {
  const t = useT()
  return <p className="muted small">{group.saved && group.updatedAt ? t('runtime.savedBy', { at: formatDateTime(group.updatedAt), by: group.updatedBy ?? '' }) : t('runtime.fromDeployment')}</p>
}

function Text({ label, value, onChange, type = 'text', placeholder }: { label: string; value: string; onChange: (v: string) => void; type?: string; placeholder?: string }) {
  return <label className="field"><span className="field-label">{label}</span><input type={type} value={value} placeholder={placeholder} autoComplete="off" onChange={(e) => onChange(e.target.value)} /></label>
}

function MappingFields({ value, paths, onChange }: { value: ProcessMapping; paths: string[]; onChange: (m: ProcessMapping) => void }) {
  const t = useT()
  const path = value.positionPath.join(',')
  const input = (key: 'taskTyp' | 'podDir' | 'podTyp' | 'priority' | 'taskMode', width: number) =>
    <td><input aria-label={t(`runtime.${key}`)} size={width} value={value[key] ?? ''} onChange={(e) => onChange({ ...value, [key]: e.target.value })} /></td>
  return (
    <>
      {input('taskTyp', 8)}
      <td><select aria-label={t('runtime.path')} value={path} onChange={(e) => onChange({ ...value, positionPath: e.target.value.split(',') })}>{(paths.includes(path) ? paths : [path, ...paths]).map((p) => <option key={p} value={p}>{p}</option>)}</select></td>
      {input('podDir', 4)}{input('podTyp', 4)}{input('priority', 4)}{input('taskMode', 3)}
    </>
  )
}

function MappingHead({ first }: { first?: ReactNode }) {
  const t = useT()
  return <thead><tr>{first}<th>{t('runtime.taskTyp')}</th><th>{t('runtime.path')}</th><th>{t('runtime.podDir')}</th><th>{t('runtime.podTyp')}</th><th>{t('runtime.priority')}</th><th>{t('runtime.taskMode')}</th></tr></thead>
}

interface Row { code: string; positionCode: string; type: string }

function RcsSection({ view, locationCodes, onSaved }: { view: RuntimeSettingsView; locationCodes: string[]; onSaved: () => void }) {
  const t = useT()
  const v = view.realRcs.values
  const [general, setGeneral] = useState({ servicePath: v.servicePath, clientCode: v.clientCode, cancelMode: v.cancelMode, port: String(v.port), timeoutSeconds: String(v.timeoutSeconds), statusCheckSeconds: String(v.statusCheckSeconds) })
  const [rows, setRows] = useState<Row[]>(() => Object.entries(v.locations).map(([code, m]) => ({ code, positionCode: m.positionCode, type: m.type })).sort((a, b) => a.code.localeCompare(b.code)))
  const [leg, setLeg] = useState<ProcessMapping>(v.legTemplate ?? emptyMapping(LEG_PATHS[0]))
  const set = (key: keyof typeof general) => (value: string) => setGeneral({ ...general, [key]: value })
  const row = (i: number, patch: Partial<Row>) => setRows(rows.map((r, n) => (n === i ? { ...r, ...patch } : r)))
  // the locations of the task flows must all be mapped, whether or not they exist as WCS locations here
  const missing = [...new Set([...view.flowLocations, ...locationCodes])].filter((c) => !rows.some((r) => r.code.toLowerCase() === c.toLowerCase()))

  const save = async (reason: string) => {
    // rows without a position code are not saved: nothing is generated for them
    const settings: RealRcsSettings = {
      servicePath: general.servicePath, clientCode: general.clientCode, cancelMode: general.cancelMode,
      port: Number(general.port) || 0, timeoutSeconds: Number(general.timeoutSeconds), statusCheckSeconds: Number(general.statusCheckSeconds),
      locations: Object.fromEntries(rows.filter((r) => r.code.trim() && r.positionCode.trim()).map((r) => [r.code.trim(), { positionCode: r.positionCode, type: r.type }])),
      processes: v.processes,   // CR-116: the BP-01..BP-06 mapping is no longer edited here; whatever was saved before is kept unchanged
      legTemplate: leg.taskTyp.trim() ? leg : null,
    }
    await api.saveRealRcsSettings({ settings, reason })
    onSaved()
  }

  return (
    <Panel title={t('runtime.rcsTitle')}>
      <Origin group={view.realRcs} />
      <p className="small">{t('runtime.rcsConnection')} <Link to="/config">{t('runtime.rcsConnectionLink')}</Link>.</p>
      {view.problems.length > 0
        ? <div className="notice notice-warn" data-problems={view.problems.length}><strong>{t('runtime.problems')}</strong><ul>{view.problems.map((p) => <li key={p} title={p}>{describeReason(p)}</li>)}</ul></div>
        : <div className="notice notice-ok">{t('runtime.noProblems')}</div>}
      <div className="rs-grid">
        <Text label={t('runtime.port')} type="number" value={general.port} onChange={set('port')} />
        <Text label={t('runtime.timeout')} type="number" value={general.timeoutSeconds} onChange={set('timeoutSeconds')} />
        <Text label={t('runtime.statusCheck')} type="number" value={general.statusCheckSeconds} onChange={set('statusCheckSeconds')} />
        <Text label={t('runtime.clientCode')} value={general.clientCode} onChange={set('clientCode')} />
        <Text label={t('runtime.servicePath')} value={general.servicePath} onChange={set('servicePath')} />
        <Text label={t('runtime.cancelMode')} value={general.cancelMode} onChange={set('cancelMode')} />
      </div>

      <h3>{t('runtime.locations')}</h3>
      <div className="rs-scroll">
        <table className="rs-table" data-table="locations">
          <thead><tr><th>{t('runtime.location')}</th><th>{t('runtime.positionCode')}</th><th>{t('runtime.type')}</th><th /></tr></thead>
          <tbody>
            {rows.map((r, i) => (
              <tr key={i}>
                <td><input aria-label={t('runtime.location')} size={8} value={r.code} onChange={(e) => row(i, { code: e.target.value })} /></td>
                <td><input aria-label={t('runtime.positionCode')} size={18} value={r.positionCode} onChange={(e) => row(i, { positionCode: e.target.value })} /></td>
                <td><select aria-label={t('runtime.type')} value={r.type} onChange={(e) => row(i, { type: e.target.value })}>{TYPES.map((x) => <option key={x} value={x}>{x}</option>)}</select></td>
                <td><Button size="sm" onClick={() => setRows(rows.filter((_, n) => n !== i))}>{t('runtime.remove')}</Button></td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <div className="btn-row">
        <Button onClick={() => setRows([...rows, { code: '', positionCode: '', type: '00' }])}>{t('runtime.addRow')}</Button>
        {missing.length > 0 && <Button onClick={() => setRows([...rows, ...missing.map((code) => ({ code, positionCode: '', type: '00' }))])}>{t('runtime.fillLocations')}</Button>}
      </div>

      <h3>{t('runtime.legTitle')}</h3>
      <p className="muted small">{t('runtime.legHint')}</p>
      <div className="rs-scroll"><table className="rs-table" data-table="leg"><MappingHead /><tbody><tr><MappingFields value={leg} paths={LEG_PATHS} onChange={setLeg} /></tr></tbody></table></div>

      <h3>{t('runtime.callbackTitle')}<InfoTip text={t('runtime.callbackOpen')} /></h3>
      <p className="small">{t('runtime.callbackPath')} <code className="mono">{view.callbackPath}</code></p>
      <SaveBar onSave={save} />
    </Panel>
  )
}

function NetworkSection({ view, onSaved }: { view: RuntimeSettingsView; onSaved: () => void }) {
  const t = useT()
  const [probe, setProbe] = useState(view.network.values.allowNetworkProbe)
  const [fleet, setFleet] = useState<'Simulator' | 'Real'>(view.network.values.fleetSource === 'Real' ? 'Real' : 'Simulator')
  return (
    <Panel title={t('runtime.networkTitle')}>
      <Origin group={view.network} />
      <label className="inline-check"><input type="checkbox" checked={probe} onChange={(e) => setProbe(e.target.checked)} /> {t('runtime.probe')}</label>
      <label className="field"><span className="field-label">{t('runtime.fleet')}</span>
        <select value={fleet} data-field="fleet" onChange={(e) => setFleet(e.target.value as 'Simulator' | 'Real')}><option value="Simulator">Simulator</option><option value="Real">Real</option></select>
      </label>
      <p className="muted small">{t('runtime.fleetNote')}</p>
      <SaveBar onSave={async (reason) => { await api.saveNetworkSettings({ settings: { allowNetworkProbe: probe, fleetSource: fleet }, reason }); onSaved() }} />
    </Panel>
  )
}

function PlcSection({ view, onSaved }: { view: RuntimeSettingsView; onSaved: () => void }) {
  const t = useT()
  const [s, setS] = useState(view.plc.values)
  const [confirmed, setConfirmed] = useState(false)
  const real = s.mode !== 'Simulator' && (s.allowLiveConnection || s.writeEnabled)
  return (
    <Panel title={t('runtime.plcTitle')}>
      <Origin group={view.plc} />
      <label className="field"><span className="field-label">{t('runtime.plcMode')}</span>
        <select value={s.mode} data-field="plc-mode" onChange={(e) => { setS({ ...s, mode: e.target.value as PlcModeName }); setConfirmed(false) }}>
          <option value="Simulator">Simulator</option><option value="RealReadOnly">RealReadOnly</option><option value="RealReadWrite">RealReadWrite</option>
        </select>
      </label>
      <label className="inline-check"><input type="checkbox" checked={s.allowLiveConnection} onChange={(e) => { setS({ ...s, allowLiveConnection: e.target.checked }); setConfirmed(false) }} /> {t('runtime.plcLive')}</label>
      <label className="inline-check"><input type="checkbox" checked={s.writeEnabled} onChange={(e) => { setS({ ...s, writeEnabled: e.target.checked }); setConfirmed(false) }} /> {t('runtime.plcWrite')}</label>
      {real && <div className="notice notice-warn"><label className="inline-check"><input type="checkbox" data-field="plc-confirm" checked={confirmed} onChange={(e) => setConfirmed(e.target.checked)} /> {t('runtime.plcConfirm')}</label></div>}
      <p className="muted small">{t('runtime.plcGuard')}</p>
      <p className="muted small">{t('runtime.plcRestart')}</p>
      <SaveBar disabled={real && !confirmed} onSave={async (reason) => { await api.savePlcSettings({ settings: s, confirmRealPlc: real && confirmed, reason }); setConfirmed(false); onSaved() }} />
    </Panel>
  )
}

function DispatchSection({ view, onSaved }: { view: RuntimeSettingsView; onSaved: () => void }) {   // CR-143
  const t = useT()
  const group = view.dispatch
  const [mode, setMode] = useState<DispatchModeName>(group?.values.mode === 'RcsManaged' ? 'RcsManaged' : 'Legacy')
  const [limit, setLimit] = useState(String(group?.values.maxInFlightTasks ?? 0))
  if (!group) return null
  const n = Number(limit)
  const valid = Number.isInteger(n) && n >= 0 && n <= 1000
  return (
    <Panel title={t('runtime.dispatchTitle')}>
      <Origin group={group} />
      <label className="field"><span className="field-label">{t('runtime.dispatchMode')}</span>
        <select value={mode} data-field="dispatch-mode" onChange={(e) => setMode(e.target.value as DispatchModeName)}>
          <option value="Legacy">{t('runtime.dispatchLegacy')}</option><option value="RcsManaged">{t('runtime.dispatchManaged')}</option>
        </select>
      </label>
      <label className="field"><span className="field-label">{t('runtime.dispatchLimit')}</span>
        <input type="number" min={0} max={1000} value={limit} data-field="dispatch-limit" onChange={(e) => setLimit(e.target.value)} />
      </label>
      <p className="muted small">{t('runtime.dispatchNote')}</p>
      <SaveBar disabled={!valid} onSave={async (reason) => { await api.saveDispatchSettings({ settings: { mode, maxInFlightTasks: n }, reason }); onSaved() }} />
    </Panel>
  )
}

/** CR-081 (Admin): the switches of real operation. Each section is saved on its own, with a reason; the form keeps what the Admin typed after a save. */
export function RuntimeSettingsPage() {
  const t = useT()
  const view = useApi(useCallback(() => api.runtimeSettings(), []))
  const locations = useApi(useCallback(() => api.locations(), []))
  return (
    <div className="rs-page">
      <PageTitle>{t('runtime.title')}<InfoTip text={t('runtime.intro')} /></PageTitle>
      <Async state={view} empty={{ title: t('runtime.title') }}>
        {(v: RuntimeSettingsView) => (
          <>
            <RcsSection view={v} locationCodes={(locations.data ?? []).map((l) => l.code)} onSaved={view.reload} />
            <NetworkSection view={v} onSaved={view.reload} />
            <DispatchSection key={`${v.dispatch?.updatedAt ?? ''}`} view={v} onSaved={view.reload} />
            <PlcSection view={v} onSaved={view.reload} />
          </>
        )}
      </Async>
    </div>
  )
}
