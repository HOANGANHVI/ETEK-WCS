# CR-138 – Tắt hàng đợi FIFO theo phạm vi (xử lý như app tham khảo)

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-06: "Chúng ta xử lý như app kia được không? Tôi sợ đưa hàng đợi nhiều khi phát sinh các lỗi rất khó xử lý") |
| **Thay đổi** | CR-040 (D-12, D-13), CR-099: FIFO nghiêm ngặt trong Queue Ordering Scope |
| **Cách làm** | Tuỳ chọn `RouteEngine:FifoQueueEnabled`, **mặc định `false`**. Không xóa mã, không migration; bật lại bằng cấu hình |

## Hành vi khi tắt (mặc định)
- Yêu cầu không còn bị giữ phía sau yêu cầu cũ hơn cùng phạm vi (`QUEUE_BEHIND`), không chờ khai báo phạm vi (`SCOPE_UNDETERMINED` biến mất), chặng không bị giữ lại khi gửi sang RCS (`LEG_QUEUED`).
- Chống tranh tài nguyên vẫn do giữ chỗ rack / chỗ trống (reservation + row version) và quy tắc một AGV một lệnh; hai lệnh không bao giờ lấy cùng rack hoặc cùng chỗ.
- Số thứ tự đến (`QueueSequence`) vẫn được cấp và hiển thị; giao diện chỉ hiện "phạm vi" khi lệnh có phạm vi. Lệnh đang chờ vì hàng đợi sẽ chạy ở lượt xét kế tiếp.
- Trang Quy trình vẫn cho Admin khai báo phạm vi (không có tác dụng khi FIFO tắt).

## Rủi ro / rollback
Thứ tự phục vụ khi nhiều lệnh tranh một tài nguyên theo thứ tự xét của engine (gần với thứ tự tạo), không còn bảo đảm tuyệt đối. Rollback: đặt `RouteEngine__FifoQueueEnabled=true`.

## Kiểm thử
Test mới `CR138_with_the_FIFO_queue_off...`; các test FIFO cũ chạy với cờ bật (Harness). Hai test có sẵn lỗi từ trước (`Only_a_Published_and_Ready...`, `One_request_can_be_followed...`) không do thay đổi này.
