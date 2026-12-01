# CR-098 – Ghi Mission_Feedback ngay khi RCS giao Task, WCS tự đánh số AMR

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-01). **Đã triển khai, đã merge vào `main`** (18117fa, merge 1d3abf6), áp dụng trên máy phát triển 2026-12-01 |
| **Yêu cầu** | Chủ dự án, 2026-12-01: ghi `Mission_Feedback` khi AGV nhận nhiệm vụ; giá trị là số thứ tự AGV 1-3 (WCS tự xây dựng), lỗi ghi 10 |

## Thay đổi

- Khi chặng của một yêu cầu đã gửi mà chưa biết AMR, WCS hỏi `queryTaskStatus` (2 giây một lần). Chỉ nhận mã AMR của Task **đang thực hiện** (hoặc đã xong); Task còn xếp hàng chưa tính.
- WCS tự đánh số AMR theo thứ tự gặp: số trống tiếp theo trong 1-3, lưu vào bảng AMR (cấu hình chung, hoặc của quy trình có cấu hình riêng). Số Admin đã nhập được giữ.
- AMR thứ tư, lệnh lỗi hoặc hủy: `10`. Chưa có AMR: `0`.
- `AGV_RequestTranfer`, `AGV_TranferCompleted`: không đổi.

> Quyết định D-2: `Mission_Feedback` không mang `RobotCode`. Giá trị ghi là **số thứ tự** do WCS cấp theo yêu cầu của chủ dự án; ý nghĩa 1-3 cần được phía PLC thống nhất trước khi dùng để điều khiển.

## Ảnh hưởng

Mã: `RealPlcCycle`, `RcsPlanService`, chuỗi giao diện. Thêm lời gọi đọc `queryTaskStatus` tới RCS. Không migration; không gửi thêm lệnh nào. Rollback: triển khai lại bản trước.

## Rủi ro

Chưa kiểm với RCS-2000 thật: nếu RCS không trả `agvCode` hoặc trạng thái `2` thì số AMR vẫn được ghi khi có callback như trước.

## Kiểm thử

Ngày 2026-12-01, PLC và RCS giả lập: toàn bộ test backend 1547 / 1556 đạt; 9 lỗi đều đã có sẵn trên `main`, không có lỗi mới. Giao diện build, các bộ test và kiểm tra chuỗi đạt. Chưa kiểm với RCS và PLC thật.
