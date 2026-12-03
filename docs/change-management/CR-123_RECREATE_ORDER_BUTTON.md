# CR-123 – Nút "Tạo lại lệnh" trong chi tiết lệnh

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "Giả sử tín hiệu PLC cổng A1 yêu cầu lấy rack nó sẽ gửi 1. Tuy nhiên chưa hoàn thành hết chu trình mà lệnh bị hủy thì hệ thống có khả năng tạo lại lệnh"; chọn "Nút tạo lại ở chi tiết lệnh", "Chờ người xác nhận"; "CR-123 (nút \"Tạo lại lệnh\") --> duyệt"). **Đã triển khai trên nhánh `feature/cr-123-recreate-order`, chưa merge** |

## Thay đổi

- Chi tiết lệnh (trang Điều phối và trang Quản lý task dùng chung `OrderDetailPanel`): nút **Tạo lại lệnh** cho Operator và Admin, có hộp thoại xác nhận.
- Hiện khi lệnh tạo từ tín hiệu PLC thật ở trạng thái Lỗi hoặc Đã hủy và trạm vẫn giữ đúng giá trị yêu cầu đó (điều kiện chờ của CR-101). Không hiện / bị từ chối khi lệnh ở **Cần đối soát**, khi lệnh còn chạy, hoặc khi trạm đã đổi giá trị.
- API mới `POST /api/routing/orders/{id}/recreate` (Operator, Admin) → `RcsPlanService.RecreateOrderAsync`; trả `{ station }`. Lỗi `ORDER_NOT_RECREATABLE`. Audit `ROUTING_ORDER_RECREATE`; sự kiện lệnh `ORDER_RECREATE_REQUESTED`.
- `GET /api/routing/orders/{id}`: thêm trường `recreatableAt` (mã trạm, hoặc null) vào `order` – bổ sung, không đổi trường cũ.
- Cách tạo: như "Tạo lại" của CR-101 – giá trị của trạm được đưa lại cho lượt xử lý kế tiếp theo quy tắc yêu cầu thông thường. Lệnh cũ giữ trạng thái và lịch sử. Không bao giờ tự động. Nút Tạo lại / Từ chối của trang Admin giữ nguyên.
- Không migration.

## Kèm theo (sửa CR-124)

- Nút **Hủy lệnh** không còn bị khóa khi lệnh Real đang chạy / rack trên AMR (CR-124 gửi cancelTask rồi chuyển Cần đối soát). Lệnh Simulator giữ quy tắc cũ.

## Kiểm thử

- Mới: `Cr086RealPlcCycleTests.CR123_an_Operator_creates_a_cancelled_order_again_from_its_detail_while_the_station_holds_the_request` (lệnh đang chạy: không; đã hủy: trạm E1, Operator tạo lại → lệnh mới, lệnh cũ giữ Cancelled, audit; không tạo lại hai lần; Cần đối soát: không).
- `A_held_request_of_a_cancelled_order_*` (CR-101), Cr010Api, AuthIntegration: đạt trừ 1 lỗi baseline.
- Frontend: i18n:check, tsc, smoke (i18n, ops) đạt.

## Rủi ro / rollback

- Operator nay tạo lại được lệnh từ yêu cầu PLC (trước chỉ Admin trên trang kế hoạch RCS); mỗi lần đều có xác nhận và audit.
- Rollback: revert commit.
