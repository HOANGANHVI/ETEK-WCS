import { useMemo, useState } from 'react'
import type { SupportFinding, SupportReport } from '../api/supportTypes'
import { api } from '../api/client'
import { Button, ErrorState, PageHeader, Panel, Pill } from '../components/ui'
import { formatDateTime } from '../i18n/format'
import { describeError } from '../i18n/vi'
import { useT } from '../i18n'
import { ADVICE_IMAGES, SUPPORT_IMAGES } from './support/supportImages'
import { adviceForCode, GROUP_LABEL, SUPPORT_ADVICE, type SupportAdvice, type SupportGroup } from './support/supportCatalog'

const TONE = { Ok: 'ok', Warning: 'warn', Error: 'bad' } as const
const EVIDENCE_VALUE: Record<string, string> = { Disconnected: 'Mất kết nối', Connected: 'Đã kết nối', NeedsConfiguration: 'Thiếu cấu hình', Disabled: 'Đang tắt', Failing: 'Lỗi', Blocked: 'Bị chặn', AgvAssigned: 'Đã gán AMR', Waiting: 'Đang chờ', true: 'Có', false: 'Không', Simulator: 'Mô phỏng', Real: 'Thật' }
const EVIDENCE_LABEL: Record<string, string> = {
  connected: 'Kết nối', stale: 'Quá hạn', hasError: 'Có lỗi', mode: 'Chế độ', code: 'Mã', connection: 'Kết nối', errorCode: 'Mã lỗi gần nhất', amrs: 'Số AMR', fresh: 'AMR còn mới',
  state: 'Trạng thái', missing: 'Tham số thiếu', heartbeat: 'HeartBit', battery: 'Pin', count: 'Số lượng', minutes: 'Phút', count24h: 'Trong 24 giờ', topCode: 'Mã lỗi nhiều nhất', order: 'Mã lệnh (8 ký tự đầu)',
}

function Steps({ title, items }: { title: string; items: string[] }) {
  if (items.length === 0) return null
  return <div className="support-block"><h4>{title}</h4><ul>{items.map((x) => <li key={x}>{x}</li>)}</ul></div>
}

function Advice({ advice, report, onCheck, busy }: { advice: SupportAdvice; report: SupportReport | null; onCheck: () => void; busy: boolean }) {
  const t = useT()
  const related = report?.findings.filter((f) => advice.codes.includes(f.code)) ?? []
  return (
    <div className="support-advice" id="support-advice">
      <h3>{advice.title}</h3>
      <p className="support-meaning"><b>{t('support.meaning')}:</b> {advice.meaning}</p>
      <Figures adviceId={advice.id} />
      {advice.area && <Button size="sm" onClick={onCheck} disabled={busy}>{busy ? t('support.running') : t('support.checkThis')}</Button>}
      {report && advice.area && (
        <div className="support-block">
          <h4>{t('support.related')}</h4>
          {related.length === 0 ? <p className="muted">{t('support.relatedNone')}</p> : related.map((f) => <FindingLine key={f.code + (f.subject ?? '')} f={f} />)}
        </div>
      )}
      <Steps title={t('support.causes')} items={advice.causes} />
      <Steps title={t('support.checks')} items={advice.checks} />
      <Steps title={t('support.fixes')} items={advice.fixes} />
      <Steps title={t('support.doNot')} items={advice.doNot} />
      <div className="support-block"><h4>{t('support.escalate')}</h4><p>{advice.escalate}</p></div>
      <p className="muted support-foot">{t('support.guide')}: {advice.guide}. {t('support.suggestion')} {t('support.viOnly')}</p>
    </div>
  )
}

function FindingLine({ f }: { f: SupportFinding }) {
  const t = useT()
  const sev = f.severity === 'Error' ? t('support.sevError') : t('support.sevWarning')
  return (
    <div className="support-finding">
      <Pill tone={TONE[f.severity]}>{sev}</Pill>
      <strong>{f.subject ?? f.area}</strong>
      <span className="muted support-evidence">{Object.entries(f.evidence).map(([k, v]) => `${EVIDENCE_LABEL[k] ?? k}: ${EVIDENCE_VALUE[v] ?? v}`).join(' · ')}</span>
    </div>
  )
}

/** CR-139: operator support. The diagnosis only READS state already held by the system; the advice is text for a person. Admin and Operator. */
export function SupportPage() {
  const t = useT()
  const [report, setReport] = useState<SupportReport | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [selected, setSelected] = useState<string | null>(null)

  async function run(area?: string) {
    setBusy(true); setError(null)
    try {
      const r = await api.supportDiagnose(area)
      // A targeted run only knows its own area: keep the other results of the last full run.
      setReport((prev) => (area && prev ? { ...r, overall: r.overall, checks: [...prev.checks.filter((c) => !r.checks.some((n) => n.area === c.area)), ...r.checks], findings: [...prev.findings.filter((f) => !r.checks.some((n) => n.area === f.area)), ...r.findings] } : r))
    } catch (e) { setError(describeError(e)) } finally { setBusy(false) }
  }

  const groups = useMemo(() => (Object.keys(GROUP_LABEL) as SupportGroup[]).map((g) => ({ g, items: SUPPORT_ADVICE.filter((a) => a.group === g) })), [])
  const advice = SUPPORT_ADVICE.find((a) => a.id === selected) ?? null
  const overallText = report ? { Ok: t('support.overallOk'), Warning: t('support.overallWarning'), Error: t('support.overallError') }[report.overall] : ''

  return (
    <>
      <PageHeader title={t('support.title')} description={t('support.subtitle')}
        actions={<Button variant="primary" onClick={() => void run()} disabled={busy}>{busy && !selected ? t('support.running') : t('support.runAll')}</Button>} />
      {error && <ErrorState message={error} onRetry={() => void run()} />}
      <Panel title={t('support.checksTitle')} subtitle={report ? t('support.lastRun', { time: formatDateTime(report.at) }) : undefined}>
        {!report ? <p className="muted">{t('support.notRun')}</p> : (
          <>
            <p><Pill tone={TONE[report.overall]}>{overallText}</Pill></p>
            <div className="support-checks">
              {report.checks.map((c) => <div key={c.area} className="support-check"><Pill tone={TONE[c.status]}>{c.status === 'Ok' ? t('support.sevOk') : c.status === 'Error' ? t('support.sevError') : t('support.sevWarning')}</Pill><span>{c.title}</span></div>)}
            </div>
            <h4>{t('support.findingsTitle')}</h4>
            {report.findings.length === 0 ? <p className="muted">{t('support.noFindings')}</p> : report.findings.map((f) => {
              const a = adviceForCode(f.code)
              return (
                <div key={f.code + (f.subject ?? '')} className="support-finding-row">
                  <FindingLine f={f} />
                  {a ? <Button size="sm" variant="ghost" onClick={() => { setSelected(a.id); setTimeout(() => document.getElementById('support-advice')?.scrollIntoView({ behavior: 'smooth', block: 'start' }), 50) }}>{t('support.adviceTitle')} →</Button> : <span className="muted">{t('support.unknownFinding')}</span>}
                </div>
              )
            })}
          </>
        )}
      </Panel>
      <div className="support-grid">
        <Panel title={t('support.pickTitle')} subtitle={t('support.pickHint')}>
          {groups.map(({ g, items }) => (
            <div key={g} className="support-group">
              <div className="support-group-title">{GROUP_LABEL[g]}</div>
              {items.map((a) => (
                <button key={a.id} type="button" className={`support-item${selected === a.id ? ' selected' : ''}`} aria-pressed={selected === a.id} onClick={() => setSelected(a.id)}>{a.title}</button>
              ))}
            </div>
          ))}
        </Panel>
        <Panel title={t('support.adviceTitle')} className="support-advice-panel">
          {advice ? <Advice advice={advice} report={report} busy={busy} onCheck={() => void run(advice.area)} /> : <p className="muted">{t('support.adviceEmpty')}</p>}
        </Panel>
      </div>
    </>
  )
}

/** Real screenshots of the screens the advice refers to. A click opens the picture full size in a new tab. */
function Figures({ adviceId }: { adviceId: string }) {
  const t = useT()
  const ids = ADVICE_IMAGES[adviceId] ?? []
  if (ids.length === 0) return null
  return (
    <div className="support-block">
      <h4>{t('support.figures')}</h4>
      <div className="support-figures">
        {ids.map((id) => {
          const img = SUPPORT_IMAGES[id]
          if (!img) return null
          return (
            <figure key={id} className="support-figure">
              <a href={img.src} target="_blank" rel="noreferrer" title={t('support.openImage')}><img src={img.src} alt={img.caption} loading="lazy" /></a>
              <figcaption>{img.caption}</figcaption>
            </figure>
          )
        })}
      </div>
    </div>
  )
}
