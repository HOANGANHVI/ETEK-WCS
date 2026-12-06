# CR-135 – Vòng đời yêu cầu của trạm: hoãn thay vì bỏ, tự tạo lại lệnh lỗi, dọn giá trị cũ khi khởi động / nối lại

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-06: "Đề xuất 1 và 2 / Đề xuất 3 / làm 3 đề xuất này trước được chứ") |
| **Nguồn** | Đối chiếu code tham khảo WCS-Test-main (xử lý ngoại lệ, vận hành khi mở phần mềm / mất kết nối) |
| **Mục tiêu** | Giảm thao tác của OP; giảm lệnh trùng và lệnh không được tạo |
| **Thay đổi** | CR-101 (bounce), CR-123 (tạo lại lệnh), CR-107 (xóa AGV_/Feedback) – chỉ phần ghi bên dưới |

## 1. Yêu cầu bị coi là "nảy tín hiệu" không còn bị bỏ vĩnh viễn
- Trước: yêu cầu nâng lên lại trong `RequestRepeatSeconds` (5 s) bị `Ignore` mãi mãi (`REQUEST_BOUNCE`), dù trạm vẫn giữ giá trị.
- Sau: yêu cầu chờ (ghi chú `REQUEST_BOUNCE_DEFERRED`, chưa xử lý). Hết thời gian chống nảy, chu kỳ xét nó như mọi yêu cầu (kể cả bị `STATION_REQUEST_OPEN` hoặc `STATION_REQUEST_DEFERRED` theo luật cũ). Tín hiệu về 0 thì yêu cầu hủy (đúng nghĩa nảy). Không tạo lệnh trùng: luật một lệnh mở mỗi trạm và loại yêu cầu giữ nguyên.

## 2. Tự tạo lại lệnh lỗi (giới hạn)
- Điều kiện: lệnh tạo từ PLC_MissionRequest **kết thúc `Failed`** (không phải `Cancelled`: người đã hủy), chưa pick rack (`RacksHeld = false`), trạm vẫn giữ **đúng giá trị** (điều kiện CR-101), chạy thật (không Shadow), không ở Trigger thủ công.
- Chờ `AutoRecreateDelaySeconds` (30 s) sau khi lệnh lỗi; tối đa `AutoRecreateMax` (2) lần cho mỗi yêu cầu đang đứng; `0` = tắt. Bộ đếm nằm trong bộ nhớ (khởi động lại cho thêm phần cho phép); xóa khi tín hiệu về 0 hoặc lệnh hoàn tất.
- Quá giới hạn: trạm vẫn nằm ở danh sách chờ người của CR-101/CR-123.
- Ghi: `RoutingEvent ORDER_AUTO_RECREATED`, PLC event `PLAN_REQUEST_AUTO_RECREATED`.

## 3. Dọn giá trị cũ khi khởi động / nối lại PLC
- Khi WCS khởi động, hoặc khi trạm đọc lại được sau lúc mất kết nối: trạm **sạch** (không có bước RCS đang mở, không lệnh mở của trạm, không lệnh ghi chờ) mà `AGV_RequestTranfer` / `Mission_Feedback` còn giá trị ≠ 0 thì WCS ghi 0 qua hàng đợi ghi có kiểm soát (`PlcWriteRecord`, `OrderId = Guid.Empty`). Mỗi lần khởi động / nối lại chỉ xét một lần.
- Trạm đang giữa bước hoặc lệnh: không ghi, chỉ log `PLAN_SWEEP_SKIPPED` cho người kiểm tra.
- Tùy chọn `ClearStaleOutputs` (mặc định bật).
- Không đổi quy tắc ghi PLC: vẫn cần hai khóa ghi, điểm WCS→PLC có địa chỉ và Admin duyệt ghi; WCS không ghi thanh ghi PLC→WCS. Không tự nhận yêu cầu đang đứng sẵn khi khởi động (CR-086: giá trị có trước không được chấp nhận).

## Phạm vi
Backend: `RealPlcCycle` (Application, Domain), `PlcActivationState`, `RcsPlanService.AutoRecreateAsync`, `RouteEngineOptions`. Frontend: chuỗi i18n. Không migration, không đổi API.

## Kiểm thử
`Cr086RealPlcCycleTests`: 4 test mới CR135 + test bounce cập nhật; hồi quy Cr073/077/079/083/086/097/100/101/107/108/121/122 đạt (80/80). tsc, i18n:check đạt.

## Rủi ro / rollback
Tự tạo lại có thể tạo lệnh khi nguyên nhân lỗi còn đó: giới hạn 2 lần, cách 30 s; `AutoRecreateMax = 0` tắt. Dọn khi khởi động chỉ ghi 0 cho trạm sạch. Rollback: revert commit hoặc đặt hai tùy chọn về 0 / false.
