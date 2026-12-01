# CR-086 – Chu trình WCS – RCS – PLC thật cho quy trình có kế hoạch RCS

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-11-30: "Toàn bộ code để sẵn sàng chạy thật"). **Đã triển khai, đã merge vào `main`** (c2a21f7, merge b540e9d), áp dụng trên máy phát triển 2026-12-01. **Chưa kiểm chứng với PLC thật** |
| **Yêu cầu** | Chủ dự án, 2026-11-30: PLC và RCS đã là thật; sửa nghiệp vụ chạy đúng chu trình (sơ đồ 4 giai đoạn kèm yêu cầu). `continueTask` xuất phát từ phép của PLC |
| **Nền** | `main` `d53310f`; giai đoạn G2 của CR-083 |

## 1. Hiện trạng (mã và log máy deploy 2026-11-30)

| # | Quan sát |
|---|---|
| H1 | PLC-04 đã kết nối thật, chế độ `RealReadOnly`; đọc được thay đổi tại E1 `D1500`, E2 `D1510`, G2 `D1530` (`PLC_MissionRequest`). Khớp địa chỉ của IO map 22/11 |
| H2 | Giá trị PLC thật **không** đi vào quy trình: `RcsPlanHandshake` chỉ nhận tín hiệu từ Mô phỏng PLC |
| H3 | Ghi PLC bị chặn nhiều lớp: chế độ chỉ đọc, chưa bật ghi, thanh ghi `D1600`–`D1631` nằm trong danh sách giữ trước, chưa khai báo allow list |
| H4 | `Mission_Feedback` chưa được ghi; phiên RCS tại trạm PLC không tự đóng; callback đến sớm hơn thứ tự bị bỏ |
| H5 | PLC-01…03 chưa bật. Cấu hình máy deploy có cả G1, G2 (6 điểm) và G3, G7 (0 điểm) |

## 2. Thay đổi đề xuất

| Mã | Nội dung |
|---|---|
| P1 | Nguồn tín hiệu theo công tắc: mô phỏng **bật** = như hiện nay; **tắt** = giá trị đọc từ PLC thật. Không trộn |
| P2 | Đọc theo **mức**: `PLC_MissionRequest` đổi từ `0` sang `1` / `2` tạo lệnh; `PLC_ReaddyTranfer`, `PLC_MissionCompleted` được xét khi WCS đang chờ đúng bước, chất lượng đọc tốt |
| P3 | Chống tín hiệu cũ: `PLC_ReaddyTranfer` chỉ được chấp nhận nếu đã thấy `0` sau khi bước bắt đầu |
| P4 | WCS ghi `AGV_RequestTranfer` (`1` / `4`), `AGV_TranferCompleted` (`3` / `6`), đọc lại để kiểm tra; ghi lỗi thì giữ bước, báo Admin. Ghi `0` sau khi `PLC_MissionCompleted = 2` |
| P5 | `Mission_Feedback`: theo câu trả lời Q3 |
| P6 | **Chạy bóng** trước: đọc thật, **không ghi**, nhật ký ghi rõ WCS sẽ ghi gì và khi nào; không gửi `continueTask`. Chuyển sang chạy thật do Admin bật theo từng quy trình |
| P7 | Đóng phiên RCS khi: nghiệp vụ xong, PLC xong, `queryTaskStatus` = hoàn tất, không còn `continueTask` treo |
| P8 | Callback đến sớm được giữ và xử lý khi đến lượt |

Giữ nguyên: cổng bảo vệ ghi PLC (CR-044). Admin tự bật chế độ ghi, khai báo allow list và bỏ đúng thanh ghi khỏi danh sách giữ trước trên máy deploy.

## 3. Ảnh hưởng

| Hạng mục | Nội dung |
|---|---|
| Mã | `RcsPlanHandshake`, `PlcSignalHandshake`, `PlcWorker` / `PlcRuntime` (đọc thay đổi, ghi có kiểm tra), `RouteEngine` (điều kiện tạo lệnh), `RcsIntegrationService`, trang kế hoạch và chi tiết lệnh |
| Database | Migration chỉ thêm (chế độ nguồn PLC của kế hoạch, dấu tín hiệu đã thấy `0`) |
| Triển khai | `.env` / cấu hình PLC máy deploy: chế độ ghi, allow list, danh sách giữ trước |
| Không đổi | Phase 1, các quy trình không có kế hoạch RCS |
| Test | PLC giả lập tầng thanh ghi và RCS giả lập: đủ chu trình, tín hiệu cũ, đọc lỗi, ghi lỗi, mất kết nối, khởi động lại, chạy bóng không ghi; toàn bộ test backend |
| Rủi ro | WCS ghi thanh ghi thật điều khiển trình tự cửa / kẹp. Giảm thiểu: chạy bóng, allow list từng tín hiệu, người giám sát, nút dừng khẩn |
| Rollback | Tắt kế hoạch hoặc chuyển PLC về chỉ đọc; triển khai lại bản trước |

## 4. Cần kỹ sư PLC / chủ dự án xác nhận

| Mã | Câu hỏi | Đề xuất |
|---|---|---|
| Q1 | Địa chỉ đúng như IO map 22/11, WCS được ghi: E1 `D1600`–`D1601`, E2 `D1610`–`D1611`, G1 `D1620`–`D1621`, G2 `D1630`–`D1631`? | Có |
| Q2 | Khi nào WCS ghi `0` vào thanh ghi `AGV_…` (`D16n0`), và PLC tự đưa tín hiệu của mình về `0`? | WCS ghi `0` sau `PLC_MissionCompleted = 2`; PLC tự về `0` |
| Q3 | `Mission_Feedback` (`D16n1`): ghi giá trị nào, lúc nào? PLC có chờ nó mới chạy tiếp không? | Không suy đoán: cần giá trị của kỹ sư PLC. Nếu PLC không chờ thì chưa ghi |
| Q4 | Luồng chạy thử: trạm nào gửi `PLC_MissionRequest` giá trị mấy (`1` cần lấy rack đi, `2` cần cấp rack)? | E1 → E2: E1 gửi `1`. G1 / G2: cần bạn mô tả |
| Q5 | `PLC_MissionCompleted = 1` hoặc `PLC_ReaddyTranfer = 10`: xử lý? | Dừng, giữ nguyên, chờ Admin |

## 5. Trả lời của chủ dự án (2026-11-30)

| Mã | Trả lời (nguyên văn ý) |
|---|---|
| Q1 | Có |
| Q2 | PLC tự xóa tín hiệu |
| Q3 | `Mission_Feedback`: `0` chưa có AGV nhận, `1` AGV1, `2` AGV2, `3` AGV3, `10` lỗi. Không cần quan tâm PLC có chờ hay không |
| Q4 | Trạm nào cũng được gửi (nhận hoặc cấp rack). Giao và nhận trong cùng một tác vụ chỉ khi trạm cấp và trạm nhận cùng thỏa đồng thời; nếu không, hàng ra buffer tương ứng |
| Q5 | Dừng chờ xác nhận, hoặc khi PLC gửi dữ liệu khác báo lỗi |

**Xung đột cần ghi nhận:**

- Q3 thay quyết định D-2 (ADR-0011: `Mission_Feedback` không mặc định là định danh AGV). Quyết định mới của chủ dự án; cập nhật ADR khi triển khai.
- Q4 khác quyết định CR-083 cho `PH2-15` ("E2 không cần gửi yêu cầu nhận"). Chờ làm rõ (H5).

## 6. Câu hỏi còn lại

| Mã | Câu hỏi | Đề xuất |
|---|---|---|
| H1 | Thanh ghi WCS ghi (`D16n0`, `D16n1`): PLC xóa, hay WCS ghi `0`? | PLC xóa; WCS không ghi `0`, chỉ ghi giá trị của bước |
| H2 | Mã AMR của RCS ứng với AGV1, AGV2, AGV3? | Khai báo trên giao diện |
| H3 | Khi nào ghi `Mission_Feedback`, khi nào `10`? | `0` khi tạo lệnh; số AGV khi RCS cho biết AMR; `10` khi RCS từ chối / hủy / gián đoạn Task hoặc AMR không có trong bảng |
| H4 | Buffer không có PLC: WCS `continueTask` khi nào, ghi lấy / thả khi nào; cùng `taskTyp` / `taskSeq` / callback? | `continueTask` ngay khi có callback AMR tới; ghi lấy / thả khi có callback AMR ra |
| H5 | `PH2-15`: E2 phải gửi `2` mới nhận (nếu chưa thì ra buffer nào)? | Theo quy tắc chung Q4; khai báo buffer cho quy trình |
| H6 | Chạy thật đợt đầu những luồng nào (trạm cấp → trạm nhận → buffer)? | E1 → E2 trước |

## 7. Quyết định cho câu còn lại (2026-11-30)

| Mã | Quyết định |
|---|---|
| H1 | Đồng ý: PLC xóa; WCS không ghi `0` để xóa |
| H2 | WCS không gửi mã AMR khi chạy (chỉ khi thử). Bảng mã AMR → số AGV cho `Mission_Feedback` khai trên trang kế hoạch; AMR chưa khai ghi `10` |
| H3 | Đồng ý |
| H4 | Buffer không có PLC: vị trí trống theo tồn kho WCS thì được vào |
| H5 | Trạm cấp và trạm nhận đều phải gửi yêu cầu; chỉ có trạm cấp thì ra buffer; chỉ có trạm nhận thì lấy từ buffer – theo quy trình baseline |
| H6 | Viết toàn bộ để sẵn sàng chạy thật |

## 8. Đã triển khai

| Hạng mục | Nội dung |
|---|---|
| Kế hoạch RCS | Bảng vị trí cho mọi trạm và buffer; chế độ PLC thật `Off` / `Shadow` / `Live`; bảng AMR → số AGV; "đích không cần yêu cầu nhận" mặc định **tắt** |
| Nguồn tín hiệu | Mô phỏng PLC bật: tín hiệu mô phỏng. Tắt: PLC thật (chế độ vận hành Real). Không đổi công tắc khi còn lệnh theo kế hoạch đang chạy |
| Yêu cầu từ PLC | `PLC_MissionRequest` đổi sang `1` / `2` tạo lệnh hoặc yêu cầu nhận; lần đọc đầu tiên chỉ ghi nhớ; yêu cầu chưa nhận được thì thử lại khi giá trị còn giữ |
| Cho phép / hoàn thành | Chỉ nhận giá trị đổi **sau** khi bước bắt đầu; `10` (hoặc hoàn thành `1`) dừng bước, Admin cho chờ lại |
| Buffer, QC thủ công | Callback AMR tới → `continueTask`; callback AMR ra → ghi lấy / thả |
| Ghi PLC | Lưu trước, gửi qua cổng ghi có bảo vệ; lỗi chắc chắn thì thử lại; chưa rõ thì đọc lại một lần, không gửi lại |
| `Mission_Feedback` | Ghi tại trạm gửi yêu cầu: `0`, số AGV, `10` |
| Callback đến sớm | Giữ lại, xử lý khi tới lượt |
| Phiên RCS | Tự đóng khi nghiệp vụ, các bước PLC xong và RCS `Completed` |
| Quyền ghi | `AGV_RequestTranfer`, `AGV_TranferCompleted`, `Mission_Feedback` rời danh sách cấm ghi trong mã (Q1, Q3). Thanh ghi giữ trước **không đổi mặc định**; máy deploy mở bằng `PLC_WRITE_RELEASED_REGISTERS` |
| Database | Migration `AddRealPlcCycle`: bảng mới `plc_signal_memory`, `plc_write_records` |

## 9. Kiểm thử

Ngày 2026-11-30, PLC giả lập tầng thanh ghi và RCS giả lập:

| Kiểm tra | Kết quả |
|---|---|
| Toàn bộ test backend | 1535 / 1544 đạt; 9 lỗi đã có sẵn trên `main` |
| `Cr086RealPlcCycleTests` | 7 / 7 đạt |
| Giao diện | build, `check-i18n`, i18n / ops / fleet / mode / dashboard đạt |
| Trình duyệt trên bản sao database (2026-12-01) | Trang kế hoạch: lưu bảng vị trí, chạy bóng, AMR; không lỗi |
| PLC / RCS / AMR thật | **Chưa thực hiện** |

## 10. Giới hạn

- **Chưa kiểm chứng với PLC, RCS, AMR thật** cho chu trình này. Bắt buộc chạy bóng trước.
- Địa chỉ và mã giá trị theo IO map 22/11 và trả lời của chủ dự án; chưa có biên bản của kỹ sư PLC.
- Không có thời hạn chờ PLC: bước đứng chờ đến khi có tín hiệu hoặc Admin xử lý.
- Giá trị PLC đổi và đổi lại giữa hai lần quét sẽ không được thấy; PLC phải giữ tín hiệu.
- `Mission_Feedback` không được WCS đưa về `0` sau khi lệnh xong.
- Quy trình có nhiều chặng, hoặc trao đổi rack (PH2-05 / 06), không dùng được kế hoạch RCS.

## 11. Rollback

Đặt kế hoạch về `Off` (khi không còn lệnh chạy) hoặc đưa PLC về chỉ đọc. Triển khai lại bản trước; hai bảng mới bản cũ không dùng.
