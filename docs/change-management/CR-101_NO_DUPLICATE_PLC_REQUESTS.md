# CR-101 – Không tạo trùng lệnh từ tín hiệu PLC; danh sách chờ xác nhận

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-01). **Đã triển khai, đã merge vào `main`** (ab32887, merge 3689572), áp dụng trên máy phát triển 2026-12-01 |
| **Yêu cầu** | Chủ dự án, 2026-12-01 |

## Quy tắc (PLC thật)

| Tình huống | WCS làm |
|---|---|
| Tín hiệu bật, trạm không có lệnh dang dở | Tạo lệnh |
| Bật lại trong 5 giây kể từ lần được tính (`RouteEngine:RequestRepeatSeconds`) | Không tính (`REQUEST_BOUNCE`) |
| Lệnh của trạm chưa kết thúc | Không tạo thêm, không thử lại (`STATION_REQUEST_OPEN`). Ghi nhận "xin nhận rack" vẫn được ghi khi không quy trình nào gọi rack cho trạm |
| Lệnh hoàn tất, bật lại | Tạo lệnh mới |
| Lệnh lỗi / hủy, bật lại | Tạo lệnh mới |
| Lệnh lỗi / hủy, tín hiệu vẫn giữ | Vào danh sách **Chờ xác nhận tạo lại**: *Tạo lại* hoặc *Bỏ* (Admin, ghi nhật ký) |
| Tín hiệu về 0 | Không còn trong danh sách |

Mốc 5 giây giữ trong bộ nhớ: sau khi khởi động lại, lần bật đầu tiên được tính. Mô phỏng PLC không đổi.

## Ảnh hưởng

Mã: `RealPlcCycle`, `PlcSignalHandshake`, `RcsPlanService`, trang *Quy trình RCS theo PLC*. API mới `POST /api/rcs-plans/plc/stations/{station}/dismiss`; `GET /api/rcs-plans/plc` thêm `pending`. Không migration. Rollback: triển khai lại bản trước.

## Kiểm thử

Ngày 2026-12-01, PLC và RCS giả lập: toàn bộ test backend 1550 / 1559 đạt; 9 lỗi đều đã có sẵn trên `main`, không có lỗi mới. Giao diện build, các bộ test và kiểm tra trình duyệt trên bản sao database đạt. Chưa kiểm với PLC và RCS thật.
