import { useState } from 'react'
import { api } from '../../api/client'
import type { Location } from '../../api/types'
import { useT } from '../../i18n'
import { fromApiError } from './formUtils'

type Declared = 'CncStation' | 'AutoQcStation'
const isDeclared = (r: string | null | undefined): r is Declared => r === 'CncStation' || r === 'AutoQcStation'

/**
 * CR-145: the CNC / QC label of a PLC station, inside the location table. It only says which rack (full for a CNC, empty for a QC) the map shows when the station asks to PICK.
 * Display only: no rule of the order engine reads it and nothing else of the location changes. A role of another meaning (manual QC, buffer, other) is shown and not changed here.
 */
export function RoleCell({ loc, onSaved }: { loc: Location; onSaved: () => void }) {
  const t = useT()
  const [busy, setBusy] = useState(false)
  const [err, setErr] = useState<string | null>(null)
  if (!loc.requiresPlcPermission) return <td>—</td>   // only the stations with a PLC ask to PICK / DROP
  const other = !!loc.stationRole && !isDeclared(loc.stationRole)
  const change = async (value: string) => {
    setBusy(true); setErr(null)
    try { await api.setStationDisplayRole(loc.code, value === '' ? null : (value as Declared)); onSaved() }
    catch (e) { setErr(fromApiError(e).general ?? String(e)) }
    finally { setBusy(false) }
  }
  return (
    <td data-station-role-cell={loc.code}>
      {other ? <span className="muted">{t('ops.roleOther')}: {loc.stationRole}</span> : (
        <select className="inline-input" aria-label={`${t('ops.roleTitle')} ${loc.code}`} title={t('ops.roleNote')} disabled={busy} value={loc.stationRole ?? ''} onChange={(e) => void change(e.target.value)}>
          <option value="">{t('ops.roleNone')}</option>
          <option value="CncStation">{t('ops.roleCnc')}</option>
          <option value="AutoQcStation">{t('ops.roleQc')}</option>
        </select>
      )}
      {err && <div className="field-error" role="alert">{err}</div>}
    </td>
  )
}
