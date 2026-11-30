import { Fragment, useCallback, useMemo, useState } from 'react'
import { api } from '../../api/client'
import type { TraceDetail, TraceEvent } from '../../api/traceTypes'
import { Async, Button, Pill } from '../../components/ui'
import { useApi } from '../../hooks/useApi'
import { useT, type MsgKey } from '../../i18n'
import '../../styles/trace.css'

const CATEGORIES = ['Wcs', 'RcsRequest', 'RcsResponse', 'RcsCallback', 'PlcRead', 'PlcWrite', 'PlcSignal', 'DataChange', 'Trigger', 'Problem'] as const
type Preset = 'All' | 'Rcs' | 'Callback' | 'Plc' | 'Data' | 'Problem'
const PRESETS: Record<Preset, (e: TraceEvent) => boolean> = {
  All: () => true,
  Rcs: (e) => ['RcsRequest', 'RcsResponse', 'RcsCallback', 'Trigger'].includes(e.category),
  Callback: (e) => e.category === 'RcsCallback',
  Plc: (e) => ['PlcRead', 'PlcWrite', 'PlcSignal'].includes(e.category),
  Data: (e) => e.category === 'DataChange',
  Problem: (e) => e.level !== 'info' || e.category === 'Problem',
}
const PAGE = 300

/** Local date and time with milliseconds. */
export const preciseTime = (iso: string) => {
  const d = new Date(iso); const p = (n: number, w = 2) => String(n).padStart(w, '0')
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}:${p(d.getSeconds())}.${p(d.getMilliseconds(), 3)}`
}

export function TraceDetailView({ id }: { id: string }) {
  const t = useT()
  const detail = useApi(useCallback(() => api.traceDetail(id), [id]))
  const [copied, setCopied] = useState<string | null>(null)
  const copy = async (key: string, text: string) => {
    try { await navigator.clipboard.writeText(text); setCopied(key) } catch { setCopied(`!${key}`) }
  }
  return (
    <Async state={detail} empty={{ title: t('trace.detailMissing') }}>
      {(d: TraceDetail) => (
        <div className="trace-detail">
          <dl className="kv2">
            {Object.entries(d.fields).map(([k, v]) => <Fragment key={k}><dt className="mono">{k}</dt><dd className="mono trace-wrap">{v}</dd></Fragment>)}
          </dl>
          {d.blocks.map((b, i) => {
            const key = `${i}:${b.label}`; const [head, ...rest] = b.label.split(' ')
            const known = `trace.block_${head}` as MsgKey
            return (
              <div key={key} className="trace-block">
                <div className="trace-block-head">
                  <strong>{rest.length === 0 && t(known) !== known ? t(known) : b.label}</strong>
                  <Button size="sm" onClick={() => void copy(key, b.text)}>{copied === key ? t('trace.copied') : copied === `!${key}` ? t('trace.copyFailed') : t('trace.copy')}</Button>
                </div>
                <pre className="rd-code rd-code-sm trace-pre" tabIndex={0}>{b.text}</pre>
              </div>
            )
          })}
        </div>
      )}
    </Async>
  )
}

/** CR-080: everything WCS recorded about one transport order or task, in time order. Read only. */
export function ExecutionTimeline({ kind, id, isAdmin }: { kind: 'orders' | 'tasks'; id: string; isAdmin: boolean }) {
  const t = useT()
  const [from, setFrom] = useState(''); const [to, setTo] = useState('')
  const iso = (v: string) => (v ? new Date(v).toISOString() : undefined)
  const data = useApi(useCallback(() => api.trace(kind, id, iso(from), iso(to)), [kind, id, from, to]), ['TaskStateChanged', 'OrderChanged'])
  const [preset, setPreset] = useState<Preset>('All')
  const [category, setCategory] = useState(''); const [source, setSource] = useState(''); const [type, setType] = useState(''); const [result, setResult] = useState('')
  const [open, setOpen] = useState<string | null>(null)
  const [limit, setLimit] = useState(PAGE)
  const events = useMemo(() => data.data?.events ?? [], [data.data])
  const shown = useMemo(() => events.filter((e) => PRESETS[preset](e) && (!category || e.category === category) && (!source || e.source === source) && (!type || e.type === type) && (!result || e.result === result)),
    [events, preset, category, source, type, result])
  const options = (pick: (e: TraceEvent) => string | null | undefined) => [...new Set(events.map(pick).filter((x): x is string => !!x))].sort()
  const select = (label: MsgKey, value: string, set: (v: string) => void, values: string[], text: (v: string) => string = (v) => v) => (
    <label>{t(label)}
      <select value={value} onChange={(e) => { set(e.target.value); setLimit(PAGE) }}>
        <option value="">{t('trace.any')}</option>
        {values.map((v) => <option key={v} value={v}>{text(v)}</option>)}
      </select>
    </label>
  )
  const categoryText = (c: string) => t(`trace.cat_${c}` as MsgKey)

  return (
    <div className="trace">
      <div className="btn-row" role="group">
        {(Object.keys(PRESETS) as Preset[]).map((p) => <Button key={p} size="sm" variant={preset === p ? 'primary' : 'secondary'} aria-pressed={preset === p} onClick={() => { setPreset(p); setLimit(PAGE) }}>{t(`trace.preset${p}` as MsgKey)}</Button>)}
      </div>
      <div className="trace-filters">
        {select('trace.filterCategory', category, setCategory, CATEGORIES.filter((c) => events.some((e) => e.category === c)), categoryText)}
        {select('trace.filterSource', source, setSource, options((e) => e.source))}
        {select('trace.filterType', type, setType, options((e) => e.type))}
        {select('trace.filterResult', result, setResult, options((e) => e.result))}
        <label>{t('trace.filterFrom')}<input type="datetime-local" step="1" value={from} onChange={(e) => setFrom(e.target.value)} /></label>
        <label>{t('trace.filterTo')}<input type="datetime-local" step="1" value={to} onChange={(e) => setTo(e.target.value)} /></label>
      </div>
      <Async state={data} empty={{ title: t('trace.empty') }}>
        {(d) => (
          <>
            {d.truncated && <div className="notice notice-warn">{t('trace.truncated')}</div>}
            <details className="trace-ids">
              <summary>{t('trace.ids')}</summary>
              <dl className="kv2">
                {Object.entries(d.identifiers).filter(([, v]) => v.length > 0).map(([k, v]) => <Fragment key={k}><dt className="mono">{k}</dt><dd className="mono trace-wrap">{v.join(', ')}</dd></Fragment>)}
              </dl>
            </details>
            {shown.length === 0 ? <p className="muted pad">{t('trace.empty')}</p> : (
              <div className="table-wrap">
                <table className="grid trace-table">
                  <thead><tr><th>{t('trace.colTime')}</th><th>{t('trace.colSource')}</th><th>{t('trace.colCategory')}</th><th>{t('trace.colEvent')}</th><th>{t('trace.colSummary')}</th><th>{t('trace.colResult')}</th><th>{t('trace.colLink')}</th></tr></thead>
                  <tbody>
                    {shown.slice(0, limit).map((e) => (
                      <Fragment key={e.id}>
                        <tr className={`trace-row trace-${e.level}${open === e.id ? ' open' : ''}`} tabIndex={0} aria-expanded={open === e.id}
                          onClick={() => setOpen(open === e.id ? null : e.id)}
                          onKeyDown={(k) => { if (k.key === 'Enter' || k.key === ' ') { k.preventDefault(); setOpen(open === e.id ? null : e.id) } }}>
                          <td className="nowrap num mono">{preciseTime(e.at)}</td>
                          <td>{e.source}{e.direction && ['WcsToRcs', 'RcsToWcs', 'WcsToPlc', 'PlcToWcs'].includes(e.direction) ? <div className="muted small">{t(`trace.dir${e.direction}` as MsgKey)}</div> : null}</td>
                          <td>{categoryText(e.category)}</td>
                          <td className="mono">{e.type}</td>
                          <td className="trace-wrap">{e.summary}{e.correlation === 'station-time' && <div className="muted small">{t('trace.byTime')}</div>}</td>
                          <td>{e.result ? <Pill tone={e.level === 'error' ? 'bad' : e.level === 'warning' ? 'warn' : 'muted'}>{e.result}</Pill> : <span className="muted">—</span>}</td>
                          <td className="mono small">{[e.legId, e.sessionId, e.transactionId].filter(Boolean).map((x) => x!.slice(0, 8)).join(' · ') || '—'}</td>
                        </tr>
                        {open === e.id && <tr><td colSpan={7}>{isAdmin ? <TraceDetailView id={e.id} /> : <p className="muted">{t('trace.adminOnly')}</p>}</td></tr>}
                      </Fragment>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            {shown.length > limit && <Button size="sm" onClick={() => setLimit(limit + PAGE)}>{t('trace.more', { count: shown.length - limit })}</Button>}
          </>
        )}
      </Async>
    </div>
  )
}

/** The timeline inside a detail panel: loaded only when opened, so the operating screens stay light. */
export function TimelineSection({ kind, id, isAdmin }: { kind: 'orders' | 'tasks'; id: string; isAdmin: boolean }) {
  const t = useT()
  const [open, setOpen] = useState(false)
  return (
    <section className="detail-sec">
      <h3>{t('trace.title')}</h3>
      <Button size="sm" onClick={() => setOpen(!open)} aria-expanded={open}>{open ? t('trace.hide') : t('trace.show')}</Button>
      {open && <ExecutionTimeline key={id} kind={kind} id={id} isAdmin={isAdmin} />}
    </section>
  )
}
