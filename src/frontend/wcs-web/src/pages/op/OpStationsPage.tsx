import { QueueAlerts } from '../../components/QueueAlerts'
import { PageHeader } from '../../components/ui'
import { useT } from '../../i18n'
import { StationBoard } from '../ops/StationBoard'

/** CR-156: the PLC stations (tiles with the same reset / cancel button as the operations console) and the queue alerts. Only the existing components. */
export function OpStationsPage() {
  const t = useT()
  return (
    <>
      <PageHeader title={t('op.stationsTitle')} />
      <StationBoard />
      <QueueAlerts />
    </>
  )
}
