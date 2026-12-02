# CR-105 – Thứ tự tiêu đề và thanh tab

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-02). **Đã triển khai, đã merge vào `main`** (ff72606, merge 0d37b39), áp dụng trên máy phát triển 2026-12-02 |
| **Yêu cầu** | Thanh tab điều hướng nằm trên tiêu đề trang; cần tiêu đề (H1) ở trên cùng, tab ngay dưới, thống nhất cho mọi trang có tab |

## Thay đổi (chỉ giao diện)

- Phần đầu của mỗi trang (`PageHeader`, hoặc `HubTabsHere` sau tiêu đề riêng) vẽ thanh tab ngay dưới tiêu đề và mô tả. Trang không có phần đầu: thanh tab ở đầu trang.
- Áp dụng cho 17 trang của các mục *Nhiệm vụ & lệnh*, *Quy trình*, *Cấu hình PLC*, *Cấu hình hệ thống*, *Nhật ký & Chẩn đoán*.
- Khoảng cách tiêu đề – tab dùng một quy tắc ở tầng giao diện cuối (`saas.css`); module `hubContext` nhẹ nối hub với phần đầu trang.
- Tên, URL, quyền và logic của tab không đổi.

## Kiểm thử

Ngày 2026-12-02: giao diện build, i18n và 10 bộ test giao diện đạt; đo trên trình duyệt (bản sao database) 17 trang: một thanh tab, dưới tiêu đề, một tab đang chọn.
