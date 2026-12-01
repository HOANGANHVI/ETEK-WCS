# CR-100 – Không ghi giá trị cũ xuống PLC

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-01). **Đã triển khai, đã merge vào `main`** (ab32887, merge 3689572), áp dụng trên máy phát triển 2026-12-01 |
| **Yêu cầu** | Log 2026-12-01 17:57: khi mở quyền ghi, WCS gửi dồn các `Mission_Feedback` tồn của lệnh đã kết thúc |

## Quy tắc

- Cùng một thanh ghi chỉ ghi **giá trị mới nhất** đang chờ; `AGV_RequestTranfer` và `AGV_TranferCompleted` của một trạm dùng chung thanh ghi nên tính là một.
- `Mission_Feedback` của lệnh đã kết thúc, chờ quá 30 giây (`RouteEngine:StaleWriteSeconds`): hủy.
- Tín hiệu `AGV_` của lệnh đã kết thúc: hủy (có từ trước). Giá trị của bước đang chờ thật: tiếp tục thử lại.
- Giá trị hủy hiện ở khung *Tín hiệu PLC thật* kèm lý do.

## Ảnh hưởng

Mã: `RealPlcCycle`. Không migration; RCS và giá trị tín hiệu không đổi. Rollback: triển khai lại bản trước.

## Kiểm thử

Ngày 2026-12-01, PLC và RCS giả lập: toàn bộ test backend 1550 / 1559 đạt; 9 lỗi đều đã có sẵn trên `main`, không có lỗi mới. Giao diện build, các bộ test và kiểm tra trình duyệt trên bản sao database đạt. Chưa kiểm với PLC và RCS thật.
