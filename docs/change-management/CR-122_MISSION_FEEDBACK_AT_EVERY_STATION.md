# CR-122 – Mission_Feedback tại mọi trạm PLC theo code mẫu WCS-Test

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "Tham khảo theo code mẫu, nếu nó chính xác thì áp dụng với toàn bộ các trạm như nhau đi"; "Duyệt CR-122 merge, push git"; số AMR: "mặc định để trống, nếu có AGV chỉ định theo Quy trình RCS theo PLC thì lấy theo AGV được khai báo"). **Đã triển khai trên nhánh `feature/cr-122-feedback-at-every-station`, chưa merge** |
| **Nguồn tham khảo** | Ứng dụng test `WCS-Test-main` (chủ dự án cung cấp), `AgvInterface.Core/Services/HandshakeCoordinator.cs`: `HandleAgvArrivingAtDoorAsync`, `ActivateDualPhaseDropAsync` |

## Vấn đề

- Hiện trường 2026-12-03: AMR tới D1 (luồng một chiều A3 → D1, CR-121) nhưng giao tiếp PLC tại D1 không như X1/X2/E1.
- WCS chỉ ghi `Mission_Feedback` cho trạm **phát sinh lệnh** (CR-098, `RealPlcCycle.FeedbackAsync`). Trạm chỉ báo nhận rack (D1 = 2), trạm đích của chặng, không bao giờ nhận số AMR.
- Code mẫu: khi AMR tới cửa **bất kỳ** trạm (lấy hoặc thả rack), ghi `Mission_Feedback` = số AMR cùng với `AGV_Transfer` = 1 / 4.

## Thay đổi

- `RcsPlanHandshake.ArriveCoreAsync` (cả nhánh AMR tới khi bước đang tạm dừng): với mọi trạm có PLC, WCS ghi `Mission_Feedback` = số AMR cùng lúc với `AGV_RequestTranfer` = 1 / 4. Áp dụng như nhau cho mọi trạm máy / QC có PLC.
- AMR dùng để tra số: AGV chỉ định trong kế hoạch RCS của quy trình nếu có; nếu không, AMR mà RCS báo. Số lấy từ bảng số AMR (`RcsPlanService.KnownAmrNumberAsync`, không tự cấp số). AMR chưa có số: để trống – không ghi, sự kiện `RCS_PLAN_FEEDBACK` ghi rõ.
- Không đổi: `Mission_Feedback` sớm ở trạm phát sinh lệnh (CR-098), các bước `PLC_ReaddyTranfer` / continueTask / `AGV_TranferCompleted` / `PLC_MissionCompleted`, kết thúc 0/0, lỗi 0/10 (CR-107). Không migration, không đổi API.
- Frontend: 2 mẫu câu tiếng Việt cho sự kiện mới (CR-120).

## Kiểm thử (rút gọn theo yêu cầu chủ dự án: ưu tiên push sớm)

- Mới: `Cr086RealPlcCycleTests.CR122_a_station_that_did_not_make_the_request_gets_the_AMR_number_when_the_AMR_arrives` – E2 chỉ báo nhận: không ghi gì trước khi AMR tới; AMR tới E2 → `AGV_RequestTranfer` 4 và `Mission_Feedback` 2; kết thúc 0/0.
- `Cr086RealPlcCycleTests` + `Cr121ExchangeOneWayTests`: 39/39 đạt. `npm run i18n:check` đạt. Bộ test backend đầy đủ chưa chạy cho CR-122.

## Rủi ro / rollback

- Trạm QC chỉ được handshake khi vị trí được cấu hình có PLC (`RequiresPlcPermission`); cấu hình vị trí không đổi trong CR này.
- Trạm phát sinh lệnh vẫn được đánh số AMR tự động theo CR-098; quy tắc "để trống" mới chỉ áp dụng cho lần ghi khi AMR tới trạm.
- Rollback: revert commit.
