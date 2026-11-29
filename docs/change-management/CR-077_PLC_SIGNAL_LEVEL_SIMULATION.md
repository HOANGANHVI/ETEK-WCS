# CR-077 – Mô phỏng PLC theo từng tín hiệu và handshake

| | |
|---|---|
| **Trạng thái** | `APPROVED, IMPLEMENTED – nhánh feature/cr-077-plc-signal-handshake, CHƯA MERGE` |
| **Nguồn phê duyệt** | Chủ dự án, 2026-11-29 (yêu cầu và bốn quyết định) |
| **Migration** | Không |

## Quyết định (chỉ Simulator)
1. Cả trạm lấy và trạm thả handshake (bước 3–6), kể cả trạm không gửi yêu cầu.
2. Tồn kho cập nhật và AMR đi tiếp **chỉ khi** `PLC_MissionCompleted = 2`; `= 1`: dừng, chờ Admin đối soát.
3. Yêu cầu mới chỉ khi `PLC_MissionRequest` đổi từ 0; tín hiệu trả lời chỉ tính khi gửi sau lúc WCS bắt đầu chờ; không tự timeout.
4. Xong Drop = `6` (đóng Q-1 phía dự án, sửa PD-3).

## Phạm vi
Đặc tả: `specification/agv-phase2/PHASE2_STATION_IO_MAPPING.md` §16.

`PlcSignalHandshake.cs` (mới), `PlcSimulationService` (xử lý ngay khi đặt tín hiệu, API `GET /api/plc-simulation/monitor`), `AmrExecutionSimulator` (cổng chờ PLC cho lệnh `PLCSIG:`), trang Mô phỏng PLC. Tái sử dụng simulator, engine lệnh vận chuyển và giao dịch trạm hiện có. PLC thật, Real mode, Write Guard, AllowList, FIFO, reservation, quy trình đã công bố: không đổi.

Nút "Gửi tín hiệu của trạm" cũ chỉ còn hiện cho cấu hình IO có `Request_ID` (IO Map cũ).

## Kiểm thử
`Cr077PlcSignalHandshakeTests` và các nhóm liên quan; bản sao dữ liệu + trình duyệt (`reports/cr-077/`). Còn 4 test cũ lỗi giống trên main (kỳ vọng trước CR-064). Rollback: quay lại bản trước.
