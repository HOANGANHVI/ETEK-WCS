import type { FleetView } from '../../api/fleetTypes'
import type { SystemHealth } from '../../api/types'
import { Pill, InfoTip } from '../../components/ui'
import { linkText, rcsView } from '../../components/linkStatus'
import { useT, type MsgKey } from '../../i18n'
import { formatDateTime } from '../../i18n/format'
import { describeFleetError } from '../../i18n/logCatalog'
import type { Gate } from '../../lib/opsConsole'
import { reportedAmrs } from '../../lib/fleetModel'
import { describeStatus } from '../../lib/rcsStatus'

interface Props { health: SystemHealth | null; fleet: FleetView | null; loadFailed: boolean; gate: Gate }

/**
 * Overview of the RCS link and the fleet. It shows exactly what the shared fleet / health data say (the same data and the same `rcsView` rule as the header and the AMR page):
 * the link is never "Connected" because of the integration mode, simulated data is labelled, and old / missing data is said to be old / missing.
 */
export function ConnectionStrip({ health, fleet, loadFailed, gate }: Props) {
  const t = useT()
  const link = rcsView(fleet, loadFailed)
  const guard = health?.integration.rcs
  const never = t('ops.connNever')
  const amrs = reportedAmrs(fleet)   // CR-109: the AMRs of the last RCS answer
  const active = amrs.filter((a) => a.activeTaskId !== null).length
  return (
    <section className="panel ops-conn" aria-label={t('ops.connTitle')}>
      <h2>{t('ops.connTitle')}{fleet && <InfoTip text={t('ops.connFreshRule', { n: fleet.staleAfterSeconds })} />}</h2>
      {loadFailed && !fleet && !health && <div className="notice notice-bad" role="alert">{t('ops.connLoadFailed')}</div>}
      <dl className="ops-grid">
        <div className="ops-cell"><dt>{t('ops.connRcsLink')}</dt><dd><Pill tone={link.tone}>{linkText(t, link.text)}</Pill></dd></div>
        <div className="ops-cell"><dt>{t('ops.connGuard')}</dt><dd>{guard === undefined ? t('ops.guardUnknown') : guard.dispatchAllowed ? <Pill tone="ok">{t('ops.guardAllowed')}</Pill> : <Pill tone="bad">{t('ops.guardRefused', { code: guard.code })}</Pill>}</dd></div>
        <div className="ops-cell"><dt>{t('ops.connFleetSource')}</dt><dd>{fleet ? <Pill tone={fleet.source === 'Real' && !fleet.simulatedData ? 'ok' : 'warn'}>{fleet.source === 'Real' ? t('ops.sourceReal') : t('ops.sourceSimulator')}</Pill> : t('ops.noValue')}</dd></div>
        <div className="ops-cell"><dt>{t('ops.connDispatchMode')}</dt><dd>{fleet?.dispatchMode ? t(`ops.amrChoice_${fleet.dispatchMode}` as MsgKey) : t('ops.noValue')}</dd></div>
        <div className="ops-cell"><dt>AMR</dt><dd>{fleet ? `${amrs.length} · ${fleet.freshCount} / ${amrs.length} ${t('ops.connFresh')} · ${active} ${t('ops.connActive')}` : t('ops.noValue')}</dd></div>
        <div className="ops-cell"><dt>{t('ops.connIntegration')}</dt><dd>{health ? health.integration.mode : t('ops.noValue')}</dd></div>
        <div className="ops-cell"><dt>{t('ops.connLastSuccess')}</dt><dd>{fleet?.lastSuccessAt ? formatDateTime(fleet.lastSuccessAt) : never}</dd></div>
        <div className="ops-cell"><dt>{t('ops.connLastAttempt')}</dt><dd>{fleet?.lastAttemptAt ? formatDateTime(fleet.lastAttemptAt) : never}</dd></div>
        {fleet && fleet.consecutiveFailures > 0 && <div className="ops-cell"><dt>{t('ops.connFailures')}</dt><dd>{fleet.consecutiveFailures}</dd></div>}
        {fleet?.lastErrorCode && <div className="ops-cell ops-cell-wide"><dt>{t('ops.connLastError')}</dt><dd title={fleet.lastErrorMessage ?? undefined}>{describeFleetError(fleet.lastErrorCode, fleet.lastErrorMessage)?.text}</dd></div>}
      </dl>
      {fleet?.simulatedData && <div className="notice notice-warn" role="note">{t('ops.simulatedData')}</div>}
      {amrs.length > 0 && (
        <ul className="ops-amrs">
          {amrs.map((a) => (
            <li key={a.robotCode}>
              <strong>{a.robotCode}</strong> · <span title={a.status ? describeStatus(a.status, t)?.title : undefined}>{a.status ? describeStatus(a.status, t)?.text ?? a.status : t('ops.noValue')}</span> · <Pill tone={a.state === 'Fresh' ? 'ok' : 'warn'}>{t(`ops.amr_${a.state}` as MsgKey)}</Pill>
              {a.activeTaskId && <span className="muted"> · {a.activeTaskState ?? ''}</span>}
            </li>
          ))}
        </ul>
      )}
      <GateNotice gate={gate} />
    </section>
  )
}

export function GateNotice({ gate }: { gate: Gate }) {
  const t = useT()
  return (
    <div className={`notice ${gate.allowed ? 'notice-ok' : 'notice-bad'}`} role="status" data-gate={gate.allowed ? 'open' : 'blocked'}>
      {gate.allowed ? t('ops.gateOk') : t('ops.gateBlocked')}
      {!gate.allowed && <ul>{gate.blockers.map((b) => <li key={b}>{t(`ops.block_${b}` as MsgKey)}</li>)}</ul>}
      {gate.warnings.length > 0 && <ul>{gate.warnings.map((w) => <li key={w} className="muted">{t(`ops.warn_${w}` as MsgKey)}</li>)}</ul>}
    </div>
  )
}
