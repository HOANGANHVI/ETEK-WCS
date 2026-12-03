import { useState } from 'react'
import { api } from '../api/client'
import { Button } from '../components/ui'
import { Modal } from '../components/Modal'
import { useT } from '../i18n'
import { describeError } from '../i18n/vi'
import { Field } from './config/FormKit'

/** CR-114: one task or transport order the Admin moves to the history or back. */
export interface HistoryItem { kind: 'task' | 'order'; id: string; code: string }

/**
 * CR-114: moves finished items to the history (or back), one request per item. The server refuses an item that is not finished, needs reconciliation or holds a rack;
 * those are listed with their reason and the others still go. Nothing is deleted.
 */
export function HistoryDialog({ mode, items, onClose, onDone }: { mode: 'archive' | 'restore'; items: HistoryItem[]; onClose: () => void; onDone: () => void }) {
  const t = useT()
  const [reason, setReason] = useState('')
  const [busy, setBusy] = useState(false)
  const [failed, setFailed] = useState<{ code: string; message: string }[]>([])
  const n = items.length

  const run = async () => {
    setBusy(true); setFailed([])
    const errors: { code: string; message: string }[] = []
    for (const item of items) {
      try {
        if (mode === 'archive') await (item.kind === 'task' ? api.archiveTask(item.id, reason.trim()) : api.archiveOrder(item.id, reason.trim()))
        else await (item.kind === 'task' ? api.restoreTask(item.id) : api.restoreOrder(item.id))
      } catch (e) { errors.push({ code: item.code, message: describeError(e) }) }
    }
    setBusy(false)
    onDone()
    if (errors.length === 0) onClose()
    else setFailed(errors)
  }

  return (
    <Modal title={t(mode === 'archive' ? 'tasks.archiveTitle' : 'tasks.restoreTitle', { n })} onClose={onClose} footer={<>
      <Button onClick={onClose}>{t('tasks.skip')}</Button>
      <Button variant={mode === 'archive' ? 'danger' : 'primary'} disabled={busy || n === 0 || failed.length > 0} onClick={() => void run()}>
        {t(mode === 'archive' ? 'tasks.archiveConfirm' : 'tasks.restoreConfirm')}
      </Button>
    </>}>
      {failed.length > 0 && (
        <div className="notice notice-bad" role="alert">
          {t('tasks.historyFailed', { n: failed.length })}
          <ul className="history-failed">{failed.map((f) => <li key={f.code}><span className="mono">{f.code}</span>: {f.message}</li>)}</ul>
        </div>
      )}
      <p className="dialog-hint">{t(mode === 'archive' ? 'tasks.archiveBody' : 'tasks.restoreBody')}</p>
      <p className="muted small mono">{items.slice(0, 12).map((i) => i.code).join(', ')}{n > 12 ? ` … (+${n - 12})` : ''}</p>
      {mode === 'archive' && (
        <Field label={t('tasks.archiveReason')}>
          <input value={reason} maxLength={500} onChange={(e) => setReason(e.target.value)} />
        </Field>
      )}
    </Modal>
  )
}
