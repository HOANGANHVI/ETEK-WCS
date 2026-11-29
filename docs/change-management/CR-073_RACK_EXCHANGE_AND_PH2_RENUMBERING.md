# CR-073 – Đổi rack trực tiếp A3/A4 ↔ D1/D2 và đánh lại mã quy trình Phase 2

| | |
|---|---|
| **Trạng thái** | `APPROVED, IMPLEMENTED – nhánh feature/cr-073-rack-exchange, CHƯA MERGE` |
| **Nguồn phê duyệt** | Chủ dự án, 2026-11-28 (yêu cầu và bốn quyết định) |
| **Migration** | `AddExchangeGroups` |

## Quyết định
1. Gỡ bảo vệ A3/A4, D1/D2 **hoàn toàn** (thay BR-04, D-08 phần A3/A4, D1/D2; cấu hình `RouteEngine:ProtectedLocationCodes` để trống, cơ chế vẫn còn).
2. Pick lỗi giữa chừng: **giữ rack, chờ Admin**.
3. Ghép cặp **đổi chéo đúng cặp**.
4. **Một nhóm đổi rack mỗi lúc**; đường đi do RCS.

## Phạm vi
Đặc tả: `specification/agv-phase2/PHASE2_PROCESS_FLOWS.md` §0A (danh mục, đổi mã, Exchange Group, lỗi, điều kiện chạy thật).

Thay đổi: `BusinessProcess.ExchangeGroup`, `TransportOrder.ExchangeGroup/ExchangeId`, `RouteEngine.Exchange.cs`, WaitKind `ExchangeNotReady`, kiểm tra công bố `EXCHANGE_ROUTE_INVALID`, danh mục tham chiếu (PH2-05/06, đổi mã), danh mục vị trí mặc định v3 (A3, A4, D1, D2), xuất/nhập cấu hình (`exchangeGroup`), API `exchangeGroup`, `exchangeId`, `currentProcessCode`, giao diện. Trigger PLC và mô phỏng không tham chiếu mã quy trình, không đổi.

## Database
Thêm cột `business_processes.ExchangeGroup`, `transport_orders.ExchangeGroup/ExchangeId` (+ chỉ mục); đổi mã PH2-05…12 → 07…14 (all-or-nothing, audit `PROCESS_RENUMBER`). Không xóa hay sửa lệnh. Khi khởi động, seed thêm PH2-05/06 và Published nếu qua kiểm tra; **chưa có phạm vi hàng đợi** nên chưa điều phối đến khi Admin khai báo.

## Rollback
Sao lưu database trước. Quay lại bản trước: xóa PH2-05/06 (hoặc khôi phục bản sao lưu), rồi `dotnet ef database update AddRcsMapPoints` (đổi mã ngược chỉ thực hiện khi PH2-05/06 không còn) và triển khai bản cũ, đặt lại `ProtectedLocationCodes`.

## Kiểm thử
- Test tập trung (`Cr073RackExchangeTests` và các nhóm liên quan). 7 test cũ vẫn lỗi **giống hệt trên main** (kỳ vọng NotReady trước CR-064).
- Bản sao dữ liệu thật + mô phỏng AMR + trình duyệt: đổi mã giữ ID, lịch sử lệnh không đổi, một chiều/một AGV chờ, đổi rack thành công, Pick lỗi rồi phục hồi. Bằng chứng: `reports/cr-073/`.

## Rủi ro còn mở
§0A.3–0A.4 của đặc tả. Không gửi lệnh tới RCS/AGV/PLC thật.
