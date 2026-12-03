import { useCallback, useMemo } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../../api/client'
import type { Process } from '../../api/routingTypes'
import { Async, Panel, Pill } from '../../components/ui'
import { useApi } from '../../hooks/useApi'
import { useT } from '../../i18n'
import { processName } from '../../i18n/processNames'
import { RACK_KIND_VI } from '../../i18n/vi'
import { REQUEST_TYPE_LABEL } from '../../i18n/routing'

/**
 * CR-115: the processes that are really deployed (Phase 2, the process module), instead of the retired Phase 1 flows. Read only; every row leads to the process page,
 * where the versions, readiness and steps are managed.
 */
export function DeployedProcessesPanel() {
  const t = useT()
  const list = useApi(useCallback(() => api.processes(), []))
  const sorted = useMemo(() => [...(list.data ?? [])].sort((a, b) => a.code.localeCompare(b.code, undefined, { numeric: true })), [list.data])
  const published = sorted.filter((p) => p.enabled && p.publishedVersion !== null).length
  return (
    <Panel title={t('config.flowsPanel')} subtitle={list.data ? t('config.procSub', { n: published, total: sorted.length }) : undefined} flush
      actions={<Link to="/processes">{t('config.procOpenAll')}</Link>}>
      <Async state={list} isEmpty={(d) => d.length === 0} empty={{ title: t('config.procNone') }}>
        {() => (
          <div className="table-wrap">
            <table className="grid">
              <thead><tr>
                <th>{t('config.flowCol')}</th><th>{t('config.procType')}</th><th>{t('config.flowRack')}</th><th>{t('config.flowStations')}</th>
                <th>{t('config.procVersion')}</th><th>{t('config.procReadiness')}</th><th>{t('config.procState')}</th><th></th>
              </tr></thead>
              <tbody>{sorted.map((p) => <ProcessRow key={p.id} p={p} />)}</tbody>
            </table>
          </div>
        )}
      </Async>
    </Panel>
  )
}

function ProcessRow({ p }: { p: Process }) {
  const t = useT()
  const live = p.versions.find((v) => v.number === p.publishedVersion)
  const ready = live?.readiness === 'Ready'
  const state = p.reviewBlocked ? <Pill tone="warn">{t('config.procReview')}</Pill>
    : !p.enabled ? <Pill tone="muted">{t('config.procOff')}</Pill>
    : p.publishedVersion === null ? <Pill tone="muted">{t('config.procNotPublished')}</Pill>
    : <Pill tone="ok">{t('config.procDeployed')}</Pill>
  return (
    <tr data-process={p.code}>
      <td><strong>{p.code}</strong> <span className="muted">{processName(p.code, p.name)}</span></td>
      <td>{REQUEST_TYPE_LABEL[p.requestType as keyof typeof REQUEST_TYPE_LABEL] ?? p.requestType}</td>
      <td>{(RACK_KIND_VI[p.rackKind as keyof typeof RACK_KIND_VI] ?? p.rackKind).replace(/^./, (c: string) => c.toUpperCase())}</td>
      <td>{p.triggerLocationCodes.join(', ') || '—'}</td>
      <td className="num">{p.publishedVersion !== null ? `v${p.publishedVersion}` : '—'}</td>
      <td>{live ? (ready ? <Pill tone="ok">{t('config.procReady')}</Pill> : <Pill tone="warn">{t('config.procNotReady')}</Pill>) : '—'}</td>
      <td>{state}</td>
      <td className="nowrap"><Link to={`/processes?id=${p.id}`}>{t('config.procOpen')}</Link></td>
    </tr>
  )
}
