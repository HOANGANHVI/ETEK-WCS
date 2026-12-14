import { useCallback, useState } from 'react'
import { api } from '../api/client'
import type { RcsMapView } from '../api/rcsMapTypes'
import type { Location } from '../api/types'
import { useApi } from '../hooks/useApi'
import { useCodeMaps } from '../hooks/useLookups'
import { useT } from '../i18n'
import { locationPoints } from '../lib/simMap'
import { RackDialog, type RackDialogState } from '../pages/RackDialog'
import { LocationHolders } from './LocationHolders'
import { Button, RackPill } from './ui'

/** CR-072: the racks of the WCS location(s) standing at a map point; an Admin adds, corrects and removes them with the same dialog (and server rules) as in the inventory. */
/** CR-072: the racks of the WCS location(s) standing at a map point; an Admin adds, corrects and removes them with the same dialog (and server rules) as in the inventory. */
export function PointRacks({ map, pointId, canEdit }: { map: RcsMapView; pointId: number; canEdit: boolean }) {
  const t = useT()
  const locations = useApi(useCallback(() => api.locations(), []), ['InventoryChanged'])
  const codes = useCodeMaps(locations.data, null)
  const [dialog, setDialog] = useState<{ state: RackDialogState; location: string } | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [version, setVersion] = useState(0)   // bumped after a change: every block asks the server again
  const points = locationPoints(map)
  const here = (locations.data ?? []).filter((l) => points.get(l.code.toUpperCase()) === pointId)
  const done = (message: string) => { setDialog(null); setNotice(message); setVersion((v) => v + 1); locations.reload() }
  return (
    <section className="point-racks" data-section="racks">
      <h4>{t('agv.rackTitle')}</h4>
      {notice && <div className="notice notice-ok" role="status">{notice}</div>}
      {locations.error && <div className="notice notice-bad" role="alert">{locations.error}</div>}
      {locations.data && here.length === 0 && <p className="muted small">{t('agv.rackNoLocation')}</p>}
      {here.map((l) => (
        <LocationRacks key={l.id} l={l} version={version} canEdit={canEdit}
          onAction={(state) => { setNotice(null); setDialog({ state, location: l.code }) }}
          onChanged={() => { setVersion((v) => v + 1); locations.reload() }} />
      ))}
      {dialog && <RackDialog state={dialog.state} locations={locations.data ?? []} defaultLocation={dialog.location} codeOf={codes.loc} onClose={() => setDialog(null)} onDone={done} />}
    </section>
  )
}

/** CR-159: the racks of ONE location come from the server for that location, never from a list of all racks that the limit may cut. */
function LocationRacks({ l, version, canEdit, onAction, onChanged }: { l: Location; version: number; canEdit: boolean; onAction: (s: RackDialogState) => void; onChanged: () => void }) {
  const t = useT()
  const racks = useApi(useCallback(() => api.racks(l.code), [l.code, version]), ['InventoryChanged', 'TaskStateChanged'])   // eslint-disable-line react-hooks/exhaustive-deps
  const mine = racks.data ?? []
  return (
    <div data-rack-location={l.code}>
      {racks.error && <div className="notice notice-bad" role="alert">{racks.error}</div>}
      <p className="small"><strong>{l.code}</strong> · {t('inventory.tileFoot', { occupied: mine.length, capacity: l.rackCapacity })}</p>
      {mine.length === 0 ? <p className="muted small">{t('inventory.noRacksHere')}</p> : (
        <ul>
          {mine.map((r) => (
            <li key={r.id}>
              <span><span className="mono">{r.externalRackId ?? r.id.slice(0, 8)}</span> <RackPill value={r.status} /></span>
              {canEdit && (
                <span className="btn-row">
                  <Button size="sm" onClick={() => onAction({ kind: 'edit', rack: r })}>{t('linked.rackEdit')}</Button>
                  <Button size="sm" variant="danger" onClick={() => onAction({ kind: 'delete', rack: r })}>{t('linked.rackDelete')}</Button>
                </span>
              )}
            </li>
          ))}
        </ul>
      )}
      {canEdit && <Button size="sm" variant="primary" onClick={() => onAction({ kind: 'create' })}>{t('linked.rackAdd')}</Button>}
      <LocationHolders code={l.code} isBuffer={l.type === 'Buffer'} canAct={canEdit} onChanged={onChanged} />
    </div>
  )
}
