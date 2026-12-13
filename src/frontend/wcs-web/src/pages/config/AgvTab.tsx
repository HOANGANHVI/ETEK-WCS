import { useState } from 'react'
import { api } from '../../api/client'
import type { RcsAgv } from '../../api/rcsAgvTypes'
import { Button, Panel } from '../../components/ui'
import { useT } from '../../i18n'
import { describeError } from '../../i18n/vi'
import { refreshAgvs, useAgvs } from '../../lib/agvLabels'

interface Row { id: string | null; robotCode: string; number: string; displayName: string }
const toRow = (a: RcsAgv): Row => ({ id: a.id, robotCode: a.robotCode, number: String(a.number), displayName: a.displayName })

/** CR-158 (project owner 2026-12-13): the AGV table. The number goes to the PLC (Mission_Feedback: which AGV received the order); the display name is used inside WCS only. */
export function AgvTab() {
  const t = useT()
  const agvs = useAgvs()
  const [draft, setDraft] = useState<Row | null>(null)
  const [editing, setEditing] = useState<Row | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const run = async (work: () => Promise<unknown>) => {
    setBusy(true); setError(null)
    try { await work(); await refreshAgvs(); setDraft(null); setEditing(null) } catch (e) { setError(describeError(e)) } finally { setBusy(false) }
  }
  const body = (r: Row) => ({ robotCode: r.robotCode.trim(), number: Number(r.number), displayName: r.displayName.trim() })
  const save = (r: Row) => run(() => (r.id ? api.rcsAgvUpdate(r.id, body(r)) : api.rcsAgvAdd(body(r))))

  const cells = (r: Row, set: (r: Row) => void) => (
    <>
      <td><input aria-label={t('config.agvCode')} size={12} value={r.robotCode} onChange={(e) => set({ ...r, robotCode: e.target.value })} /></td>
      <td><input aria-label={t('config.agvNumber')} type="number" min={1} max={9} style={{ width: 70 }} value={r.number} onChange={(e) => set({ ...r, number: e.target.value })} /></td>
      <td><input aria-label={t('config.agvName')} size={14} value={r.displayName} onChange={(e) => set({ ...r, displayName: e.target.value })} /></td>
      <td>
        <Button size="sm" variant="primary" disabled={busy} data-agv-save onClick={() => void save(r)}>{t('config.agvSave')}</Button>{' '}
        <Button size="sm" disabled={busy} onClick={() => { setDraft(null); setEditing(null); setError(null) }}>{t('config.agvCancel')}</Button>
      </td>
    </>
  )

  return (
    <Panel title={t('config.agvTitle')} subtitle={t('config.agvHint')}
      actions={<Button disabled={busy || draft !== null} data-agv-add onClick={() => { setEditing(null); setDraft({ id: null, robotCode: '', number: String(nextFree(agvs)), displayName: '' }) }}>{t('config.agvAdd')}</Button>}>
      <div className="rs-scroll">
        <table className="rs-table" data-table="rcs-agvs">
          <thead><tr><th>{t('config.agvCode')}</th><th>{t('config.agvNumber')}</th><th>{t('config.agvName')}</th><th /></tr></thead>
          <tbody>
            {agvs.map((a) => (editing?.id === a.id ? <tr key={a.id} data-agv-form>{cells(editing, setEditing)}</tr> : (
              <tr key={a.id} data-agv={a.robotCode}>
                <td>{a.robotCode}</td><td>{a.number}</td><td>{a.displayName}</td>
                <td>
                  <Button size="sm" disabled={busy} onClick={() => { setDraft(null); setError(null); setEditing(toRow(a)) }}>{t('config.agvEdit')}</Button>{' '}
                  <Button size="sm" disabled={busy} onClick={() => { if (window.confirm(t('config.agvConfirmDelete', { name: a.label }))) void run(() => api.rcsAgvDelete(a.id)) }}>{t('config.agvDelete')}</Button>
                </td>
              </tr>
            )))}
            {draft && <tr key="new" data-agv-form>{cells(draft, setDraft)}</tr>}
            {agvs.length === 0 && !draft && <tr><td colSpan={4} className="muted">{t('config.agvEmpty')}</td></tr>}
          </tbody>
        </table>
      </div>
      {error && <div className="notice notice-bad" role="alert">{error}</div>}
    </Panel>
  )
}

const nextFree = (agvs: readonly RcsAgv[]) => [1, 2, 3, 4, 5, 6, 7, 8, 9].find((n) => !agvs.some((a) => a.number === n)) ?? 1
