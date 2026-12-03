# CR-124 – Hủy lệnh đồng bộ WCS → RCS

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "cần đồng bộ hủy task trên WCS và cũng sẽ hủy task trên RCS"; "Duyệt CR-124"; "Chiều ngược lại, chưa xem xét ở đây"). **Đã triển khai trên nhánh `feature/cr-124-cancel-with-rcs`, chưa merge** |
| **Phạm vi** | Chỉ chiều WCS → RCS (nút "Hủy lệnh" của Admin). Chiều RCS → WCS và việc chặn xác nhận lấy/thả thủ công: ngoài phạm vi |

## Vấn đề

- Log hiện trường 2026-12-03: lệnh bị hủy trên WCS nhưng task trên RCS vẫn chạy (hoặc ngược lại), AMR tới trạm khi WCS không còn lệnh.

## Thay đổi

- `POST /api/routing/orders/{id}/cancel` (trang Điều phối và trang Vận hành, Admin) gọi `RcsPlanHandshake.CancelOrderAsync`:
  - Lệnh chưa có task RCS, hoặc lệnh chế độ Simulator: hủy trong WCS như trước (`RouteEngine.CancelAsync`).
  - Lệnh Real có task RCS: gửi `cancelTask` trước, mỗi task một lần (lệnh đổi rack: cả hai chiều).
  - AMR chưa được cho vào trạm và không mang rack: RCS chấp nhận mọi cancelTask → hủy lệnh, nhả rack/chỗ giữ, trạm đã được báo nhận AGV_ = 0 / Mission_Feedback = 0 (như CR-107). RCS từ chối / không rõ → **không** hủy trên WCS, sự kiện `ORDER_CANCEL_REFUSED`, lỗi `RCS_CANCEL_NOT_ACCEPTED`.
  - AMR đã được cho vào trạm (đã gửi continueTask), đã xác nhận lấy rack hoặc rack trên AMR: gửi cancelTask rồi lệnh chuyển **Cần đối soát** (ReconciliationRequired).
  - Lệnh đổi rack chỉ hủy được một chiều (RCS chấp nhận một task, từ chối task kia): cả hai chiều chuyển Cần đối soát (đề xuất kỹ thuật – nguồn không quy định; một người kiểm tra).
- Mới: `IRouteEngine.EndAfterRcsCancelAsync` (kết thúc nhóm lệnh trong một giao dịch). `RouteEngine.CancelAsync` giữ nguyên.
- Frontend: nội dung hộp thoại hủy lệnh mô tả hành vi mới; bản dịch lỗi / nhật ký / câu sự kiện.
- Không migration. API giữ nguyên đường dẫn và dữ liệu vào/ra; có thêm mã lỗi `RCS_CANCEL_NOT_ACCEPTED`.

## Kiểm thử

- Mới: `Cr086RealPlcCycleTests.CR124_*` (chấp nhận → Cancelled, trạm 0/0, không đổi tồn kho; RCS từ chối → lệnh giữ nguyên, thử lại được; AMR đã vào trạm → Cần đối soát), `Cr073RackExchangeTests.CR124_cancelling_an_exchange_*` (hai cancelTask, cả hai chiều hủy).
- Nhóm CR-107 / Cr073 / Cr121 / Cr010MultiLeg: 40/40. Nhóm Routing / Cr010Api / Cr041 / Cr042 / Cr086 / AuthIntegration: 110/111, lỗi còn lại thuộc baseline.
- Frontend: i18n:check, tsc, smoke (i18n, reasons, ops) đạt; eslint = baseline.

## Rủi ro / rollback

- RCS thật trả lời cancelTask khác mock (ví dụ mã lỗi khi task đã kết thúc): lệnh không bị hủy, Admin xem lỗi rồi xử lý trên RCS.
- Rollback: revert commit (endpoint quay về `RouteEngine.CancelAsync`).
