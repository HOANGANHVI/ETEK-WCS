# CR-099 – Lệnh thiếu rack hoặc đích không chặn các lệnh sau trong cùng phạm vi

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-02). **Đã triển khai, đã merge vào `main`** (82c694a, merge 6bc1425), áp dụng trên máy phát triển 2026-12-02 |
| **Yêu cầu** | Log 2026-12-01: lệnh `E2` thiếu rack đứng đầu phạm vi 10 hơn hai giờ, chặn mọi lệnh sau |
| **Nền** | CR-040 (D-13: hàng đợi tuần tự nghiêm ngặt trong một phạm vi), OQ-58 (không vượt khi lệnh đầu bị chặn) |

## Thay đổi quy tắc đã duyệt trước đây

Trước: lệnh sau trong phạm vi luôn chờ lệnh cũ hơn còn cần tài nguyên, kể cả khi lệnh cũ bị chặn. **Nay (quyết OQ-58):** nếu lệnh cũ hơn **chưa có chặng nào và chỉ thiếu rack nguồn hoặc đích** (`SourceUnavailable`, `DestinationUnavailable`), lệnh sau **không phải chờ** nó.

| Tình huống | Hành vi |
|---|---|
| Lệnh cũ thiếu rack hoặc đích, lệnh sau chạy được | Lệnh sau chạy |
| Tài nguyên của lệnh cũ có sẵn nhưng nó chưa được xét lượt này | Lệnh sau **chờ**; lệnh cũ lấy trước (không bị lệnh mới đến chen vào chỗ vừa trống) |
| Lệnh cũ chờ vì lý do khác (AGV bận, chờ điều kiện, giữ do quy trình chưa Ready, chưa khai phạm vi) | Giữ thứ tự nghiêm ngặt như cũ |
| Hai chiều ngược nhau trong một phạm vi (lệnh cũ chờ chỗ mà chỉ lệnh mới giải phóng) | Hết khóa: lệnh mới chạy |

Có thể quay lại cách cũ bằng cấu hình `RouteEngine:PassOrdersBlockedForResources = false`. Sự kiện `QUEUE_PASSED_BLOCKED` ghi vào lịch sử lệnh.

## Rủi ro

Lệnh cũ có thể chờ lâu hơn nếu các lệnh sau liên tục dùng tài nguyên mà nó cần; vẫn được xét trước ở mỗi lượt và lấy ngay khi tài nguyên có sẵn.

## Ảnh hưởng

Mã: `RouteEngine`, `RoutingRepository`, tùy chọn `RouteEngineOptions`. Test cập nhật: `Cr040QueueSimulationRackTests`, `Cr042ApprovedDecisionsTests` (các ca mô tả hàng đợi tuần tự nghiêm ngặt). Không migration; PH2-05 / 06 (trao đổi rack) không đổi. Rollback: đặt cấu hình về `false`, hoặc triển khai lại bản trước.

## Kiểm thử

Ngày 2026-12-02, PLC và RCS giả lập: toàn bộ test backend 1551 / 1560 đạt; 9 lỗi đều đã có sẵn trên `main`, không có lỗi mới. Ba test mô tả hàng đợi nghiêm ngặt đã được cập nhật; hai ca mới kiểm tra việc vượt lệnh thiếu nguồn, thứ tự khi có rack và cấu hình tắt. Chưa kiểm với PLC và RCS thật.
