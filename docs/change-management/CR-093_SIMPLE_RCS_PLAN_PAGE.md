# CR-093 – Thu gọn trang "Quy trình RCS theo PLC"

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-01). **Đã triển khai, đã merge vào `main`** (3c46fef, merge 8c618fa), áp dụng trên máy phát triển 2026-12-01 |
| **Yêu cầu** | Chủ dự án, 2026-12-01: trang khai quá nhiều; callback AMR đã ra phải được suy sẵn; chỉ cần bật / tắt cố định AMR và nhập mã |

## Thay đổi (chỉ giao diện)

- Bảng mỗi quy trình một dòng: **Chạy RCS**, **PLC thật**, **Cố định AMR**, **Mã AMR**, **Lưu**, **Nâng cao**. Không lưu tự động.
- Cấu hình dùng chung chỉ hiện `taskTyp`. Callback và `taskSeq` điền sẵn: `applyToAgv` / `2` / `release`; `applyFromAgv` / `4` / `release`.
- Phần còn lại nằm trong **Nâng cao** (callback, vị trí ngoại lệ, `taskTyp` riêng, bảng AMR → AGV1-3).
- Giá trị dùng chung đã lưu khác mặc định được cảnh báo ngay trên trang, kèm nút đặt lại mặc định. WCS **không tự đổi** giá trị đã lưu.
- Tắt **Cố định AMR** rồi lưu thì mã bị bỏ; task không mang `agvCode`.

## Ảnh hưởng

Không đổi backend, database, API, RCS, PLC. Rollback: triển khai lại bản trước.

## Kiểm thử

Ngày 2026-12-01: giao diện build, các bộ test và kiểm tra chuỗi đạt. Kiểm tra bằng trình duyệt trên **bản sao** database (không nối PLC, RCS): các ca lưu từng dòng, cố định / bỏ cố định AMR, cảnh báo giá trị khác mặc định, lưu nâng cao, màn hình điện thoại, không lỗi JavaScript và máy chủ đều đạt. Test backend không chạy vì mã backend không đổi.
