# CR-131 – Giữ yêu cầu khác loại của trạm khi lệnh trước chưa xong

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-06: "OK tôi đồng ý" với đề xuất giữ yêu cầu, không giới hạn thời gian) |
| **Thay đổi một phần** | CR-101 (yêu cầu của trạm có lệnh chưa xong bị bỏ vĩnh viễn) |

## Nguyên nhân (gói chẩn đoán 2026-12-06)

Trạm A2 báo `PLC_MissionRequest = 2` (xin nhận rack) lúc 09:00:54, trong khi lệnh lấy rack của chính A2 chưa kết thúc (kết thúc 09:02:13). WCS từ chối với `STATION_REQUEST_OPEN` và bỏ yêu cầu vĩnh viễn. A2 vẫn giữ nguyên 2 nên không có gì kích hoạt lại: không có lệnh, không có yêu cầu nhận. Các lệnh cần A1/A2 nhận rack Empty (LVC-B34E9E08) chờ mãi.

## Thay đổi

- Khi trạm có lệnh chưa xong:
  - yêu cầu **cùng loại** (1 với 1, 2 với 2): bỏ như cũ (`STATION_REQUEST_OPEN`);
  - yêu cầu **khác loại**: mã mới `STATION_REQUEST_DEFERRED`. Yêu cầu được giữ (chưa đánh dấu đã xử lý) và thử lại mỗi chu kỳ. Khi lệnh cũ kết thúc, yêu cầu thành lệnh hoặc yêu cầu nhận như một yêu cầu mới, với khóa theo thời điểm đổi tín hiệu.
- Không giới hạn thời gian chờ. Hủy khi tín hiệu đổi hoặc về 0 (cơ chế rút yêu cầu CR-108 giữ nguyên).
- Không migration: dùng lại cơ chế "từ chối, thử lại" có sẵn (`PlcSignalMemory.Refuse`). Lý do hiện trong ghi chú tín hiệu và sự kiện `PLAN_REQUEST_REFUSED`.
- Không ghi PLC. Luật được bảo vệ không đổi.

## Kiểm thử

- Mới: `Cr086RealPlcCycleTests.CR131_a_request_of_the_other_kind_is_kept_while_the_own_order_runs_and_served_when_it_ends` (đúng ca A2: lấy rack xong, báo 2, lệnh cũ xong, sinh lệnh mới).
- Giữ: ca cùng loại vẫn bị bỏ (`A_station_with_an_unfinished_order_gets_no_second_one...`).

## Rủi ro / rollback

- Yêu cầu được xử lý trễ hơn trước khi lệnh cũ kết thúc: đúng ý, nhưng nếu PLC để 2 treo mãi, một lệnh sẽ được tạo khi lệnh cũ xong. Người vận hành cần đưa tín hiệu về 0 nếu không còn nhu cầu.
- Rollback: revert commit.
