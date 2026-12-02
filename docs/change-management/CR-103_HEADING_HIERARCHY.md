# CR-103 – Thứ bậc tiêu đề giao diện

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-02). **Đã triển khai, đã merge vào `main`** (9909d08, merge c1d92c5), áp dụng trên máy phát triển 2026-12-02 |
| **Yêu cầu** | Tiêu đề trang ở Cấu hình hệ thống nhỏ và kém nổi bật hơn thanh tab; cần thứ bậc rõ và đồng bộ toàn WCS |

## Thay đổi (chỉ giao diện)

| Cấp | Trước | Sau |
|---|---|---|
| Tiêu đề trang (H1) | 22 px | 28 px, đậm hơn |
| Tiêu đề khu vực (H2) | 15 px | 18 px |
| Tab điều hướng | 15 px đậm | 14 px thường; tab đang chọn đậm vừa; tab cấu hình cao 36 px |

Một khối quy chuẩn ở cuối `saas.css` (tầng giao diện cuối cùng); ba trang viết `<h1>` trực tiếp dùng chung kiểu. Không đổi bố cục, chức năng, nội dung nghiệp vụ.

## Kiểm thử

Ngày 2026-12-02: giao diện build, kiểm tra i18n; trình duyệt trên bản sao database đo 8 trang: H1 28 px > H2 18 px > tab 14 px, không lỗi JavaScript.
