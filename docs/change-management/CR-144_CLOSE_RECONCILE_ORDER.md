# CR-144 – Admin đóng đơn đang chờ đối soát (đơn không hủy được, luôn "đã gán AGV")

| | |
|---|---|
| **Trạng thái** | `APPROVED` và đã triển khai (2026-12-07): kết quả Hủy / Thất bại / Hoàn thành, chỉ Admin, bắt buộc lý do + xác nhận, audit RECONCILE_ORDER_CLOSE |
| **Ngày** | 2026-12-07 |
| **Yêu cầu gốc** | Đơn `84cd66ed-c1a6-4340-98ae-a228273df27c` không hủy được, luôn hiển thị "đã gán AGV". |

## 1. Nguyên nhân (đã đọc mã, [RcsPlanHandshake.cs:538](../../src/backend/WCS.Application/Routing/RcsPlanHandshake.cs#L538))
- Hủy một chặng đã cho AMR vào trạm hoặc đang giữ rack (`InStation`) không dừng đơn mà đưa sang `ReconciliationRequired` (`CANCEL_RECONCILE`).
- Hủy cưỡng bức (CR-130) chỉ có hiệu lực khi `!InStation` nên không giúp. Các mốc `PickConfirmedAt`, `RackOnAgv`, `PermittedAt` không bị xoá nên mỗi lần hủy lại rơi vào cùng nhánh.
- Không có thao tác nào cho đơn vận chuyển rời `ReconciliationRequired` ("only an Admin decision leaves this state" – RouteEngine.cs:212 – nhưng chưa có quyết định đó). Chặng vẫn mở nên AGV vẫn bị giữ; mọi chặng sau xếp hàng PER_AGV; còn chặn việc đổi chế độ phân phối (CR-143).
- Ngày 07/12 đơn kẹt vì lệnh `cancelTask` lúc 12:51 bị chặn khi kết nối RCS đang tắt (`RCS_NOT_CONFIGURED`).

## 2. Đề xuất
Thêm thao tác **Admin** "Đóng đơn đối soát" cho đơn `ReconciliationRequired`:
- Yêu cầu Admin nhập lý do và xác nhận đã kiểm tra tại hiện trường/RCS (AMR không chạy task, vị trí rack thực tế).
- Chọn kết quả: **Hủy** (chặng → Cancelled, giải phóng AGV và giữ chỗ, báo trạm 0/0) hoặc **Hoàn thành/Thất bại** nếu rack đã tới nơi. Không tự di chuyển rack hay sửa tồn kho; việc sửa tồn kho vẫn làm ở màn Tồn kho, có lý do.
- Audit, sự kiện `RECONCILE_ORDER_CLOSED`; idempotent.
- Hiện ở trang Nhiệm vụ & lệnh và trong gợi ý của trang Hỗ trợ.

## 3. Tác động
Không migration. API thêm `POST /api/routing/orders/{id}/close-reconcile` (Admin). Không đổi API cũ. Test: đơn InStation + RCS từ chối → đóng; không đóng được khi đơn không ở đối soát; giải phóng AGV; không đổi tồn kho.

## 4. Cần chủ dự án quyết định
Các kết quả cho phép khi đóng (đề xuất: Hủy, Thất bại, Hoàn thành), và có cho Operator hay chỉ Admin (đề xuất chỉ Admin).

## 5. Ý kiến của chủ dự án (2026-12-07)
Chọn phương án 2: thêm nút Admin "Đóng đơn đối soát" cho đơn `ReconciliationRequired`, **có ghi lý do và audit**. Lý do là bắt buộc (không cho đóng khi trống); mỗi lần đóng ghi audit `RECONCILE_ORDER_CLOSE` gồm người đóng, lý do, kết quả chọn, trạng thái trước/sau. Chờ chủ dự án duyệt CR để triển khai.
