# CR-121 – Đổi rack A3/A4 ↔ D1/D2: thêm chuyến một chiều khi trạm bên kia báo nhận rack

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "A3 gửi lệnh 1 yêu cầu Pick rack đầy. D1 gửi 2 … nó phải ghép được cặp"; "A3 bằng 2, D1 hoặc D2 bằng 1 thì tạo đơn pick từ D1,D2 qua A3 (tương tự A4)"; chọn: chuyến một chiều, cần cả hai tín hiệu, giữ đổi rack khi cả hai trạm báo 1; "Duyệt CR-121"). **Đã triển khai trên nhánh `feature/cr-121-exchange-one-way`, chưa merge** |
| **Thay đổi** | CR-073 (PH2-05/PH2-06, quy tắc được bảo vệ ở CLAUDE.md mục 2) |

## Quy tắc mới

| A3/A4 | D1/D2 | WCS |
|---|---|---|
| `1` (giao rack đầy) | `1` (giao rack rỗng) | Đổi rack 2 chiều, 2 AMR – như CR-073, **được ưu tiên** |
| `1` (giao rack đầy) | `2` (trạm trống, cần nhận rack) | Chuyến một chiều: rack đầy A3/A4 → D1/D2 (PH2-05) |
| `2` (trạm trống, cần nhận rack) | `1` (giao rack rỗng) | Chuyến một chiều: rack rỗng D1/D2 → A3/A4 (PH2-06) |
| chỉ một bên | – | Lệnh chờ (`EXCHANGE_NO_PARTNER`), không AMR nào chạy |

- `PLC_MissionRequest`: 1 = Pick, 2 = Drop như IO map; không đổi handshake. `2` tại trạm không tạo lệnh, WCS ghi yêu cầu nhận (CR-079). Có cả lệnh đối ứng và trạm báo `2`: chạy đổi rack.
- Chuyến một chiều theo đường thường (như PH2-13/14): chọn và giữ chỗ đích **trước khi** lấy rack, chỉ ở trạm thực sự báo nhận (yêu cầu nhận hoặc lệnh cấp hàng chưa xuất phát; trạm chỉ trống không tính, kể cả khi kế hoạch RCS cho phép "chỉ cần trống"); khi thả rack yêu cầu nhận được đóng; vẫn theo hàng đợi FIFO (CR-040), AGV, giữ chỗ cổng như mọi lệnh.
- Đổi rack đang chạy (`EXCHANGE_BUSY`) không chặn chuyến một chiều; quy tắc "một đổi rack tại một thời điểm" chỉ áp cho đổi rack.
- `PLC_ReaddyTranfer` theo quy tắc chung của mọi cổng (chủ dự án 2026-12-03): 1 = cho phép Pick, 2 = cho phép Drop, 10 = lỗi. AMR vào D1 lấy rack chờ 1, vào D1 thả rack chờ 2. Không thay đổi.
- Chỉ áp dụng khi `RouteEngine:RequireReceiveRequest = true` (mặc định); tắt thì chỉ còn đổi rack như CR-073.

## Mã nguồn

- `RouteEngine.Exchange.cs`: `StartExchangeAsync` trả NULL khi không đổi rack được mà một đích đang báo nhận → lệnh đi đường một chiều; `OneWayAsync`.
- `RouteEngine.cs`: nhánh gọi; chọn đích cho lệnh nhóm đổi rack chỉ ở trạm báo nhận; đóng yêu cầu nhận cho lệnh không thuộc một lần đổi rack (`ExchangeId is null`).
- `RouteEngine.Receive.cs`: `AskedToReceiveAsync`.
- Không migration, không đổi API, không đổi PLC handshake, không đổi quy trình khác.

## Kiểm thử (2026-12-03)

- `Cr121ExchangeOneWayTests` (5, PostgreSQL thật): A3=1 + D1=2 một chiều và đóng yêu cầu nhận; A4=2 + D2=1 một chiều; cả hai báo 1 → đổi rack dù D2 đang báo nhận; chỉ báo nhận thì không tạo lệnh; trong lúc đổi rack khác chạy, lệnh một chiều theo hàng đợi rồi chạy.
- Hồi quy: `Cr073RackExchangeTests`, `Cr079ReceiveRequestTests` đạt nguyên trạng; toàn bộ bộ test backend.

## Rủi ro / rollback

- Chuyến một chiều cần tồn kho WCS ghi trạm nhận trống (nếu không `2` bị từ chối `STATION_OCCUPIED`).
- Rollback: revert commit.
