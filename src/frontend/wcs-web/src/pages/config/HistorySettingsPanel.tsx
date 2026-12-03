import { useCallback, useState } from 'react'
import { api } from '../../api/client'
import { Async, Button, Panel } from '../../components/ui'
import { useApi } from '../../hooks/useApi'
import { useT } from '../../i18n'
import { formatDateTime } from '../../i18n/format'
import { describeError } from '../../i18n/vi'

/** CR-114 (Admin): finished tasks / orders older than N days go to the history automatically; 0 = off. Nothing is deleted. */
export function HistorySettingsPanel() {
  const t = useT()
  const state = useApi(useCallback(() => api.historySettings(), []))
  const [days, setDays] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [saved, setSaved] = useState(false)

  const save = async (value: number) => {
    setBusy(true); setError(null); setSaved(false)
    try { await api.saveHistorySettings(value); setDays(null); setSaved(true); state.reload() }
    catch (e) { setError(describeError(e)) }
    finally { setBusy(false) }
  }

  return (
    <Panel title={t('config.historyPanel')} subtitle={t('config.historySub')}>
      <Async state={state} empty={{ title: t('config.noData') }}>
        {(s) => {
          const current = days ?? String(s.autoArchiveDays)
          const n = Number(current)
          const valid = current.trim() !== '' && Number.isInteger(n) && n >= 0 && n <= 3650
          return (
            <div className="history-settings">
              {error && <div className="notice notice-bad" role="alert">{error}</div>}
              {saved && <div className="notice notice-ok" role="status">{t('config.historySaved')}</div>}
              <label className="inline-check">
                {t('config.historyDays')}
                <input type="number" min={0} max={3650} step={1} value={current} style={{ width: 90 }} aria-invalid={!valid}
                  onChange={(e) => { setDays(e.target.value); setSaved(false) }} />
                {t('config.historyDaysUnit')}
              </label>{' '}
              <Button size="sm" variant="primary" disabled={busy || !valid || n === s.autoArchiveDays} onClick={() => void save(n)}>{t('config.save')}</Button>
              <p className="muted small">
                {s.autoArchiveDays === 0 ? t('config.historyOff') : t('config.historyOn', { n: s.autoArchiveDays })}
                {s.updatedAt ? ` · ${t('config.historyUpdated', { at: formatDateTime(s.updatedAt), by: s.updatedBy ?? '—' })}` : ''}
              </p>
            </div>
          )
        }}
      </Async>
    </Panel>
  )
}
