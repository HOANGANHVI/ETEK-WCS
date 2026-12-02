# CR-104 – Cỡ chữ tab chính

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-02). **Đã triển khai, đã merge vào `main`** (b848c99, merge 9325cb4), áp dụng trên máy phát triển 2026-12-02 |
| **Yêu cầu** | Ở Cấu hình PLC, tên tab chính nhỏ hơn tiêu đề trong tab; rà lại toàn bộ |

## Thay đổi (chỉ giao diện)

| Cấp | Cỡ chữ |
|---|---|
| Tiêu đề trang (H1) | 28 px |
| Tab chính của mục menu | 20 px (đậm vừa; tab đang chọn đậm hơn) |
| Tiêu đề khu vực (H2) | 18 px, gồm cả trang dùng thẻ `h2` trần (trước đó 21 px ở Vận hành RCS) |
| Tab con trong trang | 14 px |

Nguyên nhân: `hub.css` được nạp sau và ghi đè cỡ chữ tab; thẻ `h2` trần dùng cỡ mặc định của trình duyệt. Đã sửa trong `hub.css`, `saas.css`, `tokens.css`.

## Kiểm thử

Ngày 2026-12-02: giao diện build, i18n và các bộ test giao diện đạt; đo trên trình duyệt (bản sao database) 23 trang: tab chính 20 px, H1 28 px, không tiêu đề khu vực nào từ 19 px trở lên.
