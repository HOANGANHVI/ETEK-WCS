# CR-130 – Hủy bắt buộc khi RCS từ chối hoặc không trả lời cancelTask

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-06: "nếu rcs báo lỗi khi cancel task thì lệnh này không đc hủy. Như vậy k ổn tốt nhất vẫn nên cho hủy nếu RCS báo lỗi khi hủy lệnh"; chọn "Hủy bắt buộc có xác nhận"). **Đã triển khai trên nhánh `feature/cr-130-force-cancel`, chưa merge** |
| **Thay đổi một phần** | CR-124 (RCS từ chối hoặc không rõ → lệnh giữ nguyên) |

## Thay đổi

- Lần hủy đầu tiên vẫn như CR-124: WCS gửi cancelTask tới RCS. Nếu AMR chưa vào trạm và RCS từ chối hoặc không rõ kết quả, lệnh chưa bị hủy và hộp thoại báo lỗi.
- Sau lỗi đó, hộp thoại có thêm ô xác nhận "Đã kiểm tra trên RCS / hiện trường: AMR không thực hiện task của lệnh này" và nút **"Vẫn hủy trong WCS"**. Nút chỉ bấm được sau khi tích xác nhận và có lý do.
- Hủy bắt buộc (`force = true`): WCS gửi lại cancelTask tới RCS. Nếu RCS vẫn không chấp nhận, WCS hủy lệnh, nhả rack và chỗ giữ, ghi AGV_ / Mission_Feedback = 0 cho trạm đã được báo (CR-107), ghi sự kiện `ORDER_CANCEL_FORCED` và cảnh báo log `RCS_CANCEL_FORCED`. Audit `ROUTING_ORDER_CANCEL` ghi thêm `force`.
- Không đổi: trường hợp AMR đã vào trạm hoặc mang rack (vẫn chuyển Cần đối soát); lệnh đổi rack chỉ được chấp nhận một chiều (Cần đối soát); lệnh mô phỏng; tồn kho; quyền (Operator và Admin, như CR-127).
- API: `POST /api/routing/orders/{id}/cancel` nhận thêm `force` (mặc định false). Không có migration.

## Kiểm thử

- Mới: `Cr086RealPlcCycleTests.CR130_a_forced_cancel_cancels_the_order_in_WCS_although_the_RCS_refuses`. Kiểm tra: RCS từ chối nhưng force thì lệnh Cancelled; cancelTask vẫn được gửi; có ORDER_CANCEL_FORCED; trạm về 0/0; không còn chỗ giữ; tồn kho không đổi.
- Hồi quy: CR-123 / 124 / 126 / 127 (Cr086) và CR-124 (Cr073): 10/10.
- Frontend: tsc, i18n:check, smoke (i18n, ops, reasons) và vite build đạt; eslint = baseline.

## Rủi ro / rollback

- Nếu AMR thực ra vẫn chạy task trên RCS, tồn kho có thể lệch. Rủi ro này được chặn bằng xác nhận bắt buộc của người thao tác, sự kiện và cảnh báo log, và audit.
- Rollback: revert commit.
