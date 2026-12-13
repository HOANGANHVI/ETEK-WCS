import { useCallback, useState } from 'react'
import { api } from '../api/client'
import type { RcsMapView } from '../api/rcsMapTypes'
import { useApi } from '../hooks/useApi'
import { useCodeMaps } from '../hooks/useLookups'
import { useT } from '../i18n'
import { locationPoints } from '../lib/simMap'
import { RackDialog, type RackDialogState } from '../pages/RackDialog'
import { LocationHolders } from './LocationHolders'
import { Button, RackPill } from './ui'

/** CR-072: the racks of the WCS location(s) standing at a map point; an Admin adds, corrects and removes them with the same dialog (and server rules) as in the inventory. */
export function PointRacks({ map, pointId, canEdit }: { map: RcsMapView; pointId: number; canEdit: boolean }) {
  const t = useT()
  const locations = useApi(useCallback(() => api.locations(), []), ['InventoryChanged'])
  const racks = useApi(useCallback(() => api.placedRacks(), []), ['InventoryChanged', 'TaskStateChanged'])
  const codes = useCodeMaps(locations.data, null)
  const [dialog, setDialog] = useState<{ state: RackDialogState; location: string } | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const points = locationPoints(map)
  const here = (locations.data ?? []).filter((l) => points.get(l.code.toUpperCase()) === pointId)
  const done = (message: string) => { setDialog(null); setNotice(message); racks.reload(); locations.reload() }
  return (
    <section className="point-racks" data-section="racks">
      <h4>{t('agv.rackTitle')}</h4>
      {notice && <div className="notice notice-ok" role="status">{notice}</div>}
      {(locations.error || racks.error) && <div className="notice notice-bad" role="alert">{locations.error ?? racks.error}</div>}
      {locations.data && here.length === 0 && <p className="muted small">{t('agv.rackNoLocation')}</p>}
      {here.map((l) => {
        const mine = (racks.data ?? []).filter((r) => r.currentLocationId === l.id)
        return (
          <div key={l.id} data-rack-location={l.code}>
            <p className="small"><strong>{l.code}</strong> · {t('inventory.tileFoot', { occupied: mine.length, capacity: l.rackCapacity })}</p>
            {mine.length === 0 ? <p className="muted small">{t('inventory.noRacksHere')}</p> : (
              <ul>
                {mine.map((r) => (
                  <li key={r.id}>
                    <span><span className="mono">{r.externalRackId ?? r.id.slice(0, 8)}</span> <RackPill value={r.status} /></span>
                    {canEdit && (
                      <span className="btn-row">
                        <Button size="sm" onClick={() => { setNotice(null); setDialog({ state: { kind: 'edit', rack: r }, location: l.code }) }}>{t('linked.rackEdit')}</Button>
                        <Button size="sm" variant="danger" onClick={() => { setNotice(null); setDialog({ state: { kind: 'delete', rack: r }, location: l.code }) }}>{t('linked.rackDelete')}</Button>
                      </span>
                    )}
                  </li>
                ))}
              </ul>
            )}
            {canEdit && <Button size="sm" variant="primary" onClick={() => { setNotice(null); setDialog({ state: { kind: 'create' }, location: l.code }) }}>{t('linked.rackAdd')}</Button>}
            {canEdit && <LocationHolders code={l.code} isBuffer={l.type === 'Buffer'} onChanged={() => { racks.reload(); locations.reload() }} />}
          </div>
        )
      })}
      {dialog && <RackDialog state={dialog.state} locations={locations.data ?? []} defaultLocation={dialog.location} codeOf={codes.loc} onClose={() => setDialog(null)} onDone={done} />}
    </section>
  )
}
