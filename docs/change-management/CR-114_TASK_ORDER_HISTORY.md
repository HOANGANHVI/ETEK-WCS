# CR-114 – Xóa nhiệm vụ / lệnh vận chuyển vào lịch sử

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "Nhiệm vụ, yêu cầu vận chuyển để thêm tính năng xóa, khi xóa thì sẽ đưa vào lịch sử, để có thể xem lại, tuy nhiên mục đích giảm phần hiển thị ở trang chính đi"; duyệt CR-114 cùng ngày). **Đã triển khai và merge vào main 2026-12-03 (9e41f1e, merge 3ecaea9)** |
| **Phạm vi** | Backend (domain, migration bổ sung, API, dịch vụ nền) và giao diện trang Nhiệm vụ, Cấu hình hệ thống. Không đổi PLC, RCS, tồn kho, rack, vị trí hay các quy tắc được bảo vệ |

## Quyết định của chủ dự án (2026-12-03)

| Câu hỏi | Quyết định |
|---|---|
| Trạng thái được đưa vào lịch sử | Chỉ đã kết thúc (Hoàn thành, Thất bại, Đã hủy) và không còn cần đối soát / giữ rack |
| Người được xóa và khôi phục | Chỉ Admin |
| Cách đưa vào lịch sử | Thủ công (từng mục hoặc chọn nhiều) và tự động sau N ngày kể từ khi kết thúc (N cấu hình được, mặc định 0 = tắt) |
| Số liệu Tổng quan | Mục trong lịch sử **không còn được tính** (xu hướng, tỷ lệ, chu kỳ, mức sử dụng AGV, thanh trạng thái) |

## Thiết kế

- **Không xóa dữ liệu** (xóa mềm): mỗi task và lệnh có thêm `ArchivedAt`, `ArchivedBy`, `ArchiveReason`. Mọi bản ghi lịch sử, giao dịch tồn kho và nhật ký giữ nguyên; chi tiết theo id vẫn đọc được.
- **Quy tắc domain**: task `CanArchive` = trạng thái kết thúc và (không cần đối soát hoặc đã đối soát xong); lệnh `CanArchive` = kết thúc, không `RacksHeld`, mọi chặng đã kết thúc. Vi phạm: `TASK_NOT_ARCHIVABLE` / `ORDER_NOT_ARCHIVABLE`. Xóa và khôi phục đều idempotent (`changed = false` khi lặp lại).
- **Danh sách**: `GET /api/tasks` và `GET /api/routing/orders` mặc định bỏ mục trong lịch sử; `?archived=true` đọc lịch sử. Mọi trang dùng các API này (Tổng quan, Giám sát AGV, Vận hành RCS, Điều phối, Nhiệm vụ) tự động không còn thấy mục đã xóa.
- **API mới (Admin)**: `POST /api/tasks/{id}/archive` (lý do tuỳ chọn, ≤ 500 ký tự), `POST /api/tasks/{id}/restore`, `POST /api/routing/orders/{id}/archive`, `POST /api/routing/orders/{id}/restore`, `GET/PUT /api/history/settings` (`autoArchiveDays` 0–3650). Có ghi nhật ký kiểm toán: `TASK_ARCHIVE`, `TASK_RESTORE`, `ORDER_ARCHIVE`, `ORDER_RESTORE`, `HISTORY_SETTINGS_SAVE`, `HISTORY_AUTO_ARCHIVE`.
- **Tự động**: `HistoryArchiveHostedService` chạy 2 phút sau khi khởi động rồi mỗi 10 phút; tối đa 200 task + 200 lệnh mỗi lượt; người thực hiện `system`, lý do `AUTO_<N>D`. Số ngày lưu ở bảng `runtime_settings` (kind `History`); chưa lưu = 0 = tắt.
- **Giao diện**: trang Nhiệm vụ có công tắc *Đang hiển thị / Lịch sử*; Admin có ô chọn, nút *Xóa* (đưa vào lịch sử) cho mục đủ điều kiện, *Xóa N mục đã chọn*, và trong Lịch sử là *Khôi phục*. Dòng trong lịch sử ghi thời điểm, người và lý do; chi tiết task hiển thị thông báo đã vào lịch sử. *Cấu hình hệ thống → Cấu hình chung* có khung *Lịch sử nhiệm vụ* để đặt số ngày. Nút *Xóa* cũ (xóa hẳn task đang chờ / xếp hàng) giữ nguyên.

## Database

- Migration `20261203083845_AddTaskOrderHistory`: thêm 3 cột có thể null vào `transport_tasks` và `transport_orders` cùng index `ArchivedAt`. Không xóa hay đổi dữ liệu cũ. `Down` bỏ các cột / index.

## Kiểm thử (2026-12-03)

- `Cr114HistoryTests` (5): task chưa kết thúc bị từ chối; task đã xong vào lịch sử một lần, giữ bản ghi, khôi phục được; lệnh đang chạy bị từ chối, lệnh hoàn thành rời danh sách và khôi phục được; tự động tắt mặc định, chỉ chuyển mục đủ số ngày, lần chạy lặp không đổi gì; quyền Admin (Operator 403), bộ lọc `archived`, chi tiết vẫn đọc được, số ngày ngoài khoảng bị từ chối.
- Toàn bộ test backend: xem báo cáo hoàn thành (so với 9 lỗi có sẵn trên `main`).
- Giao diện: i18n:check, i18n-smoke 76, dashboard 24, preferences 10, monitor 23, plcwrite 20, plcmonitor 45, fleet 50, adaptive 22, transfer 30, modeladmin 40, ops 92, mode 47; build đạt. Lint: 1 lỗi có sẵn trên `main` (`ExecutionTimeline.tsx`).
- Trình duyệt trên bản sao dữ liệu (migration chạy trên bản sao, PLC/RCS mô phỏng): xóa 1 mục có lý do, xóa 2 mục đã chọn, xem Lịch sử (người, thời điểm, lý do), khôi phục, thanh trạng thái không còn tính mục đã xóa, cấu hình số ngày (ngoài khoảng không lưu được, 30 ngày, về 0): 17/17 đạt, không có lỗi JavaScript hay máy chủ.

## Rủi ro / rollback

- Số liệu Tổng quan giảm khi xóa mục cũ (đúng quyết định). Bật tự động với số ngày nhỏ sẽ làm biểu đồ 7 / 30 ngày ít dữ liệu hơn.
- Chi tiết lệnh đa chặng chưa hiện thông báo "đã vào lịch sử" (dòng trong danh sách Lịch sử có ghi).
- Rollback: triển khai lại bản trước; các cột mới có thể để nguyên (bản cũ không đọc chúng, mọi mục hiện lại) hoặc gỡ bằng `Down` của migration. Có bản sao lưu database trước khi merge.
