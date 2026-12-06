# CR-132 – Trạm yêu cầu tiếp không cần chờ WCS hoàn thành lệnh

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-06: "lúc đó là yêu cầu mới thật sự, bản chất các trạm sẽ không cần tác vụ WCS phải hoàn thiện mới được gửi lệnh mới") |
| **Thay đổi một phần** | CR-101 (một lệnh chưa xong mỗi trạm), CR-131 (yêu cầu khác loại bị hoãn) |

## Thay đổi

- Lệnh chưa xong của trạm chỉ còn giữ yêu cầu mới của chính trạm đó **khi phần việc của trạm trong lệnh chưa xong**:
  - yêu cầu lấy rack (1): chưa có `PickConfirmedAt` ở trạm;
  - yêu cầu nhận rack (2): chưa có `DropConfirmedAt` ở trạm;
  - lệnh chưa tới trạm (đang chờ, chưa có chặng): coi là chưa xong.
- Sau khi phần việc của trạm xong, một lần kích hoạt mới của `PLC_MissionRequest` (về 0 rồi lên 1 hoặc 2) tạo lệnh riêng ngay, dù lệnh cũ còn chạy (rack đang trên đường tới trạm kia).
- Trước đó: cùng loại bị bỏ (`STATION_REQUEST_OPEN`), khác loại được giữ (`STATION_REQUEST_DEFERRED`, CR-131).
- Không đổi: tín hiệu giữ nguyên không tạo lệnh thứ hai; chống nảy (CR-101); trạm đang có giao dịch cổng (`PORT_BUSY`); khóa yêu cầu theo thời điểm đổi tín hiệu; PER_AGV; WCS sở hữu tồn kho; không ghi PLC.
- Repository: thêm `ListOpenOrdersByKeyPrefixAsync` (kèm chặng). Không migration, không đổi API.

## Kiểm thử

- Mới: `Cr086RealPlcCycleTests.CR132_*` (3 test: yêu cầu nhận 2 sau khi lấy rack xong tạo lệnh ngay; Pick mới tạo lệnh; yêu cầu trước khi phần của trạm xong vẫn bị bỏ) và `CR131_*` (hoãn khi lệnh chưa tới trạm).
- Hồi quy 75/75: Cr073, 077, 079, 083, 086, 097, 100, 101, 107, 108, 121, 122.

## Rủi ro / rollback

- Nếu PLC báo 1 lần nữa trong khi rack cũ chưa rời trạm trên thực tế, WCS dựa vào `PickConfirmedAt`: chỉ sau khi xác nhận lấy rack mới nhận yêu cầu mới.
- Một trạm có thể có hai lệnh chưa xong cùng lúc (lệnh cũ đang đi thả, lệnh mới). Khóa tài nguyên rack, chỗ và AGV vẫn bảo vệ như trước.
- Rollback: revert commit.
