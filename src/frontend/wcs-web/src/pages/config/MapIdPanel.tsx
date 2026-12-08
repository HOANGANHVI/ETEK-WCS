import { useCallback, useState } from 'react'
import { api } from '../../api/client'
import { Async, Button, Panel, Pill } from '../../components/ui'
import { useApi } from '../../hooks/useApi'
import { useT } from '../../i18n'
import { fromApiError } from './formUtils'

/**
 * CR-146: the MAP ID of the installation is DECLARED here (the "mapId" parameter of the RCS diagnostics), not built into the code. The fleet query sends it as mapCode and the map of
 * "Giám sát AGV" draws the AMRs that report it. Without any declaration (this value, the imported map, the deployment setting) the fleet query is not sent. Task creation does not use it.
 */
export function MapIdPanel() {
  const t = useT()
  const params = useApi(useCallback(() => api.rcsDiagParameters(), []))
  return (
    <Panel title={t('config.mapIdTitle')} info={t('config.mapIdNote')}>
      <Async state={params} empty={{ title: t('config.noData') }}>
        {(p) => <MapIdForm key={p.items.find((x) => x.key === 'mapId')?.savedValue ?? ''} param={p.items.find((x) => x.key === 'mapId') ?? null} onSaved={params.reload} />}
      </Async>
    </Panel>
  )
}

function MapIdForm({ param, onSaved }: { param: { savedValue: string | null; effectiveValue: string | null; source: 'Saved' | 'Config' | 'None'; maxLength: number } | null; onSaved: () => void }) {
  const t = useT()
  const [value, setValue] = useState(param?.savedValue ?? '')
  const [busy, setBusy] = useState(false)
  const [err, setErr] = useState<string | null>(null)
  const [done, setDone] = useState(false)
  const dirty = value.trim() !== (param?.savedValue ?? '')
  const save = async () => {
    setBusy(true); setErr(null); setDone(false)
    try { await api.rcsDiagSaveParameter('mapId', value.trim()); setDone(true); onSaved() }
    catch (e) { setErr(fromApiError(e).general ?? String(e)) }
    finally { setBusy(false) }
  }
  return (
    <>
      <p>
        {param?.effectiveValue
          ? <>{t('config.mapIdCurrent')}: <strong className="mono">{param.effectiveValue}</strong> <Pill tone={param.source === 'Saved' ? 'ok' : 'muted'}>{param.source === 'Saved' ? t('config.mapIdSaved') : t('config.mapIdConfig')}</Pill></>
          : <Pill tone="warn">{t('config.mapIdNone')}</Pill>}
      </p>
      <div className="btn-row">
        <input className="inline-input" aria-label={t('config.mapIdTitle')} value={value} maxLength={param?.maxLength ?? 32} onChange={(e) => setValue(e.target.value)} placeholder={t('config.mapIdPlaceholder')} autoComplete="off" />
        <Button variant="primary" disabled={!dirty || busy || !value.trim()} onClick={() => void save()}>{busy ? t('common.saving') : t('config.save')}</Button>
      </div>
      {done && !dirty && <div className="notice notice-info" role="status">{t('config.mapIdSavedMsg')}</div>}
      {err && <div className="notice notice-bad" role="alert">{err}</div>}
    </>
  )
}
