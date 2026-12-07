import { useCallback, useEffect, useRef, useState } from 'react'
import { api, type BufferSensor } from '../api/client'
import { useApi } from '../hooks/useApi'
import { useT } from '../i18n'
import { formatDateTime } from '../i18n/format'
import { describeError } from '../i18n/vi'
import { Button, Panel, Pill } from './ui'

type Draft = { plcId: string; address: string; enabled: boolean }

/**
 * CR-142: the rack sensor of each Buffer next to its stock. The stock decides; the sensor only confirms or contradicts it. Admin chooses the PLC and the bit (read only: WCS never writes it);
 * everybody can read the comparison and the history of the reconciliation requests.
 */
export function BufferSensorPanel({ admin, configure = false }: { admin: boolean; configure?: boolean }) {
  const t = useT()
  const sensors = useApi(useCallback(() => api.bufferSensors(), []))
  const history = useApi(useCallback(() => api.bufferMismatches(), []))
  const plcs = useApi(useCallback(() => (configure ? api.plcConnections() : Promise.resolve([])), [configure]))
  const [drafts, setDrafts] = useState<Record<string, Draft>>({})
  const [notice, setNotice] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)

  const reloadAll = useRef(() => {})
  useEffect(() => { reloadAll.current = () => { sensors.reload(); history.reload() } })
  useEffect(() => { const id = window.setInterval(() => reloadAll.current(), 5000); return () => window.clearInterval(id) }, [])   // the sensor value moves on its own: refresh every 5 s

  const rows = sensors.data ?? []
  if (!sensors.loading && rows.length === 0 && !(history.data ?? []).length) return null
  const draftOf = (r: BufferSensor): Draft => drafts[r.locationCode] ?? { plcId: r.plcId ?? '', address: r.address ?? r.defaultAddress, enabled: r.enabled }
  const set = (r: BufferSensor, patch: Partial<Draft>) => setDrafts((d) => ({ ...d, [r.locationCode]: { ...draftOf(r), ...patch } }))

  const save = async (r: BufferSensor) => {
    const d = draftOf(r); setError(null); setNotice(null)
    try {
      await api.bufferSensorSave(r.locationCode, { plcId: d.plcId || null, address: d.address.trim() || null, enabled: d.enabled })
      setDrafts((x) => { const n = { ...x }; delete n[r.locationCode]; return n })
      setNotice(t('buffer.saved', { code: r.locationCode })); sensors.reload()
    } catch (e) { setError(`${r.locationCode}: ${describeError(e)}`) }
  }
  const resolve = async (id: string) => {
    const note = window.prompt(t('buffer.resolvePrompt')) ?? ''
    setError(null)
    try { await api.bufferMismatchResolve(id, note); history.reload(); sensors.reload() } catch (e) { setError(describeError(e)) }
  }

  const sensorPill = (r: BufferSensor) => r.sensorOccupied === null
    ? <Pill tone="muted" dot={false}>{t('buffer.sensorUnknown')}</Pill>
    : <Pill tone={r.sensorOccupied ? 'ok' : 'muted'} dot={false}>{t(r.sensorOccupied ? 'buffer.sensorRack' : 'buffer.sensorEmpty')}</Pill>
  const checkPill = (r: BufferSensor) => r.check === 'Mismatch' ? <Pill tone="bad">{t('buffer.checkMismatch')}</Pill>
    : r.check === 'Match' ? <Pill tone="ok">{t('buffer.checkMatch')}</Pill>
      : r.check === 'Skipped' ? <Pill tone="warn" dot={false}>{t('buffer.checkSkipped')}</Pill> : <Pill tone="muted" dot={false}>{t('buffer.checkUnknown')}</Pill>

  return (
    <>
      <Panel title={t('buffer.title')} subtitle={t('buffer.subtitle')} flush>
        {notice && <div className="notice notice-ok" role="status">{notice}</div>}
        {error && <div className="notice notice-bad" role="alert">{error}</div>}
        <div className="table-wrap">
          <table className="grid">
            <thead><tr>
              <th>{t('buffer.colBuffer')}</th><th>{t('buffer.colStock')}</th><th>{t('buffer.colSensor')}</th><th>{t('buffer.colCheck')}</th>
              {configure && <><th>{t('buffer.colPlc')}</th><th>{t('buffer.colBit')}</th><th>{t('buffer.colOn')}</th><th>{t('buffer.colAction')}</th></>}
            </tr></thead>
            <tbody>
              {rows.map((r) => {
                const d = draftOf(r)
                return (
                  <tr key={r.locationCode}>
                    <td><strong>{r.locationCode}</strong>{r.reconciliationRequired && <> <Pill tone="bad" dot={false}>{t('buffer.needsReconcile')}</Pill></>}</td>
                    <td><Pill tone={r.inventoryOccupied ? 'ok' : 'muted'} dot={false}>{t(r.inventoryOccupied ? 'buffer.stockRack' : 'buffer.stockEmpty')}</Pill></td>
                    <td>{sensorPill(r)}</td>
                    <td>{checkPill(r)}</td>
                    {configure && (
                      <>
                        <td><select value={d.plcId} onChange={(e) => set(r, { plcId: e.target.value })} aria-label={`${r.locationCode} PLC`}>
                          <option value="">{t('buffer.choosePlc')}</option>{(plcs.data ?? []).map((p) => <option key={p.plcId} value={p.plcId}>{p.plcId}</option>)}
                        </select></td>
                        <td><input className="mono" size={8} value={d.address} onChange={(e) => set(r, { address: e.target.value })} aria-label={`${r.locationCode} bit`} />
                          <small className="muted"> {t('buffer.defaultHint', { address: r.defaultAddress })}</small></td>
                        <td><input type="checkbox" checked={d.enabled} onChange={(e) => set(r, { enabled: e.target.checked })} aria-label={`${r.locationCode} on`} /></td>
                        <td><Button size="sm" onClick={() => void save(r)}>{t('buffer.save')}</Button></td>
                      </>
                    )}
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
        <div className="notice notice-warn" role="note">{t('buffer.readOnlyNote')}</div>
      </Panel>
      <Panel title={t('buffer.historyTitle')} subtitle={t('buffer.resolveHint')} flush>
        {(history.data ?? []).length === 0 ? <div className="muted" style={{ padding: '12px 16px' }}>{t('buffer.historyEmpty')}</div> : (
          <div className="table-wrap capped">
            <table className="grid">
              <thead><tr><th>{t('buffer.colTime')}</th><th>{t('buffer.colBuffer')}</th><th>{t('buffer.colWhat')}</th><th>{t('buffer.colState')}</th><th>{t('buffer.colNote')}</th>{admin && <th>{t('buffer.colAction')}</th>}</tr></thead>
              <tbody>
                {(history.data ?? []).map((m) => (
                  <tr key={m.id}>
                    <td>{formatDateTime(m.detectedAt)}</td>
                    <td><strong>{m.locationCode}</strong></td>
                    <td>{t(m.inventoryOccupied ? 'buffer.diffStockRackSensorEmpty' : 'buffer.diffStockEmptySensorRack')}</td>
                    <td>{m.status === 'Open' ? <Pill tone="bad">{t('buffer.open')}</Pill> : <Pill tone="ok" dot={false}>{t('buffer.resolved', { by: m.resolvedBy ?? '' })}</Pill>}</td>
                    <td>{m.note ?? ''}</td>
                    {admin && <td>{m.status === 'Open' && <Button size="sm" onClick={() => void resolve(m.id)}>{t('buffer.resolve')}</Button>}</td>}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Panel>
    </>
  )
}
