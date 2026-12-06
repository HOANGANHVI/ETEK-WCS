# CR-133 – Trạng thái lệnh "Đã chuyển tuyến" và sửa rút yêu cầu sai

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-06; chọn thêm trạng thái mới "Đã chuyển tuyến" để người dùng không lẫn với Hủy) |
| **Thay đổi một phần** | CR-079 (lệnh nhận được phục vụ bởi lệnh khác), CR-108 (rút yêu cầu) |

## Nguyên nhân (gói chẩn đoán 2026-12-06 10:59, lệnh LVC-4BD5F789)

A2 báo 2 (xin nhận rack Empty). WCS tạo lệnh giao 4bd5f789; cùng lúc lệnh B2 đưa rack Empty (084c226f) đã tạo chặng B2 → A2. Đây là chuyển thẳng rack giữa hai trạm: lệnh giao của A2 phải chờ rồi đóng khi rack thả xong. Thay vào đó, sau 5 giây quy tắc rút yêu cầu (`value != 1`) hủy nó với lý do REQUEST_WITHDRAWN dù A2 vẫn giữ 2. Lịch sử hiện "Đã hủy", gây hiểu nhầm.

## Thay đổi

- Trạng thái mới `OrderState.Redirected` ("Đã chuyển tuyến"), trạng thái cuối. Lệnh giao được phục vụ bởi lệnh khác (`SERVED_BY_OTHER_ORDER`) kết thúc ở trạng thái này, không còn "Hoàn thành".
- Quy tắc rút yêu cầu: lệnh đang chờ chỉ bị hủy khi giá trị của trạm khác loại với yêu cầu đã tạo lệnh (đuôi khóa -1/-2). Lệnh giao của trạm còn giữ 2 không bị hủy.
- Mọi truy vấn "lệnh còn mở" coi `Redirected` là đã kết thúc (giữ rack, giữ chỗ, hàng đợi, chế độ chạy, lưu trữ, chuyển cấu hình).
- Giao diện: bộ lọc lệnh, nhãn "Đã chuyển tuyến", ô tổng hợp ở trang Nhiệm vụ.
- Không migration (trạng thái lưu dạng chuỗi). Lệnh cũ giữ nguyên trạng thái đã ghi.

## Kiểm thử

- Mới: `Cr086RealPlcCycleTests.CR133_*` (lệnh giao đang chờ không bị rút khi trạm còn 2, bị hủy khi trạm về 0). Sửa: `Cr079ReceiveRequestTests` (2 chỗ) kỳ vọng `Redirected`.
- Hồi quy: Cr073, 077, 079, 083, 086, 097, 100, 101, 107, 108, 121, 122. Frontend: tsc, i18n, 13 smoke (504 PASS), vite build; eslint = baseline.

## Rủi ro / rollback

- Báo cáo ngoài WCS lọc theo trạng thái cần biết giá trị mới.
- Rollback: revert commit; lệnh đã ở `Redirected` cần chuyển tay về Completed trước khi quay lại bản cũ.
