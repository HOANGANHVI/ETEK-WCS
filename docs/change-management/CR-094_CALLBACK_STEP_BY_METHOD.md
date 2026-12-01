# CR-094 – Xác định AMR vào / ra trạm theo tên method

| | |
|---|---|
| **Trạng thái** | `APPROVED` phương án A (chủ dự án 2026-12-01). **Đã triển khai, đã merge vào `main`** (3c46fef, merge 8c618fa), áp dụng trên máy phát triển 2026-12-01 |
| **Yêu cầu** | Chủ dự án, 2026-12-01: dùng tên method để biết AMR đứng ngoài trạm xin vào hay đã ra. Vào: `X1_1` + `applyToAgv`; ra: `X1_1` + `release`; áp dụng tương tự cho mọi quy trình |

## Quy tắc

| Bước | Nhận callback |
|---|---|
| 1 | Khớp cả method và vị trí của điểm lấy / điểm thả: như trước |
| 2 | Không khớp vị trí: nhận theo **method**, cho phần đang chờ đúng callback đó. "Tới" (`applyToAgv` điểm lấy, `applyFromAgv` điểm thả) khi bước chờ AMR; "ra" (`release`) khi AMR đã được cho vào (đã yêu cầu continueTask) |
| 3 | Bỏ qua (chỉ ghi lại) khi vị trí là điểm chờ hoặc mã trạm của **điểm kia** trong cùng chặng |

Nhận theo bước 2 được ghi vào lịch sử lệnh, kèm vị trí mong đợi. Điều kiện PLC, `continueTask` và ghi tồn kho không đổi.

## Rủi ro

Một callback đúng method nhưng gửi từ một điểm khác (không phải trạm kia) được chấp nhận. Với `release` gửi lặp bằng `reqCode` mới và vị trí lạ trong lúc AMR đang ở trạm, WCS hiểu là AMR đã ra. PLC vẫn phải báo hoàn tất trước khi ghi tồn kho.

## Ảnh hưởng

Mã: `RcsPlanHandshake`. Chỉ quy trình có kế hoạch RCS ở chế độ Real. Database, API, giao diện: không đổi. Rollback: triển khai lại bản trước.

## Kiểm thử

Ngày 2026-12-01, PLC và RCS giả lập: toàn bộ test backend 1544 / 1553 đạt; 9 lỗi đều đã có sẵn trên `main`, không có lỗi mới. Chưa kiểm với RCS thật.
