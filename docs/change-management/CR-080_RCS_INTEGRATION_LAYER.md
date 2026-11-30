# CR-080 – Lớp tích hợp RCS dùng chung và Dòng thời gian thực thi

| | |
|---|---|
| **Trạng thái** | `APPROVED S1, S2 + bổ sung Timeline – ĐÃ HIỆN THỰC, kiểm trên RCS giả lập và Simulator – ĐÃ MERGE VÀO MAIN (334dec2, merge d4dca8a) và áp trên máy cục bộ 2026-11-30. S3, S4 CHƯA DUYỆT` |
| **Nguồn phê duyệt** | Chủ dự án, 2026-11-30 (hai chỉ thị: duyệt D-1…D-3; bổ sung "Unified Execution Timeline & Communication Trace") |
| **Migration** | `AddRcsIntegration`, `AddExecutionTrace` (chỉ thêm bảng, cột, index) |
| **Thiết kế** | `../reports/RCS_INTEGRATION_DESIGN.md` |
| **Kết quả** | `../reports/CR-080_RESULTS.md` |

## Quyết định

| Mã | Quyết định |
|---|---|
| D-1 | Duyệt: callback đã xác thực phải lưu bền trước khi trả `code 0`; method lạ hoặc chưa khớp vẫn lưu và đưa vào đối soát |
| D-2 | Duyệt: tách WCS Session ID, taskCode do WCS sinh và RCS Task ID; RCS Task ID là định danh chính thức cho continueTask |
| D-3 | Duyệt: continueTask bị từ chối hoặc chưa rõ kết quả thì giữ Task, AGV, Rack, Reservation |
| D-4 | Đồng ý có điều kiện: đặt method riêng cho từng bước để thử E3; không suy nghĩa từ tên |
| D-5 | Tạm giữ xác nhận Pick/Drop bởi người vận hành ở Real Mode |

## Điều kiện kèm theo

1. Không đóng session thành công chỉ vì callback `release`, PLC MissionCompleted hoặc RCS Completed.
2. Không tự gửi lại continueTask; không dùng `reqCode` mới; tự retry chưa bật cho đến khi có E4.
3. Không thay đổi Real RCS/PLC, không gửi lệnh thật, không dùng `D1496`–`D1499` làm IO Map.
4. Chưa triển khai S3 trước khi xem E3–E6 và dữ liệu RCS/PLC.
5. Không commit, push, merge, bật Real Mode khi chưa có chỉ thị; không đưa dữ liệu nhạy cảm vào repository public.

## Phạm vi

| Bước | Nội dung | Trạng thái |
|---|---|---|
| S1 | Session, hộp thư callback, correlation, Task ID từ `data` | Đã làm |
| S2 | Outbox continueTask, giữ tài nguyên, theo dõi trạng thái, quyết định của Admin | Đã làm (API; chưa có màn hình thao tác) |
| Timeline | Dòng thời gian theo lệnh / nhiệm vụ, giá trị trước / sau, tín hiệu PLC, tìm kiếm | Đã làm |
| E3 | Công cụ ghi callback và kịch bản thử | Đã chuẩn bị, chưa chạy |
| S3, S4 | Trigger engine; nguồn bằng chứng Pick/Drop | Chưa duyệt |

## Thay đổi hành vi so với trước

- Callback method ngoài tài liệu và callback không khớp task: trước trả `code 1`, nay lưu và trả `code 0` (thay quy tắc tương ứng của CR-030).
- Chế độ Real: continueTask gửi một lần; bị từ chối không còn làm task Failed; status `executing` không còn được coi là đã nhận.
- Chế độ Simulator: không đổi hành vi điều phối.

## Rollback

Tắt `Rcs:RealDispatch` để toàn bộ phần S1/S2 không hoạt động; Timeline chỉ đọc. Migration chỉ thêm nên bản trước chạy được trên database đã nâng cấp.
