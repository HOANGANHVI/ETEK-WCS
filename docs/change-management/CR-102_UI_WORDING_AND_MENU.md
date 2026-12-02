# CR-102 – Chuẩn hóa nội dung giao diện và tái cấu trúc menu

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-02). **Đã triển khai, đã merge vào `main`** (4ed42a0, merge cbe8e00), áp dụng trên máy phát triển 2026-12-02 |
| **Yêu cầu** | Chủ dự án, 2026-12-02: bỏ nội dung thiết kế / giải thích nội bộ, thống nhất VI/EN; gom các trang liên quan trong Sidebar |

## 1. Nội dung giao diện

- 86 mục (mỗi mục có bản VI và EN) được viết lại ngắn gọn: AMR, nhiệm vụ, RCS (vận hành, chẩn đoán, kế hoạch, cấu hình chạy thật), PLC và IO Map, vị trí, mô phỏng, chuyển cấu hình, thông báo lỗi.
- Bỏ các câu nội bộ: tham chiếu CR / OQ, "hợp đồng IO", "chưa được tài liệu xác nhận", câu nói WCS "chưa có endpoint callback" (đã lỗi thời), "không phải AMR / RCS thật" lặp lại.
- Giữ cảnh báo an toàn và các trạng thái chưa xác nhận (quy đổi tọa độ, địa chỉ IO, API RCS chưa rõ tác động, ghi PLC thật).
- Dữ liệu mô phỏng được ghi ngắn: "Dữ liệu mô phỏng" / "Simulated data".

## 2. Menu

| Nhóm | Mục (trước: 19 mục) |
|---|---|
| Vận hành | Tổng quan · Giám sát AGV · **Nhiệm vụ & lệnh** (tab: Quản lý nhiệm vụ, Điều phối đa chặng, Vận hành RCS) · Vị trí và tồn kho · Giám sát PLC |
| Cấu hình (Admin) | **Quy trình** (tab: Quy trình và tuyến, Quy trình RCS theo PLC) · **Cấu hình PLC** (tab: Kết nối PLC, Cấu hình địa chỉ IO, Mô phỏng PLC) · **Cấu hình hệ thống** (tab: Chung, Cấu hình chạy thật, Xuất / nhập cấu hình) |
| Quản trị (Admin) | Quản lý tài khoản · **Nhật ký & Chẩn đoán** (thêm tab *Chạy thử RCS*) |
| Cá nhân | Cấu hình người dùng |

Mỗi tab là trang cũ, giữ nguyên địa chỉ URL, thành phần, API và quyền; địa chỉ cũ vẫn dùng được (`/rcs-trips` chuyển sang tab mới trong Nhật ký & Chẩn đoán). Tab chỉ hiện cho vai trò được phép; mỗi route và API vẫn tự kiểm tra quyền.

## Ảnh hưởng

Chỉ giao diện: `App.tsx`, `Layout.tsx`, `PageTabs`, `logsHub`, tệp bản dịch. Không đổi API, database, dữ liệu, logic nghiệp vụ hay cơ chế bảo vệ PLC / RCS. Rollback: triển khai lại bản trước.

## Kiểm thử

Ngày 2026-12-02: giao diện build, kiểm tra i18n và các bộ test giao diện (ops, fleet, mode, dashboard, monitor, preferences, plc, transfer, model) đạt. Trình duyệt trên bản sao database (không nối PLC, RCS): các địa chỉ cũ của 11 trang hiện đúng nhóm tab và đúng mục menu, `/rcs-trips` chuyển sang tab mới, không lỗi JavaScript và máy chủ. Không chạy test backend (backend không đổi).
