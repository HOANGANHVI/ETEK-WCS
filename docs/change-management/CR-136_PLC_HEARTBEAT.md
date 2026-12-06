# CR-136 – Heartbeat (HeartBit) gửi tới PLC, có bật / tắt theo từng PLC

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-06: "xem cách làm tín hiệu heartbit cho các PLC, và dùng đúng bảng MAP IO… bổ sung tính năng Enable và disable heartbit, do có PLC tôi đã lập trình heart bit và có PLC thì chưa") |
| **Nguồn** | Bảng IO map `AGV_PLC Interface_List_22_11_2026.xlsx` (tín hiệu PLC-level `HeartBit`, SW→PLC, `M9200`, on/off chu kỳ 1 s, "timeout 10 s"); code tham khảo WCS-Test-main (đảo bit mỗi 1 s) |
| **Thay đổi** | CR-046 / CR-086: `HeartBit` từng nằm trong danh sách tín hiệu không được ghi ra PLC thật. Bây giờ có một đường ghi **riêng, hẹp** cho đúng tín hiệu này (xem dưới); danh sách `UnconfirmedSignals` của các điểm trạm giữ nguyên |

## Hành vi
- Mỗi PLC có công tắc **Heartbeat** (Admin), mặc định **tắt**. Bật = chương trình của PLC đó nhận HeartBit. Lưu trong `plc_connections.HeartbeatEnabled` (migration `AddPlcHeartbeat`, cột bool, mặc định false).
- Khi bật và liên kết PLC đang nối: worker của PLC đó đảo bit **mỗi 1 giây** (`PlcWorker.HeartbeatAsync`, cùng kết nối duy nhất nên không chồng với đọc/ghi khác). Địa chỉ lấy từ IO map (`plcSignals` của catalog: `M9200` cho 4 PLC), không cứng trong code. Không dùng dòng `Spare`.
- Bật / tắt có hiệu lực ngay, không phải kết nối lại PLC. Audit `PLC_HEARTBEAT_ENABLE` / `PLC_HEARTBEAT_DISABLE`. Mỗi lần đảo bit **không** ghi audit (86 400 dòng/ngày/PLC); thay vào đó log sự kiện `HEARTBEAT_STATE` khi trạng thái đổi.
- Trạng thái hiển thị: `Off` · `Waiting` (mất liên kết) · `Running` · `Simulated` (Simulator: không ghi thanh ghi) · `Blocked` (một khóa ghi đang đóng, kèm lý do) · `Failing` (ghi lỗi). Kèm số lần ghi, số lần lỗi, lần ghi cuối.

## Khóa an toàn (giữ nguyên tinh thần CR-044 / CR-125)
- ~~Chỉ ghi ở chế độ đọc-ghi thật với hai khóa ghi~~ – **bỏ bởi CR-137** (chủ dự án 2026-12-06: cấm yêu cầu duyệt kiểu sửa `.env`; chỉ cần quyền Admin). Chỉ cần công tắc Admin và liên kết PLC thật đang nối.
- Phải có địa chỉ trong IO map; không bao giờ ghi thanh ghi mà một điểm PLC→WCS của cùng PLC dùng (`WRITE_INPUT_REGISTER`).
- Công tắc Admin của PLC thay cho "Admin duyệt ghi từng điểm" vì HeartBit là tín hiệu cấp PLC, không phải điểm của trạm. Đây là **giả định đề xuất** từ yêu cầu của chủ dự án; nếu cần duyệt riêng, đổi bằng CR.
- Chưa xác nhận (kỹ sư PLC, câu hỏi 11): cách PLC tính chu kỳ và hành vi khi quá 10 s. WCS chỉ đảo bit mỗi 1 s và báo trạng thái; WCS **không** tự dừng quy trình khi heartbeat lỗi.

## Phạm vi
Backend: `PlcConnection` (Domain), `PlcWorker`, `PlcRuntime.BuildAsync`, `PlcConfigService`, `IPlcTemplateProvider.PlcSignalAddress`, `PlcEndpoints` (`PUT /api/plc/connections/{plcId}/heartbeat`, chỉ Admin), `PlcConnectionView` (+ `heartbeatEnabled`, `heartbeatAddress`), `PlcWorkerStatus.Heartbeat`. Frontend: trang Kết nối PLC (công tắc, trạng thái, bộ đếm; làm mới 4 s), i18n. API cũ giữ nguyên (chỉ thêm trường).

## Migration
`20261206115336_AddPlcHeartbeat`: thêm cột `HeartbeatEnabled boolean NOT NULL DEFAULT false` vào `plc_connections`. Không xóa/đổi dữ liệu. Rollback: `Down` bỏ cột.

## Kiểm thử
`Cr136HeartbeatTests` (PLC mô phỏng MC): bit đảo mỗi giây ở `M9200`, tắt thì không ghi, bật tức thì; chế độ chỉ đọc bị chặn; địa chỉ trùng thanh ghi PLC→WCS bị chặn; thiếu địa chỉ bị chặn. `Cr136HeartbeatApiTests`: chỉ Admin; mặc định tắt; audit; địa chỉ IO map của 4 PLC. Không dùng PLC thật.

## Rủi ro
Bật HeartBit cho PLC chưa có chương trình nhận: bit M9200 bị đảo vô hại nhưng vẫn là một lần ghi ra PLC thật; vì vậy mặc định tắt và chỉ Admin bật. Rollback: tắt công tắc, hoặc revert commit.
