# CR-140 – Lệnh ghép cặp mồ côi và cảnh báo trạm bị giữ

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-07: "duyệt CR-140 theo hướng A+B") |
| **Nguồn** | Gói chẩn đoán WCS_SystemDiagnostic_ALL_20261207_051144_V4 (bản 009503d) |
| **Thay đổi** | CR-108 (rút lệnh chờ khi trạm bỏ yêu cầu): bỏ ngoại lệ cho lệnh ghép cặp CR-073 chưa có chặng. Trang Hỗ trợ vận hành (CR-139): hai kiểm tra mới |

## Vấn đề quan sát được
Lệnh PH2-05 `e961d7ab` của A4 (đưa rack) chờ đối tác; A4 bỏ yêu cầu rồi chuyển sang xin nhận rack. WCS không rút lệnh cũ vì `PairRuleAsync` loại mọi lệnh có `ExchangeGroup`. Lệnh mồ côi vẫn đứng đầu hàng đợi (QUEUE_STALLED) và sau đó giữ cổng A4 (PORT_HELD). Ngoài ra lệnh cũ của D2/D1 kẹt ở AgvAssigned nhiều giờ và chỉ phát hiện khi Admin tra tay.

## A – Rút lệnh ghép cặp mồ côi
Lệnh của nhóm ghép cặp được rút theo CR-108 khi trạm bỏ yêu cầu, **chỉ khi chưa có chặng nào** (chưa ghép cặp, chưa gửi RCS). Khi cặp đã bắt đầu (cả hai chặng đã tạo) hoặc đã gửi RCS, quy tắc CR-073 giữ nguyên: không bao giờ rút một chiều. Hàm `RouteEngine.MayWithdrawWhileWaiting`.

## B – Hai cảnh báo trên trang Hỗ trợ vận hành (chỉ báo, không tự hủy)
- `SUP_STATION_HELD`: giao dịch trạm chưa kết thúc quá `Support:StuckMinutes` (mặc định 30).
- `SUP_ORDER_ORPHAN`: lệnh PLC đang chờ, chưa có chặng, mà tín hiệu yêu cầu của trạm đã khác giá trị của lệnh hơn 1 phút.
Mỗi cảnh báo kèm trạm, trạng thái, số phút, 8 ký tự đầu mã lệnh và đề xuất xử lý (gồm lưu ý: yêu cầu bị từ chối khi trạm còn bị giữ không tự được nhận lại, phải đặt lại tại trạm).

## Tác động
Không migration, không đổi API (chỉ thêm mã cảnh báo), không đổi PLC/RCS. PER_AGV, BP-04, tồn kho WCS, CR-073/CR-121 (ghép cặp, một chiều) không đổi. Rollback: hoàn tác thay đổi nhỏ trong `RouteEngine.WithdrawRequestAsync`.

## Kiểm thử
`Cr140OrphanExchangeTests` (lệnh ghép cặp đứng một mình được rút; cặp đã bắt đầu không bao giờ rút), `Cr139SupportTests` (cảnh báo mới), hồi quy Cr073/Cr121/Cr086 (CR-108, 131, 133)/Cr079/Cr101/Cr040: đạt, trừ hai test lỗi có sẵn (`Only_a_Published_and_Ready…`, `One_request_can_be_followed…`).

## Chưa kiểm chứng
Việc rút thực tế lệnh PH2-05 qua chu trình PLC thật chưa chạy được trong test (cần dựng đủ trạm A3/A4/D1/D2 với PLC); phần quyết định được kiểm bằng test đơn vị, phần còn lại dùng lại đường rút lệnh của CR-108 đã có test.
