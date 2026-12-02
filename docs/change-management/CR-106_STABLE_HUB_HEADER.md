# CR-106 – Phần đầu cố định cho các trang có tab

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-02). **Đã triển khai, đã merge vào `main`** (b3d0843, merge b4d548f), áp dụng trên máy phát triển 2026-12-02 |
| **Yêu cầu** | Khi chuyển tab, cụm tab nhảy lên xuống; cần phần đầu ổn định, thống nhất toàn hệ thống |

## Nguyên nhân

Thanh tab nằm dưới tiêu đề và mô tả của từng trang con (CR-105); mô tả dài ngắn khác nhau làm thanh tab dịch từ 2 đến 60 px.

## Thay đổi (chỉ giao diện)

- Mỗi mục menu có tab có **một phần đầu cố định**: tiêu đề trang (H1) = tên mục menu, rồi thanh tab. Phần đầu chỉ phụ thuộc vào mục menu.
- Tiêu đề và mô tả riêng của trang con giữ nguyên, nay là đề mục (H2) của tab, nằm dưới thanh tab (`PageHeader` và `PageTitle` tự chọn h1 / h2 theo ngữ cảnh).
- Mỗi trang chỉ có một H1. Áp dụng cho 5 mục: Nhiệm vụ & lệnh, Quy trình, Cấu hình PLC, Cấu hình hệ thống, Nhật ký & Chẩn đoán.
- Tên, URL, quyền và logic của tab không đổi.

## Kiểm thử

Ngày 2026-12-02: giao diện build, i18n và 10 bộ test giao diện đạt; trên trình duyệt (bản sao database) bấm chuyển qua lại 17 tab của 5 mục: tiêu đề và thanh tab luôn đúng một vị trí, một H1.
