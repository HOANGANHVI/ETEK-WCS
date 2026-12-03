# CR-115 – Gỡ các luồng Phase 1 (BP-01…BP-06) khỏi hoạt động; "Quy trình đã triển khai" hiển thị quy trình PH2 thật

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "Quy trình đã triển khai có các quy trình cũ và đang không đúng với thực tế… hiệu chỉnh sự liên kết giữa các trang"; "các luồng BP-xx cũ hiện tại có dùng đâu… xóa hẳn đi"; chọn chia 2 bước, duyệt CR-115). **Đã triển khai trên nhánh `feature/cr-115-retire-bp-flows`, chưa merge** |
| **Phạm vi** | Bước 1 của việc xóa BP: gỡ khỏi hoạt động bằng cấu hình, không xóa mã. Bước 2 (xóa mã nguồn bộ máy Phase 1) là CR-116, chưa thực hiện |

## Hiện trạng trước CR-115

- Khung *Cấu hình hệ thống → Tham số vận hành → Quy trình đã triển khai* đọc 6 luồng BP từ `appsettings` (`IFlowCatalog`), không phải 15 quy trình PH2-01…PH2-15 thật trong module Quy trình, và không liên kết tới trang Quy trình.
- Các luồng BP vẫn tham gia: kiểm tra chuyển chế độ Real (`PROCESS_MAPPING`, `LOCATION_MAPPING`), danh sách vị trí cần mã RCS (`FlowLocations`), bảng ánh xạ quy trình RCS Bp01…Bp06, đường nhận yêu cầu trạm của bộ máy task (`StationRequestProcessor`), hộp thoại *Tạo nhiệm vụ*, cảnh báo khi xóa vị trí.

## Thay đổi

- `ProcessFlows:LegacyEnabled` (mới, mặc định `false`, ghi rõ trong `appsettings.json`). Khi tắt, `FlowCatalog` vẫn kiểm tra cấu hình (khóa Bp04 vẫn bị từ chối khi khởi động – quy tắc bảo vệ BP-04) nhưng không giữ luồng nào: `/api/flows` trả danh sách rỗng, tạo task BP bị từ chối với mã `LEGACY_FLOWS_RETIRED`, luồng BP không còn trong kiểm tra chế độ Real, danh sách vị trí cần mã RCS và cảnh báo xóa vị trí; `StationRequestProcessor` không nhận yêu cầu trạm nào cho bộ máy task.
- 5 task cũ (NV-…) vẫn xem được; dữ liệu không đổi; không có migration.
- Giao diện: khung *Quy trình đã triển khai* hiển thị các quy trình của module Quy trình (mã, tên, loại yêu cầu, rack, trạm, phiên bản công bố, sẵn sàng hiệu lực, trạng thái) với liên kết *Xem quy trình* (`/processes?id=…`, trang Quy trình mở đúng quy trình) và *Mở trang Quy trình*. Bảng luồng BP chỉ hiện lại nếu bật lại cấu hình. Trang *Cấu hình chạy thật* ẩn bảng ánh xạ RCS Bp01…Bp06 khi luồng đã gỡ (giá trị đã lưu được giữ và lưu lại nguyên vẹn). Hộp thoại *Tạo nhiệm vụ* chỉ còn quy trình PH2 (tự động vì `/api/flows` rỗng).
- `CLAUDE.md` mục 2: ghi chú BP đã gỡ theo CR-115; BP-04 vẫn không triển khai.
- Bộ test: `Harness` và các API host trong test (biến môi trường `ProcessFlows__LegacyEnabled`) bật lại luồng cho các test của những thay đổi trước, như cách harness đã làm với các giá trị mặc định khác của production.

## Kiểm thử (2026-12-03)

- `Cr115RetiredFlowsTests` (4): cấu hình triển khai và giá trị mặc định là tắt; khi tắt không có luồng, `/api/flows` rỗng, tạo task BP bị từ chối, yêu cầu trạm không tạo task; không còn vị trí / cảnh báo từ luồng BP; bật lại thì hoạt động như cũ.
- Toàn bộ test backend: xem báo cáo hoàn thành (so với 9 lỗi có sẵn trên `main`).
- Giao diện: i18n:check, i18n-smoke 76, dashboard 24, preferences 10, monitor 23, plcwrite 20, plcmonitor 45, fleet 50, adaptive 22, transfer 30, modeladmin 40, ops 92, mode 47; build đạt. Lint: 1 lỗi có sẵn trên `main` (`ExecutionTimeline.tsx`).
- Trình duyệt trên bản sao dữ liệu: khung liệt kê PH2-01…PH2-15, không còn BP; liên kết mở đúng quy trình; hộp thoại Tạo nhiệm vụ chỉ có nhóm quy trình; bảng ánh xạ BP ẩn, mẫu chặng giữ nguyên; `/api/flows` rỗng: 11/11 đạt, không có lỗi JavaScript hay máy chủ.

## Rủi ro / rollback

- Một trạm được cấu hình `Plc:Integration:StationEngines = Task` (hiện không có) sẽ không còn được nhận yêu cầu.
- Rollback: đặt `ProcessFlows:LegacyEnabled = true` (cấu hình, không cần build lại).
- CR-116 (xóa mã nguồn Phase 1: khoảng 47 file backend, 43 file test, 26 file giao diện, kể cả các chỗ RouteEngine, callback RCS, tồn kho, Fleet đang tham chiếu) cần phê duyệt riêng và làm theo từng đợt.
