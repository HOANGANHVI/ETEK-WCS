# CR-108 – Chỉ tạo Task RCS khi cả cặp trạm vẫn còn yêu cầu

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "duyệt CR-108", chọn tự hủy như app test). **Đã triển khai, đã merge vào `main`** (29bef08, merge 6fd3d58), áp dụng trên máy phát triển 2026-12-03 |
| **Yêu cầu** | Chủ dự án 2026-12-03: giữ mô hình hàng đợi của WCS, thêm quy tắc theo tinh thần app test: chỉ chạy khi cả điểm lấy (1) và điểm thả (2) còn yêu cầu; khi lệnh chờ mất yêu cầu thì tự hủy hoặc làm đơn giản như app test |

## Hiện trạng (code)

- Điểm lấy báo 1 → tạo lệnh nội bộ ngay; chưa có điểm thả đủ điều kiện → lệnh **Chờ**.
- Điểm thả báo 2 (không có quy trình nào lấy kệ cho nó) → ghi một *yêu cầu nhận kệ* (`StationReceiveRequest`, CR-079), dùng khi định tuyến.
- Tín hiệu về 0: chỉ ghi log `REQUEST_RESET – Nothing running is cancelled`. Lệnh đang chờ và yêu cầu nhận kệ **không bị hủy**, nên có thể được dùng sau này dù trạm không còn yêu cầu.

## Đề xuất (chỉ áp dụng cho quy trình có kế hoạch RCS dùng PLC thật: Shadow / Live)

1. **Điểm lấy hạ yêu cầu khi lệnh còn chờ** (chưa có Task RCS): WCS **tự hủy** lệnh chờ (`ORDER_CANCELLED`, lý do `REQUEST_WITHDRAWN`), nhả mọi giữ chỗ. Không có gì gửi RCS/PLC (chưa có Task). Giống app test: không đủ cặp thì không có gì tồn tại.
2. **Điểm thả hạ yêu cầu 2**: yêu cầu nhận kệ còn mở của trạm đó được **đóng** (`RECEIVE_REQUEST_WITHDRAWN`). Lệnh của điểm lấy (nếu có) vẫn chờ trạm khác hoặc lần báo 2 kế tiếp.
3. **Kiểm tra lại ngay trước khi tạo Task RCS**: đọc giá trị PLC_MissionRequest mới nhất WCS đã đọc (chất lượng tốt) của điểm lấy (phải = 1) và của điểm thả là trạm PLC (phải = 2, trừ khi kế hoạch bật *SkipReceiveRequest*). Không khớp → không gửi, áp dụng mục 1 / 2.
4. Đã có Task RCS rồi mới mất yêu cầu → giữ cách của CR-107 (tạm dừng, người vận hành Tiếp tục / Hủy).

## Quyết định khi triển khai

- **Chống dội (theo CR-101):** trạm phải bỏ yêu cầu liên tục ít nhất `RouteEngine:RequestRepeatSeconds` (5 s) thì mới hủy lệnh chờ / đóng yêu cầu nhận kệ. Tín hiệu về 0 trong chốc lát rồi bật lại là "dội", không hủy. Lý do: hủy ngay sẽ mâu thuẫn với quy tắc chống dội đã duyệt của CR-101 (test CR-101 giữ nguyên).
- Không áp dụng cho trao đổi kệ trực tiếp (A3/A4, D1/D2 – CR-073) và cho chế độ mô phỏng.
- Cờ `RouteEngine:CancelWaitingOnWithdraw` (mặc định `true`); `false` = hành vi trước CR-108.

## Ảnh hưởng

| Hạng mục | Ảnh hưởng |
|---|---|
| Nghiệp vụ | Lệnh chờ bị hủy khi trạm lấy rút yêu cầu; yêu cầu nhận kệ bị đóng khi trạm thả rút yêu cầu |
| Dữ liệu / migration | Không cần migration (dùng trạng thái có sẵn: Cancelled, đóng StationReceiveRequest) |
| API | Không đổi |
| PLC | Không ghi thêm gì (chưa có Task thì chưa ghi AGV_ / Mission_Feedback) |
| RCS | Bớt Task gửi sai; không gọi thêm API |
| Giao diện | Lý do hủy / đóng hiện trong lịch sử lệnh; danh sách chờ tạo lại (CR-101) không liệt kê lệnh hủy vì rút yêu cầu |
| Chế độ mô phỏng, quy trình không dùng PLC thật | Không đổi |
| Luật được bảo vệ | PER_AGV, BP-04, tồn kho WCS, A3/A4–D1/D2 (CR-073), không bind kệ: không đổi |

## Kiểm thử

Ngày 2026-12-03 (mock RCS, PLC trong bộ nhớ): `Cr086RealPlcCycleTests` 33/33 đạt, 4 test mới: lệnh chờ bị hủy khi trạm lấy bỏ yêu cầu ≥ 5 s (về 0 chốc lát thì không); yêu cầu nhận kệ bị bỏ thì không mang kệ tới; lệnh chờ chạy ngay khi trạm thả báo 2; đã có Task thì theo tạm dừng CR-107. Kiểm tra lại ngay trước khi gửi RCS là lớp bảo vệ thêm: trong luồng PLC thật lệnh được định tuyến và gửi trong cùng một vòng nên chưa có test riêng tạo được tình huống này.

## Rủi ro

- Trạm bỏ yêu cầu dưới 5 s rồi báo lại: lệnh chờ giữ nguyên (chống dội). Bỏ yêu cầu ≥ 5 s: lệnh chờ bị hủy, báo lại sẽ tạo lệnh mới.
- Rollback: tắt bằng cấu hình `RouteEngine:CancelWaitingOnWithdraw = false` (mặc định bật).
