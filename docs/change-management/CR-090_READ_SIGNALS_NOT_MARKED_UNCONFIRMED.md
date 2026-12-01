# CR-090 – Bỏ nhãn "Chưa được PLC Engineer xác nhận" ở ba tín hiệu PLC → WCS

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-01). **Đã triển khai, đã merge vào `main`** (51850a2, merge 313ff11), áp dụng trên máy phát triển 2026-12-01 |
| **Yêu cầu** | Chủ dự án, 2026-12-01: đã duyệt mà trang *Giám sát I/O* vẫn hiện nhãn; WCS đang đọc được PLC thật |
| **Nền** | Sau CR-089 |

## Thay đổi

- `PLC_MissionRequest`, `PLC_ReaddyTranfer`, `PLC_MissionCompleted` không còn mang nhãn trên các màn hình. `HeartBit` giữ nhãn.
- **Quyền ghi không đổi:** ba tín hiệu này vẫn nằm trong danh sách cấm ghi và không bao giờ được ghi.
- Không migration; không đổi chu trình.

## Kiểm thử

Ngày 2026-12-01: test PLC, CR-044 đến CR-048 và CR-086: 431 / 431 đạt; giao diện build và các bộ test đạt. Toàn bộ test backend đã chạy với CR-089 (không lỗi mới); không chạy lại toàn bộ sau CR-090.

## Rollback

Triển khai lại bản trước.
