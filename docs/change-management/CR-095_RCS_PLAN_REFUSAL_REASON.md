# CR-095 – Nói đúng lý do khi không lưu được kế hoạch RCS

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-01). **Đã triển khai, đã merge vào `main`** (df6a1ac, merge ff02051), áp dụng trên máy phát triển 2026-12-01 |
| **Yêu cầu** | Chủ dự án, 2026-12-01: thông báo "Kế hoạch RCS không hợp lệ (…một điểm yêu cầu, một chặng và một đích)" không cho biết lỗi gì |

## Thay đổi

- Mã lỗi riêng: `RCS_PLAN_NOT_PUBLISHED`, `RCS_PLAN_COMMON_MISSING`, `RCS_PLAN_MOVEMENTS`, `RCS_PLAN_POSITIONS_MISSING`, `RCS_PLAN_TASKTYP`, `RCS_PLAN_AGV_CODE`; các trường hợp còn lại giữ `RCS_PLAN_INVALID`.
- Giao diện dịch từng mã; với thiếu vị trí và lỗi khác kèm câu của máy chủ.
- Bảng đánh dấu quy trình **Chưa phát hành** và khóa ô bật chạy của chúng.

## Ảnh hưởng

API: mã lỗi của `PUT /api/rcs-plans/*` cụ thể hơn; điều kiện lưu không đổi. Database, RCS, PLC: không đổi. Rollback: triển khai lại bản trước.

## Kiểm thử

Ngày 2026-12-01, PLC và RCS giả lập: toàn bộ test backend 1543 / 1553 đạt; 9 lỗi đã có sẵn trên `main`; 1 lỗi `RobustnessTests.Parallel_duplicate_callbacks…` (xử lý callback song song Giai đoạn 1, mã không đổi) chạy riêng 6 lần đều đạt; chủ dự án cho merge. Giao diện build, các bộ test và kiểm tra trình duyệt trên bản sao database đạt.
