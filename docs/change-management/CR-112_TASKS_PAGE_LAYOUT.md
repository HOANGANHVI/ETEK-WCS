# CR-112 – Trang Nhiệm vụ không còn khoảng trống lớn

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: trang /tasks có khoảng trống khá lớn, cần tối ưu giao diện). **Đã triển khai trên nhánh `feature/cr-112-tasks-layout`, chưa merge** |
| **Phạm vi** | Chỉ giao diện tab *Quản lý nhiệm vụ*. Không đổi backend, API, database, PLC, RCS, dữ liệu hay hành vi chọn / thao tác |

## Nguyên nhân

- Trang mặc định chọn dòng đầu của danh sách, thường là một *lệnh điều phối đa chặng*. Khung chi tiết lệnh (`OrderDetailPanel`, dùng chung với trang Điều phối) không có khung giới hạn `task-detail` như chi tiết task, nên cao theo toàn bộ nội dung (khoảng 2 500–2 900 px), trong khi danh sách đã giới hạn theo màn hình: phía dưới danh sách để trống khoảng 1 500–2 000 px.

## Thay đổi

- `RoutingPage.tsx`: `OrderDetailPanel` nhận thêm `className` (tuỳ chọn). Trang Điều phối không truyền nên giữ nguyên.
- `TasksPage.tsx`: chi tiết lệnh dùng khung `task-detail` như chi tiết task: giới hạn theo màn hình, cuộn bên trong.
- `pages.css`: khi danh sách và chi tiết đặt cạnh nhau (rộng hơn 1 100 px), chi tiết cao đúng bằng hàng của danh sách (tối thiểu chiều cao màn hình trừ phần đầu trang), nội dung dài cuộn bên trong: hai cột kết thúc cùng một đường. Dưới 1 100 px giữ cách hiển thị cũ.
- Kết quả trên bản sao dữ liệu (71 dòng): chiều cao trang 1920×1080 từ 3 290 còn 1 761 px; 1440×900 từ 3 689 còn 1 625 px; 1280×800 từ 3 689 còn 1 525 px.

## Kiểm thử (2026-12-03)

- Trình duyệt trên bản sao dữ liệu (PLC/RCS mô phỏng) ở 1920×1080, 1440×900, 1280×800, với chi tiết lệnh đa chặng và chi tiết task: hai cột cùng đáy, chi tiết cuộn bên trong; không có lỗi JavaScript hay máy chủ.
- Các bộ test giao diện (i18n:check, dashboard 24, preferences 10, monitor 23, plcwrite 20, plcmonitor 45, fleet 50, adaptive 22, transfer 30, modeladmin 40, ops 92, mode 47) đạt; build đạt. Lint: còn 1 lỗi có sẵn trên `main` (`ExecutionTimeline.tsx`), không liên quan.

## Rủi ro / rollback

- Khi danh sách rất ngắn, khung chi tiết vẫn cao bằng màn hình (như chi tiết task trước đây).
- Rollback: triển khai lại bản giao diện trước (CR-111).
