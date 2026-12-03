# CR-107 – Xử lý bắt tay PLC giống app test

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "làm giống app test"). **Đã triển khai, đã merge vào `main`** (29bef08, merge 6fd3d58), áp dụng trên máy phát triển 2026-12-03 |
| **Nguồn** | So sánh app test WPF (HandshakeCoordinator) với WCS, 2026-12-03 |

## Phạm vi (6 mục chủ dự án chọn)

1. **Xóa tín hiệu sau chu trình**: sau `PLC_MissionCompleted = 2` của một trạm, WCS ghi `AGV_ = 0` và `Mission_Feedback = 0` tại trạm đó.
2. **PLC báo lỗi**:
   - `10` trên `PLC_MissionRequest` / `PLC_ReaddyTranfer` / `PLC_MissionCompleted` khi trạm có bước đang chạy → khóa trạm: `AGV_ = 0`, `Mission_Feedback = 10`, chờ Admin reset.
   - `PLC_MissionCompleted = 1` trước khi cho AMR vào → `cancelTask` tới RCS, ghi 0 / 0, lệnh bị hủy (chưa lấy kệ) hoặc chuyển đối soát.
   - `PLC_MissionCompleted = 1` khi AMR đang trong trạm → khóa trạm 0 / 10 kèm cảnh báo an toàn; không tự hủy Task.
   - `PLC_MissionCompleted = 1` sau khi AMR đã ra (đánh giá PLC lỗi) → 0 / 0 (không ghi 10), không cập nhật tồn kho, lệnh chuyển đối soát vị trí kệ.
3. **Mất yêu cầu giữa chừng**: trước khi cho AMR vào, nếu trạm đổi `PLC_MissionRequest` khác giá trị đã tạo bước (1 tại trạm lấy, 2 tại trạm nhận) → bước tạm dừng (`Paused`), AMR không được cho vào; người vận hành chọn *Tiếp tục* hoặc *Hủy lệnh* (cancelTask + 0 / 0).
4. **Bằng chứng AMR đã ra**: thiếu callback "ra" cuối cùng, nếu RCS báo Task trạng thái 9 (hoàn tất) ít nhất 5 giây sau khi cho phép thả → coi là AMR đã ra (sự kiện `RCS_PLAN_LEFT_BY_STATUS`).
5. **Cảnh báo chờ lâu**: chờ AMR quá 30 s, chờ PLC (cho phép / hoàn tất) quá 10 s → một cảnh báo cho mỗi bước (`WAIT_TIMEOUT_WARNING`), hiện trong bảng *Cần xử lý*. Chỉ cảnh báo, không hủy.
6. **Chế độ Trigger thủ công** (ô chọn trong *Cấu hình dùng chung*): yêu cầu PLC không tự tạo Task (người vận hành bấm *Tạo lệnh* ở danh sách chờ); khi PLC cho phép, AMR chỉ vào sau khi người vận hành bấm *Trigger*.

## Thay đổi

- Backend: `LegTriggerStage` thêm `AwaitManualTrigger`, `Paused` (lưu dạng chuỗi, **không cần migration**); `RcsPlanHandshake` (xóa 0/0, lỗi PLC, hủy/reset, tạm dừng, thoát theo trạng thái RCS, cảnh báo, danh sách cần xử lý, nút trigger/continue/cancel/reset); `RealPlcCycle` (gọi các bước trên, chặn tạo Task ở chế độ thủ công, quy tắc Mission_Feedback mới, không hủy giá trị 0 của lệnh đã kết thúc); `RouteEngine.AbortPlannedAsync`; `PlanRuntimeMemory`; cấu hình `RouteEngine:AgvWaitWarningSeconds` (30), `PlcWaitWarningSeconds` (10), `ExitByStatusSeconds` (5).
- API: `GET /api/rcs-plans/attention`; `POST /api/rcs-plans/legs/{legId}/{phase}/{trigger|continue|cancel|reset}` (Admin, cần lý do). `RcsPlanDefinition.ManualTrigger` (JSON, mặc định false).
- Giao diện: bảng *Cần xử lý* và cảnh báo an toàn trên trang Kế hoạch RCS; ô *Chế độ Trigger thủ công*; dòng *Chờ tạo lệnh* với nút *Tạo lệnh*; nút và nhãn bước mới trong tiến trình chặng.

## Không đổi

- PER_AGV, BP-04, quyền sở hữu tồn kho của WCS, A3/A4–D1/D2 (CR-073), không bind kệ. Không ghi tồn kho khi PLC báo lỗi.
- Bộ bảo vệ ghi PLC (CR-044), danh sách cho phép, chế độ chỉ đọc vẫn áp dụng: các giá trị 0 / 10 đi qua cùng đường ghi có bảo vệ.
- Chế độ mô phỏng PLC: không có thanh ghi Mission_Feedback nên không ghi; các lỗi PLC mới chỉ áp dụng cho PLC thật.

## Kiểm thử

Ngày 2026-12-03 (mock RCS, PLC trong bộ nhớ, không gửi gì tới RCS/AGV/PLC thật): `Cr086RealPlcCycleTests` 29/29 đạt (9 test mới cho 6 mục, 2 test cũ chỉnh theo hành vi xóa 0/0); giao diện build, i18n và 10 bộ test giao diện đạt.

## Rủi ro / còn mở

- Hành vi trên PLC thật (thứ tự PLC tự xóa tín hiệu, độ trễ ghi 0) cần thử tại hiện trường ở chế độ Shadow trước.
- Trí nhớ "đã cho tiếp tục" và "đã cảnh báo" nằm trong bộ nhớ: sau khi khởi động lại, một cảnh báo có thể lặp lại một lần.
- Chưa làm: chế độ ghép cặp (hai trạm cùng yêu cầu), bỏ taskSeq.
