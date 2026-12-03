// CR-120: backend reasons shown in the chosen language (no backend, no DOM). Run: node scripts/run-i18n-smoke.mjs reasons-smoke.ts
import { setLang } from '../src/i18n/core.ts'
import { describeReason } from '../src/i18n/reasons.ts'
import { describeFleetError, localizeLog } from '../src/i18n/logCatalog.ts'

const results: string[] = []
const check = (name: string, ok: boolean, info = '') => { results.push(`${ok ? 'PASS' : 'FAIL'} ${name}${ok || !info ? '' : ' — ' + info}`); if (!ok) process.exitCode = 1 }
const same = (name: string, input: string, want: string) => { const got = describeReason(input); check(name, got === want, got) }

setLang('vi')
same('the reported waiting reason of a PH2-01 order',
  'No usable destination - B1: the station has not asked to receive a Full rack; B2: the station has not asked to receive a Full rack; P1: disabled or unknown; P2: disabled or unknown; M5: disabled or unknown',
  'Chưa có đích dùng được - B1: trạm chưa báo cần nhận rack đầy; B2: trạm chưa báo cần nhận rack đầy; P1: đang tắt hoặc không tồn tại; P2: đang tắt hoặc không tồn tại; M5: đang tắt hoặc không tồn tại')
same('a step key and a reason code stay, the sentence is translated',
  's1: EXCHANGE_NO_PARTNER: A3 waits for the opposite rack request of exchange A3A4-D1D2 at D1 or D2; one direction never runs alone.',
  's1: EXCHANGE_NO_PARTNER: A3 chờ yêu cầu chiều ngược lại của nhóm đổi rack A3A4-D1D2 tại D1 hoặc D2; không chiều nào chạy một mình.')
same('a held port with the order that holds it',
  's1: PORT_HELD: No usable destination - A1: port A1 is held by a Station Transaction in HandoverCompleted of order a15c4d2a: confirm that the AMR has left the port',
  's1: PORT_HELD: Chưa có đích dùng được - A1: cổng A1 đang bị giữ bởi Giao dịch tại cổng ở trạng thái HandoverCompleted của lệnh a15c4d2a: hãy xác nhận AMR đã rời cổng')
same('a held port alone', 's1: PORT_HELD: port X1 is held by a Station Transaction in HandoverCompleted: confirm that the AMR has left the port',
  's1: PORT_HELD: cổng X1 đang bị giữ bởi Giao dịch tại cổng ở trạng thái HandoverCompleted: hãy xác nhận AMR đã rời cổng')
same('a queue scope that is not declared', 'SCOPE_UNDETERMINED: no queue ordering scope is declared for the process; nothing is dispatched until an Admin declares it.',
  'SCOPE_UNDETERMINED: quy trình chưa khai báo phạm vi hàng đợi; chưa điều phối cho tới khi Admin khai báo.')
same('an exchange that holds its rack', 'EXCHANGE_WAIT_PARTNER: AMR holds the rack until the rack of D1 has been picked', 'EXCHANGE_WAIT_PARTNER: AMR giữ rack cho tới khi rack tại D1 được lấy đi')
same('waiting behind an older request', 'Waiting behind request x-full (position 1) of queue scope TEST-PH2-05.', 'Chờ sau yêu cầu x-full (vị trí 1) của phạm vi hàng đợi TEST-PH2-05.')
same('a short state reason', 'Process completed', 'Hoàn tất quy trình')
same('a numbered state reason', 'Leg 2 created', 'Đã tạo chặng 2')
same('a nested value is translated too', 'No unreserved Empty rack at D1', 'Không có rack rỗng chưa giữ chỗ tại D1')
same('an unknown sentence stays as it is', 'Something the catalog does not know', 'Something the catalog does not know')
same('a short template does not swallow a composed sentence', 'RECONCILED_CLOSED by admin', 'RECONCILED_CLOSED bởi admin')
check('empty stays empty', describeReason(null) === '' && describeReason('') === '')
same('a real-dispatch configuration problem', 'Process PH2-01 has no taskTyp in Rcs:RealDispatch:Processes.', 'Quy trình PH2-01 chưa có taskTyp trong Rcs:RealDispatch:Processes.')

// the RCS fleet error: the code in words, the English sentence only as the tooltip
const fe = describeFleetError('RCS_NOT_CONFIGURED', 'The RCS connection is not saved or is switched off.')
check('a known RCS error code is shown in words without the English sentence', fe?.text === 'Chưa lưu hoặc chưa bật kết nối RCS (RCS_NOT_CONFIGURED)' && fe?.title === 'The RCS connection is not saved or is switched off.', JSON.stringify(fe))

// a log entry whose values are null: '—', never "{Endpoint}"
const FAILED = 'RCS fleet poll failed: {ErrorCode:l} ({ErrorMessage:l}), endpoint {Endpoint:l}, HTTP {HttpStatus}, RCS code {RcsCode:l}, RCS message {RcsMessage:l}, {DurationMs} ms, request {RequestCode:l}, consecutive failures {ConsecutiveFailures}. {EventCode}'
const log = { category: 'RCS', source: 'Fleet', device: null, event: null, message: 'x', messageTemplate: FAILED,
  detailsJson: JSON.stringify({ ErrorCode: 'RCS_NOT_CONFIGURED', ErrorMessage: 'The RCS connection is not saved or is switched off.', Endpoint: null, HttpStatus: null, RcsCode: null, RcsMessage: null, DurationMs: 0, RequestCode: 'r1', ConsecutiveFailures: 3 }) }
const vi = localizeLog(log).text
check('a log value that is null is shown as a dash (vi)', !/\{\w+(:\w+)?\}/.test(vi) && vi.includes('HTTP —') && vi.includes('Chưa lưu hoặc chưa bật kết nối RCS.'), vi)

setLang('en')
same('English shows the stored text', 'No usable destination - B1: the station has not asked to receive a Full rack', 'No usable destination - B1: the station has not asked to receive a Full rack')
const en = localizeLog(log).text
check('a log value that is null is shown as a dash (en), format suffixes are not left', !/\{\w+(:\w+)?\}/.test(en) && en.includes('endpoint —'), en)

console.log(results.join('\n'))
console.log(`summary: ${results.filter((r) => r.startsWith('PASS')).length} pass, ${results.filter((r) => r.startsWith('FAIL')).length} fail`)
