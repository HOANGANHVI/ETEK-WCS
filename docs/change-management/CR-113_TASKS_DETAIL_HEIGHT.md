# CR-113 – Trang Nhiệm vụ: chi tiết kéo dài xuống, bảng yêu cầu vận chuyển gọn lại

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: chi tiết Transport Task nên dài thêm xuống dưới, co diện tích của "Tất cả yêu cầu vận chuyển"). **Đã triển khai trên nhánh `feature/cr-113-tasks-detail-height`, chưa merge** |
| **Phạm vi** | Chỉ giao diện tab *Quản lý nhiệm vụ* (tiếp theo CR-112). Không đổi backend, API, database, PLC, RCS hay dữ liệu |

## Thay đổi

- `RequestOverview.tsx`: nhận thêm `className` (mặc định `mt` như cũ); các trang Vận hành RCS và Điều phối đa chặng không đổi.
- `TasksPage.tsx`: khung *Tất cả yêu cầu vận chuyển* nằm trong cùng lưới với danh sách và chi tiết.
- `pages.css` (rộng hơn 1 100 px, khi có chi tiết): cột trái gồm danh sách và bên dưới là *Tất cả yêu cầu vận chuyển* (chỉ rộng bằng cột trái); cột phải là chi tiết, kéo dài xuống ngang đáy của cả hai. Dưới 1 100 px: danh sách, chi tiết, yêu cầu xếp dọc như trước.
- Đo trên bản sao dữ liệu: chi tiết cao 946 → 1 368 px (1920×1080), 810 → 1 232 px (1440×900); bảng yêu cầu rộng 1 628 → 917 px (1920), 1 148 → 714 px (1440); chiều cao trang không tăng.

## Kiểm thử (2026-12-03)

- Trình duyệt trên bản sao dữ liệu (PLC/RCS mô phỏng) ở 1920×1080, 1440×900, 1280×800 với chi tiết lệnh và chi tiết task: đạt, không có lỗi JavaScript hay máy chủ.
- Các bộ test giao diện (i18n:check, dashboard 24, preferences 10, monitor 23, plcwrite 20, plcmonitor 45, fleet 50, adaptive 22, transfer 30, modeladmin 40, ops 92, mode 47) đạt; build đạt. Lint: còn 1 lỗi có sẵn trên `main` (`ExecutionTimeline.tsx`).

## Rủi ro / rollback

- Bảng yêu cầu hẹp hơn nên có thể phải cuộn ngang ở màn hình 1 100–1 440 px.
- Rollback: triển khai lại bản giao diện trước (CR-112).
