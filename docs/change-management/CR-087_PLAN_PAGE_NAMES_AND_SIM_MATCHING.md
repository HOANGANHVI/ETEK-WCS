# CR-087 – Tên quy trình trên trang kế hoạch RCS; tín hiệu mô phỏng chọn đúng quy trình

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-01). **Đã triển khai, đã merge vào `main`** (88a56f9, merge ecd507f), áp dụng trên máy phát triển 2026-12-01 |
| **Yêu cầu** | Chủ dự án, 2026-12-01: danh sách quy trình chỉ hiện mã nên khó đọc; hỏi mô phỏng PLC có tự kích hoạt quy trình và gửi RCS không |
| **Nền** | `main` `332b814` |

## 1. Thay đổi

| Mã | Nội dung |
|---|---|
| D1 | Trang *Quy trình RCS theo PLC*: ô chọn, danh sách kế hoạch và tiêu đề hiện `mã – tên quy trình` (theo ngôn ngữ giao diện), kèm điểm yêu cầu |
| D2 | Chế độ Real, tín hiệu **mô phỏng**: chỉ xét các quy trình có kế hoạch RCS đang bật và cho phép mô phỏng; nếu còn nhiều hơn một và là yêu cầu lấy hàng, chọn theo loại rack WCS ghi tại trạm. Giống cách tín hiệu PLC thật đang làm (CR-086). Hiện nay bị từ chối `PROCESS_AMBIGUOUS` khi có quy trình khác cùng điểm yêu cầu, kể cả quy trình không có kế hoạch |

## 2. Ảnh hưởng

| Hạng mục | Nội dung |
|---|---|
| Mã | `RcsPlansPage` (D1), `PlcSignalHandshake` (D2) |
| Database, API, PLC, RCS | Không đổi |
| Không đổi | Chế độ vận hành Simulator; tín hiệu PLC thật; tạo lệnh bằng cách chọn quy trình |
| Test | Test mô phỏng chọn quy trình; giao diện; toàn bộ test backend |
| Rollback | Triển khai lại bản trước |

## 3. Kiểm thử

Ngày 2026-12-01, RCS giả lập: toàn bộ test backend 1537 / 1546 đạt (9 lỗi đã có sẵn trên `main`); giao diện build và các bộ test đạt; trang kế hoạch trên bản sao database hiện mã – tên – điểm yêu cầu.
