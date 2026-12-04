import { useState } from 'react'
import { api } from '../api/client'
import type { MapHiddenPoint, MapHideResult, RcsMapView } from '../api/rcsMapTypes'
import { useT, type MsgKey } from '../i18n'
import { formatDateTime } from '../i18n/format'
import { describeError } from '../i18n/vi'
import { Modal } from './Modal'
import { Button } from './ui'

/** CR-128: asks to hide the marked points ("P:<id>" road points, "D:<Map Data ID>" Excel-only positions) and reports what the server refused. */
export function MapHideDialog({ map, picked, onClose, onDone }: { map: RcsMapView; picked: Set<string>; onClose: () => void; onDone: () => void }) {
  const t = useT()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [result, setResult] = useState<MapHideResult | null>(null)
  const keys = [...picked]
  const pointIds = keys.filter((k) => k.startsWith('P:')).map((k) => Number(k.slice(2)))
  const dataIds = keys.filter((k) => k.startsWith('D:')).map((k) => k.slice(2))
  const hide = async () => {
    if (busy) return
    setBusy(true); setError(null)
    try {
      const r = await api.rcsMapHide({ mapSha256: map.info.sha256, pointIds, dataIds })
      if (r.refused.length === 0) { onDone(); return }
      setResult(r)   // some points stay: the dialog says which and why
    } catch (e) { setError(describeError(e)) }
    finally { setBusy(false) }
  }
  if (result) {
    return (
      <Modal title={t('agv.hideTitle')} onClose={onDone} footer={<Button onClick={onDone}>{t('common.close')}</Button>}>
        <p>{t('agv.hideResult', { n: result.hidden })}</p>
        <div className="notice notice-warn" role="status">
          <p>{t('agv.hideRefusedHead', { n: result.refused.length })}</p>
          <ul>{result.refused.map((r) => <li key={`${r.kind}${r.key}`}>{t(`agv.hideRefused_${r.reason}` as MsgKey, { key: r.kind === 'Point' ? `#${r.key}` : r.key, code: r.locationCode ?? '' })}</li>)}</ul>
        </div>
      </Modal>
    )
  }
  return (
    <Modal title={t('agv.hideTitle')} onClose={onClose}
      footer={<><Button onClick={onClose}>{t('routing.closeDialog')}</Button>
        <Button variant="danger" disabled={busy || keys.length === 0} onClick={() => void hide()}>{t('agv.hideButton', { n: keys.length })}</Button></>}>
      <p>{t('agv.hideConfirm', { points: pointIds.length, data: dataIds.length })}</p>
      {error && <div className="notice notice-error" role="alert">{error}</div>}
    </Modal>
  )
}

const label = (h: MapHiddenPoint) => (h.kind === 'Point' ? `#${h.key}` : h.key) + (h.label && h.label !== h.key ? ` · ${h.label}` : '')

/** CR-128: the hidden points of the map. An Admin shows them again one by one or all together; any other user sees only how many there are. */
export function MapHiddenList({ map, canEdit, onChanged }: { map: RcsMapView; canEdit: boolean; onChanged: () => void }) {
  const t = useT()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const hidden = map.hidden ?? []
  if (hidden.length === 0) return null
  if (!canEdit) return <p className="muted small" data-hidden-count={hidden.length}>{t('agv.hiddenCount', { n: hidden.length })}</p>
  const show = async (items: MapHiddenPoint[] | null) => {
    if (busy) return
    setBusy(true); setError(null)
    try { await api.rcsMapShow({ items: items?.map((h) => ({ kind: h.kind, key: h.key })) ?? null, all: items === null }); onChanged() }
    catch (e) { setError(describeError(e)) }
    finally { setBusy(false) }
  }
  return (
    <details className="amr-map-hidden" data-hidden-list>
      <summary>{t('agv.hiddenTitle', { n: hidden.length })}</summary>
      <p className="muted small">{t('agv.hiddenNote')}</p>
      {error && <div className="notice notice-error" role="alert">{error}</div>}
      <Button size="sm" disabled={busy} onClick={() => void show(null)}>{t('agv.hiddenShowAll')}</Button>
      <ul>
        {hidden.map((h) => (
          <li key={`${h.kind}:${h.key}`} data-hidden={`${h.kind}:${h.key}`}>
            <span className="mono">{label(h)}</span>{' '}
            <span className="muted small">({t(`agv.hiddenKind_${h.kind}` as MsgKey)}{h.hiddenBy ? ` · ${h.hiddenBy}` : ''} · {formatDateTime(h.hiddenAt)})</span>
            {!h.current && <span className="muted small"> · {t('agv.hiddenGone')}</span>}{' '}
            <Button size="sm" disabled={busy} onClick={() => void show([h])}>{t('agv.hiddenShow')}</Button>
          </li>
        ))}
      </ul>
    </details>
  )
}
