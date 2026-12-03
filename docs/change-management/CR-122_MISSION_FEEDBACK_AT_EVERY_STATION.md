# CR-122 – Mission_Feedback tại mọi trạm PLC theo code mẫu WCS-Test

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "Tham khảo theo code mẫu, nếu nó chính xác thì áp dụng với toàn bộ các trạm như nhau đi"; "Duyệt CR-122 merge, push git"; số AMR (làm rõ cùng ngày): "Mã AGV gửi lên trên RCS khi tạo lệnh … lấy theo khai báo quy trình RCS theo PLC (nếu có), trường hợp không có thì để trống cho RCS tự chọn"; "mã AGV gửi cho PLC khi handshake thì theo thứ tự 1,2,3 (đánh số số lượng AGV nhận đc từ RCS gán thứ tự)"). **Đã triển khai, đã merge vào main (`d30caea`, 2026-12-03); số AMR cho PLC sửa theo làm rõ của chủ dự án cùng ngày** |
| **Nguồn tham khảo** | Ứng dụng test `WCS-Test-main` (chủ dự án cung cấp), `AgvInterface.Core/Services/HandshakeCoordinator.cs`: `HandleAgvArrivingAtDoorAsync`, `ActivateDualPhaseDropAsync` |

## Vấn đề

- Hiện trường 2026-12-03: AMR tới D1 (luồng một chiều A3 → D1, CR-121) nhưng giao tiếp PLC tại D1 không như X1/X2/E1.
- WCS chỉ ghi `Mission_Feedback` cho trạm **phát sinh lệnh** (CR-098, `RealPlcCycle.FeedbackAsync`). Trạm chỉ báo nhận rack (D1 = 2), trạm đích của chặng, không bao giờ nhận số AMR.
- Code mẫu: khi AMR tới cửa **bất kỳ** trạm (lấy hoặc thả rack), ghi `Mission_Feedback` = số AMR cùng với `AGV_Transfer` = 1 / 4.

## Thay đổi

- `RcsPlanHandshake.ArriveCoreAsync` (cả nhánh AMR tới khi bước đang tạm dừng): với mọi trạm có PLC, WCS ghi `Mission_Feedback` = số AMR cùng lúc với `AGV_RequestTranfer` = 1 / 4. Áp dụng như nhau cho mọi trạm máy / QC có PLC.
- Số gửi cho PLC: 1, 2, 3 theo thứ tự WCS nhận AMR từ RCS (đánh số CR-098, `RcsPlanService.AmrNumberAsync`), cho AMR mà RCS báo – giống trạm phát sinh lệnh. Chưa biết AMR: không ghi. Sự kiện `RCS_PLAN_FEEDBACK`.
- Mã AGV gửi lên RCS khi tạo lệnh không đổi: AGV chỉ định của kế hoạch RCS nếu có, nếu không để trống cho RCS tự chọn (CR-092).
- Không đổi: `Mission_Feedback` sớm ở trạm phát sinh lệnh (CR-098), các bước `PLC_ReaddyTranfer` / continueTask / `AGV_TranferCompleted` / `PLC_MissionCompleted`, kết thúc 0/0, lỗi 0/10 (CR-107). Không migration, không đổi API.
- Frontend: 2 mẫu câu tiếng Việt cho sự kiện mới (CR-120).

## Kiểm thử (rút gọn theo yêu cầu chủ dự án: ưu tiên push sớm)

- Mới: `Cr086RealPlcCycleTests.CR122_a_station_that_did_not_make_the_request_gets_the_AMR_number_when_the_AMR_arrives` – E2 chỉ báo nhận: không ghi gì trước khi AMR tới; AMR tới E2 → `AGV_RequestTranfer` 4 và `Mission_Feedback` 2; kết thúc 0/0.
- `Cr086RealPlcCycleTests` + `Cr121ExchangeOneWayTests`: 39/39 đạt. `npm run i18n:check` đạt. Bộ test backend đầy đủ chưa chạy cho CR-122.

## Rủi ro / rollback

- Trạm QC chỉ được handshake khi vị trí được cấu hình có PLC (`RequiresPlcPermission`); cấu hình vị trí không đổi trong CR này.
- Rollback: revert commit.
