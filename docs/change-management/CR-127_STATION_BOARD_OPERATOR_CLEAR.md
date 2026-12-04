# CR-127 – Bảng trạm PLC và quyền xử lý nhanh của Operator

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-04: "mục tiêu giảm thao tác cho người vận hành, người ta sẽ không thường trực để đọc thông báo đâu, nếu có lỗi cũng phải xử lý nhanh"; "CR-127 duyệt"; "Còn lại không xử lý"). **Đã triển khai trên nhánh `feature/cr-127-station-board`, chưa merge** |
| **Nguồn tham khảo** | WCS-Test-main: khối trạm và nút "Hủy & Reset (0/0)" |

## Thay đổi

- Trang Vận hành: **Bảng trạm PLC** – mỗi trạm một ô (dùng được trên máy tính bảng), tự làm mới 3 giây và theo sự kiện lệnh. Ô hiện: trạng thái (Rảnh / Đang chạy / Lỗi PLC (10) / Lỗi / Mất yêu cầu / Chờ cho AMR vào / Đang báo lỗi), chờ quá lâu, AMR trong trạm, lệnh và bước, các giá trị PLC_MissionRequest / Ready / Completed WCS đọc và AGV_ / Mission_Feedback WCS đã ghi. Ô đỏ / vàng = cần xử lý; số trạm cần xử lý ở đầu bảng.
- **Một nút mỗi trạm**, có xác nhận hiện trường an toàn và lý do (điền sẵn): bước lỗi → reset; bước AMR chưa vào → hủy (cả hai: cancelTask, AGV_ / Mission_Feedback = 0, CR-107); AMR đã vào trạm → hủy lệnh cùng RCS rồi Cần đối soát (CR-124).
- **Operator** được: dùng nút của bảng trạm; hủy / reset bước (`ManualAsync` cancel / reset); nút **Hủy lệnh** trong chi tiết lệnh (`POST /api/routing/orders/{id}/cancel` chuyển từ Admin sang Operator + Admin). Các thao tác thủ công khác (đã tới, đã rời, thử lại, cho vào, tiếp tục) vẫn chỉ Admin.
- API mới (Operator, Admin): `GET /api/operations/stations`, `POST /api/operations/stations/{station}/clear` (audit `STATION_CLEAR`). Lỗi `STATION_NOTHING_TO_CLEAR`.
- Không migration. Không đổi nghiệp vụ hủy / reset (dùng lại CR-107 / CR-124). Không làm: cảnh báo bật lên, form sửa task, tự hủy khi mất yêu cầu (chủ dự án: "Còn lại không xử lý").

## Kiểm thử

- Mới: `Cr086RealPlcCycleTests.CR127_*` (Operator reset trạm lỗi 10 bằng nút, không dùng được thao tác Admin khác; hủy bước trước khi AMR tới → lệnh Cancelled; AMR đã vào trạm → hủy lệnh cùng RCS, Cần đối soát).
- Hồi quy Cr086 / Cr073 / Cr121 / Routing / Auth / Cr010Api / Cr041: 181/182, lỗi còn lại thuộc baseline.
- Frontend: i18n:check, tsc, smoke (i18n, ops, reasons), vite build đạt; eslint = baseline.

## Rủi ro / rollback

- Operator nay hủy được lệnh và reset trạm: luôn có xác nhận an toàn, lý do và audit.
- Bảng trạm chỉ đọc dữ liệu PLC thật mà WCS lưu (không phải tín hiệu mô phỏng).
- Rollback: revert commit.
