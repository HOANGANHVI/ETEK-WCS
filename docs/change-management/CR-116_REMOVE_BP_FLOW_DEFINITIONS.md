# CR-116 – Xóa định nghĩa các luồng BP-01…BP-06

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "Tôi chỉ cần xóa các luồng quy trình và BP-01 đến BP-06 thôi"; những phần liên quan đến vận hành PH2-01…PH2-15 không được đụng vào). **Đã triển khai và merge vào `main` 2026-12-03 (merge 9cd8c84, commit 395bf5d)** |
| **Phạm vi** | Chỉ định nghĩa các luồng BP-01, BP-02, BP-03, BP-05, BP-06 (BP-04 chưa bao giờ được triển khai) và phần giao diện chỉ dùng cho chúng. Không xóa bộ máy tác vụ Phase 1, không xóa dữ liệu, không thay đổi file nào của PH2 |

## Thay đổi

- `appsettings.json`: xóa mục `ProcessFlows:Flows` (định nghĩa 5 luồng). `LegacyEnabled = false` và `NoSourceBehavior` giữ nguyên; bật lại `LegacyEnabled` cũng không còn luồng nào.
- Bộ test: định nghĩa 5 luồng chuyển sang `tests/WCS.Tests/Fixtures/legacy-flows.json` (chỉ dùng cho test), được nạp cho mọi test qua `LegacyFlowsForTests` (biến môi trường), để các test hiện có của bộ máy tác vụ Phase 1 chạy nguyên trạng.
- Giao diện:
  - *Cấu hình hệ thống → Tham số vận hành*: xóa bảng "Luồng Phase 1".
  - *Cấu hình chạy thật*: xóa bảng ánh xạ RCS Bp01…Bp06; giá trị đã lưu trước đây (nếu có) được gửi lại nguyên vẹn khi lưu.
  - *Bảng điều khiển vận hành* (`/operations`): sửa lỗi do CR-115 gây ra – khung "Tạo yêu cầu" chỉ hiện khi có luồng Phase 1, nên từ khi gỡ luồng nó hiện "không tải được" thay vì cho tạo yêu cầu theo quy trình PH2. Nay khung hiện khi có quy trình đã công bố.
  - Xóa 7 khóa dịch không còn dùng.
- `CLAUDE.md` mục 2: ghi chú CR-116.

## Không thay đổi

- Mọi file của PH2-01…PH2-15 (Routing, RealDispatch, Plc, Fleet, RcsIntegration, Simulation, ExecutionMode, trang Quy trình / Lệnh vận chuyển).
- Bộ máy tác vụ Phase 1 (`TransportTask`, `TaskOrchestrator`, …), 5 tác vụ cũ và lịch sử của chúng, tên hiển thị của luồng cũ trên các tác vụ đó.
- Database: không có migration. DB không lưu định nghĩa hay ánh xạ BP nào.
- API: không đổi (`/api/flows` vẫn trả danh sách rỗng như sau CR-115).
- Bản demo (`VITE_DEMO_MODE`) vẫn mô phỏng các luồng BP – ngoài phạm vi, chờ chủ dự án quyết định.

## Kiểm thử (2026-12-03)

- `Cr116RemovedFlowsTests` (3): cấu hình sản phẩm không còn luồng nào (và không còn chữ Bp0); bật lại `LegacyEnabled` vẫn không có luồng; định nghĩa chỉ còn trong file test.
- Toàn bộ test backend: 1576 đạt, 9 lỗi – đúng 9 lỗi có sẵn trên `main` (không có lỗi mới).
- Không file PH2 nào thay đổi (diff so với `main` của Routing, RealDispatch, Plc, Fleet, RcsIntegration, Simulation, ExecutionMode, Domain, Persistence: rỗng).
- Trình duyệt trên bản sao dữ liệu (12/12 đạt): `/operations` có lại khung tạo yêu cầu với PH2-01…PH2-15 và không có BP; trang Cấu hình không còn bảng luồng Phase 1, khung quy trình PH2 giữ nguyên; trang Cấu hình chạy thật không còn bảng ánh xạ BP, mẫu chặng giữ nguyên; hộp thoại Tạo nhiệm vụ chỉ có quy trình PH2; `/api/flows` rỗng; 5 tác vụ cũ vẫn xem được trong lịch sử; không có lỗi JavaScript hay máy chủ.
- Giao diện: i18n:check, i18n-smoke 76, 11 bộ test giao diện, tsc, build đạt. Lint: 1 lỗi có sẵn trên `main` (`ExecutionTimeline.tsx`).

## Rủi ro / rollback

- Rollback: revert commit merge (không có thay đổi dữ liệu).
- Muốn dùng lại một luồng Phase 1 thì phải đưa lại định nghĩa vào cấu hình qua một Change Request mới.
