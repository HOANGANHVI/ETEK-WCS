# Kiểm chứng logic điều phối Task giữa WCS và RCS-2000

| | |
|---|---|
| **Ngày** | 2026-11-30 |
| **Mã nguồn** | `main`, commit `1e9f2ef` |
| **Tài liệu API** | UD35865B V3.3, mục 5.2.1, 5.2.2, 5.2.15, 5.3.1, Phụ lục A |
| **Phương pháp** | Đọc mã, đối chiếu tài liệu, đọc database (chỉ đọc). Không sửa mã, không gửi lệnh tới RCS, không chạy test |
| **Chưa kiểm chứng được** | Không có file `Log(1).txt`. Database hiện tại không có bản ghi nào của lần thử `Q1PICKcopy1A226FCB0A186W0` (0 lần chẩn đoán RCS, 0 bản tin chế độ Real). Chưa có phép thử nào với RCS thật |

## 1. Kết luận

**WCS hiện tại chưa điều phối Task theo mô hình "tạo Task → RCS callback → WCS continueTask → RCS chạy tiếp", và chưa vận hành được trọn một chu trình với RCS-2000 thật.**

- Callback không điều khiển `continueTask`. `continueTask` chỉ được gọi khi WCS vừa chọn xong vị trí đích.
- Cả năm `method` quan sát được (`Move`, `applyToAgv`, `release`, `tranfer`, `applyFromAgv`) đều bị WCS trả lỗi `code "1"`.
- Callback chỉ được nối với engine Phase 1. Lệnh của engine đa chặng (Phase 2) bị coi là "không tìm thấy Task".
- WCS không bao giờ gửi `taskSeq`.
- Xác nhận Pick/Drop trong chế độ Real không có nguồn tự động.

Adapter RCS đang tắt theo mặc định (`Rcs:RealDispatch:Enabled=false`, không thấy cấu hình bật trên máy này), nên các lỗi dưới đây chưa gây tác động thật. Phần đã làm đúng là lớp truyền thông: định dạng request, xử lý kết quả không chắc chắn, và nguyên tắc không coi callback là bằng chứng giao hàng.

### Hai luồng điều phối trong mã

| | Engine Phase 1 (`transport_tasks`) | Engine đa chặng (`transport_orders/legs`) |
|---|---|---|
| Tạo Task | `taskTyp` theo `Processes[flow]` | Một `LegTemplate` chung, Source → Destination |
| `taskCode` gửi đi | `WCS-<32 hex>` | `LEG-<32 hex>` |
| Callback | Nối được | **Không nối** |
| `continueTask` | Sau khi xác nhận Pick và có đích; có retry | Chỉ khi đích được gán sau Pick; **gửi một lần** |
| Theo dõi `queryTaskStatus` | Chỉ chế độ RcsManaged (lấy mã AMR) và khi hủy | Chỉ chế độ RcsManaged (lấy mã AMR) |
| Pick/Drop ở Real | Không có nguồn | Admin xác nhận tay |

## 2. Bảng phát hiện

Mức: **C** nghiêm trọng, **H** cao, **M** trung bình.

| Mã | Mức | Phân loại | Nội dung |
|---|---|---|---|
| F-01 | C | Sai | Method callback thực tế bị từ chối |
| F-02 | C | Chưa implement | Callback không nối với leg Phase 2 |
| F-03 | C | Chưa implement | Không có cơ chế Trigger → `taskSeq` → `continueTask` |
| F-04 | C | Chưa implement | Không có nguồn xác nhận Pick/Drop ở Real |
| F-05 | C | Sai | `continueTask` của leg bỏ qua kết quả, không gửi lại |
| F-06 | C | Sai | `queryTaskStatus = executing` bị hiểu là đã continue |
| F-07 | H | Sai | `continueTask` bị từ chối thì Task Failed nhưng AGV được giải phóng, không hủy Task RCS |
| F-08 | H | Sai | Bỏ qua `data` (Task ID) trong response tạo Task |
| F-09 | H | Rủi ro | Callback đến trước khi WCS lưu Task ID bị từ chối |
| F-10 | H | Chưa implement | Không phát hiện Task bị hủy/gián đoạn ở RCS; không hủy được leg |
| F-11 | H | Cần thực nghiệm | Truy vấn trước khi gửi có thể chặn mọi leg |
| F-12 | M | Rủi ro | `reqCode` của continue không phân biệt Sub Task |
| F-13 | M | Cần cấu hình RCS | Luôn gửi `nextPositionCode`, định danh cố định `taskCode` |
| F-14 | M | Sai (do thiếu đích) | Đổi rack PH2-05/06 không gửi được ở Real |
| F-15 | M | Chưa implement | Nhiều Task Template |

## 3. Chi tiết theo yêu cầu

### A. Tạo Task

**Đúng và có căn cứ**
- API `genAgvSchedulingTask`, đường dẫn `/rcms/services/rest/hikRpcService/` ([HikRcsClient.cs:41](../../src/backend/WCS.Infrastructure/RealDispatch/HikRcsClient.cs#L41)).
- `reqCode` tối đa 32 ký tự, suy ra cố định từ mã yêu cầu nên gửi lại giữ nguyên (đúng yêu cầu của tài liệu).
- Timeout, lỗi mạng, `99` là "không rõ kết quả"; `6` là đã tiếp nhận (đúng Phụ lục A). Trước khi gửi lại thì truy vấn trạng thái.
- Thiếu mapping vị trí hoặc template thì không gửi gì.

**F-08 – Task ID trong `data` không được dùng**
1. Vị trí: `PostAsync`, [HikRcsClient.cs:183](../../src/backend/WCS.Infrastructure/RealDispatch/HikRcsClient.cs#L183).
2. Hiện tại: response bị hủy (`doc?.Dispose()`), `RcsTaskCode` luôn bằng mã WCS gửi đi.
3. Đối chiếu: tài liệu cho phép WCS đặt `taskCode`; `data` là "nội dung tùy biến, ví dụ task ID". Chưa có căn cứ rằng `data` luôn bằng `taskCode` đã gửi (câu hỏi nhà cung cấp số 2 và 16 còn mở). ID thực nghiệm `Q1PICKcopy1A226FCB0A186W0` có dạng do RCS sinh; chưa biết lần thử đó có gửi `taskCode` hay không.
4. Rủi ro: nếu RCS dùng ID riêng thì callback, truy vấn, continue và hủy đều trượt.
5. Đề xuất: lưu `data` vào `RcsTaskCode`; nếu khác mã đã gửi thì dùng `data` cho mọi bước sau (kể cả `QueryTaskAsync`, đang so khớp theo mã yêu cầu ở dòng 148) và ghi cảnh báo.

**F-11 – Truy vấn trước lần gửi đầu**
1. Vị trí: [RealLegDispatcher.cs:30](../../src/backend/WCS.Infrastructure/RealDispatch/RealLegDispatcher.cs#L30).
2. Hiện tại: mọi lần gửi, kể cả lần đầu, đều hỏi `queryTaskStatus`. Chỉ khi RCS trả `code 0` và danh sách không có Task thì mới gửi; mọi trả lời khác → Blocked.
3. Đối chiếu: tài liệu không nói RCS trả gì với Task ID không tồn tại (câu hỏi số 20). Trạng thái `0` (sending exception) cũng thành Unknown.
4. Rủi ro: nếu RCS trả `code 1` cho Task chưa biết thì không leg nào được gửi, lặp vô hạn.
5. Đề xuất: thử trên RCS thật; ghi nhận việc "đã từng gửi" trong database để lần đầu không phụ thuộc truy vấn.

### B. Callback

Endpoint: `POST /rcs/agv/agvCallbackService/agvCallback` ([RcsCallbackEndpoints.cs](../../src/backend/WCS.Api/Api/RcsCallbackEndpoints.cs)), chỉ được mở khi bật cả `RealDispatch` và `Callback`. Nginx của bản Docker có chuyển tiếp `/rcs/`.

| Nội dung | Hiện tại | Đánh giá |
|---|---|---|
| Xác thực | Header bí mật và/hoặc IP nguồn; không cấu hình thì từ chối | Đúng hướng; tài liệu không quy định xác thực. Khả năng RCS gửi header riêng chưa xác nhận |
| Trường đọc | `reqCode`, `method`, `robotCode`, `taskCode` | `currentPositionCode`, `wbCode`, `podCode`, `data` bị bỏ qua (chỉ lưu thô) |
| Correlate Task | `taskCode` so với `TransportTask.RcsTaskCode` | F-02 |
| Correlate AGV | `robotCode` so với AMR của task (Legacy) hoặc ghi nhận (RcsManaged) | Đúng. `AGV 34296` đủ giới hạn 5 ký tự |
| Callback trùng | Theo `reqCode`, có unique index | Đúng với tài liệu, nếu RCS thật giữ nguyên `reqCode` khi gửi lại |
| Callback trễ / sai thứ tự | Ghi lịch sử, bỏ qua | Đúng |
| Không tìm thấy Task | Trả `code 1` | Hành vi gửi lại của RCS chưa biết |
| `start`, `outbin` | AMR đang chạy | `outbin` là "executing" theo tài liệu |
| `end` | Không hoàn thành Task; đánh dấu cần đối soát, rack Unknown, giữ AGV | An toàn, nhưng kết hợp F-04 thì **mọi** Task Real kết thúc ở đối soát |
| `cancel` | Task Cancelled | Đúng |

Câu hỏi "có giả định một method đồng nghĩa với Sub Task hoàn thành không": **không**. WCS không có khái niệm Sub Task.

**F-01 – Method thực tế bị từ chối**
1. [RcsCallbackService.cs:71](../../src/backend/WCS.Application/RealDispatch/RcsCallbackService.cs#L71) và dòng 117.
2. Chỉ nhận `start`, `outbin`, `end`, `cancel`, `ctu`; khác thì "Unknown method", `code "1"`.
3. Tài liệu liệt kê năm giá trị đó, nhưng RCS thật gửi tên khác (có thể do cấu hình Task Template – chưa xác nhận). Tài liệu cũng ghi tham số callback thực tế có thể nhiều hơn bảng.
4. Mất toàn bộ trigger; RCS có thể gửi lại hoặc dừng Sub Task chờ trả lời thành công.
5. Đề xuất: sau xác thực, lưu mọi callback và trả `code 0` cho method chưa cấu hình (không đổi trạng thái, ghi cảnh báo). Danh sách method đưa vào cấu hình theo template.

Điểm tốt: callback đã xác thực, kể cả bị từ chối, vẫn được lưu nguyên văn trong `rcs_messages`, dùng được để thu dữ liệu thực nghiệm.

**F-02 – Leg Phase 2 không nhận callback**
1. [TaskOrchestrator.cs:408](../../src/backend/WCS.Application/Services/TaskOrchestrator.cs#L408); [RcsCallbackService.cs:105](../../src/backend/WCS.Application/RealDispatch/RcsCallbackService.cs#L105).
2. Chỉ tìm trong `transport_tasks`; không tìm `transport_legs.AgvTaskCode`.
3. Chưa implement.
4. Mọi callback của PH2 trả "Task not found".
5. Đề xuất: bộ định tuyến callback tìm cả hai bảng, chuyển leg sang route engine.

**F-09 – Đua giữa callback và response**
`RcsTaskCode` chỉ được lưu sau khi response tạo Task trả về, hoặc sau khi truy vấn nhận lại. Callback đến sớm, hoặc đến khi lần tạo bị timeout, bị từ chối. Đề xuất: so khớp cả theo mã yêu cầu WCS (đã lưu trước khi gửi); lưu callback chưa khớp để xử lý lại.

### C. ContinueTask

**Đúng và có căn cứ:** chỉ truyền một định danh (`taskCode`, tài liệu khuyến nghị) ([HikRcsClient.cs:104](../../src/backend/WCS.Infrastructure/RealDispatch/HikRcsClient.cs#L104)); engine Phase 1 gửi lại có backoff, tối đa 30 lần, `reqCode` giữ nguyên; trạng thái và optimistic concurrency chống gửi trùng.

| Câu hỏi | Trả lời |
|---|---|
| Điều kiện gọi | Phase 1: sau `PickConfirmed` và giữ được đích. Phase 2: khi leg đã Pick mà chưa có đích được gán đích. Không phụ thuộc callback |
| `taskSeq` | Không gửi. RCS sẽ chạy "Sub Task kế tiếp" |
| Hard-code Execution Order/method | Không có, vì không có cơ chế này |
| Kiểm tra Trigger trước khi gửi | Không |
| PLC | Phase 1 không kiểm tra điều kiện PLC trước continue; quyền PLC chỉ được kiểm khi ghi nhận Pick/Drop |

**F-03 – Không có cơ chế trigger**
Mã tự ghi chú: trigger Seq2/Seq6, `needTrigger`, `triggerTyp` chưa implement ([RealLegDispatcher.cs:11](../../src/backend/WCS.Infrastructure/RealDispatch/RealLegDispatcher.cs#L11)). Task `Q1PICKcopy` có 5 Sub Task cần 2 lần continue sẽ không được WCS điều khiển. Thêm nữa, từ CR-079 đa số leg đã biết đích trước khi gửi, nên route engine gần như **không gọi** `continueTask` (trừ đổi rack, hoặc khi tắt `RequireReceiveRequest`). Việc gửi `taskSeq=2` và `4` trong lần thử không thể do luồng tự động của mã này; công cụ chẩn đoán RCS là đường duy nhất gửi được `taskSeq`.

**F-05 – Continue của leg bị mất**
1. [RouteEngine.cs:786](../../src/backend/WCS.Application/Routing/RouteEngine.cs#L786).
2. Kết quả trả về bị bỏ; chỉ ghi log khi có exception. Đích đã được gán nên vòng sau không đưa leg vào danh sách continue nữa. Ghi chú "it is retried by the next pass" không đúng. Gửi sau khi commit, không có hàng đợi bền.
3. Sai.
4. Timeout, bị từ chối, hoặc backend dừng đúng lúc: AMR giữ rack vô thời hạn, không có cảnh báo trên lệnh.
5. Đề xuất: lưu yêu cầu continue trong database (outbox) cùng giao dịch, gửi lại theo backoff, ghi sự kiện leg theo kết quả.

**F-06 – Hiểu sai "executing"**
1. [TaskOrchestrator.cs:598](../../src/backend/WCS.Application/Services/TaskOrchestrator.cs#L598).
2. Sau kết quả không rõ, nếu `queryTaskStatus` trả `2` thì kết luận continue đã được nhận.
3. Tài liệu không có trạng thái "đang chờ trigger"; Task chờ continue rất có thể vẫn là `executing` (cần thực nghiệm).
4. Bỏ lỡ trigger: WCS chuyển Executing, RCS vẫn đứng chờ.
5. Đề xuất: không suy luận từ trạng thái; gửi lại cùng `reqCode` (tài liệu cho phép, mã `6`) cho tới khi có trả lời rõ.

**F-07 – Continue bị từ chối**
1. [TaskOrchestrator.cs:636](../../src/backend/WCS.Application/Services/TaskOrchestrator.cs#L636), `FinishAsync` dòng 927.
2. Task Failed, cần đối soát; vì không đặt `physicalUnproven` nên AGV không bị giữ, task kế tiếp được phát. Không gửi `cancelTask`.
3. Sai về an toàn: lúc này AMR đã Pick và đang mang rack.
4. Gửi sớm hơn điểm trigger có thể bị `code 1`, rồi AGV nhận việc mới trong khi Task RCS vẫn sống.
5. Đề xuất: giữ Task, giữ AGV, chờ Admin; phân biệt "chưa tới trigger" nếu RCS có mã/thông điệp riêng.

**F-12 – `reqCode` trùng giữa các Sub Task**
`reqCode` = hash(mã yêu cầu | continue | đích). Khi hỗ trợ nhiều trigger, hai lần continue cùng đích sẽ trùng `reqCode` và bị RCS coi là một. Đề xuất: đưa `taskSeq` vào khóa.

**F-13 – Phụ thuộc cấu hình RCS**
`nextPositionCode` luôn được gửi; tài liệu: bắt buộc khi loại task "cấu hình bên ngoài", không cấu hình thì chạy Sub Task kế tiếp. Với template nội bộ như `Q1PICKcopy`, cần biết RCS chấp nhận, bỏ qua hay từ chối. Định danh luôn là `taskCode`; nếu trigger type của template là rack/workstation thì cần `podCode`/`wbCode`. `podCode` cũng không được gửi khi tạo Task.

**F-14 – Đổi rack**
Leg đổi rack được tạo không có đích; `RealLegDispatcher` chặn với `LEG_LOCATIONS_INCOMPLETE`. PH2-05/06 hiện không chạy được ở Real.

### D. Trạng thái Task

| Câu hỏi | Trả lời |
|---|---|
| Xác nhận hoàn thành | Chỉ bằng `DropConfirmed`. Callback `end` và `taskStatus=9` không hoàn thành Task (đúng quy tắc nghiệp vụ) |
| Phân biệt "continue được nhận" và "Sub Task xong" | Không theo dõi Sub Task. `code 0` của continue chỉ đưa Task về Executing |
| Hủy ở Phase 1 | Có `cancelTask`, đối soát theo trạng thái 5/4/9/10. Đúng |
| Gián đoạn/lỗi do RCS tự phát sinh | Không phát hiện (F-10) |

**F-04 – Không có nguồn Pick/Drop**
Tín hiệu `PickConfirmed`/`DropConfirmed` chỉ đến từ bộ mô phỏng; leg Phase 2 có thêm API Admin xác nhận tay. Callback bị cấm xác nhận Pick/Drop (quyết định CR-030), PLC thật chưa nối (CR-029). Hệ quả với Phase 1 Real: Task dừng ở Executing, `continueTask` không bao giờ được gọi. Đây là quyết định nghiệp vụ cần chủ dự án chốt: bằng chứng nào (PLC, callback kèm vị trí, người vận hành) đủ để xác nhận.

**F-10 – Mất đồng bộ**
- `SyncLegRobotsAsync` chỉ chạy ở RcsManaged và chỉ dùng mã AMR; Completed thiếu Drop được ghi sự kiện; Cancelled/Interrupted không được xử lý ([RouteEngine.cs:576](../../src/backend/WCS.Application/Routing/RouteEngine.cs#L576)). Chế độ Legacy không truy vấn leg nào.
- `SyncAssignmentsAsync` (Phase 1) cũng chỉ ghi mã AMR.
- `ILegDispatcher` không có thao tác hủy; lệnh có leg đã gửi bị từ chối hủy ([RouteEngine.cs:920](../../src/backend/WCS.Application/Routing/RouteEngine.cs#L920)).
- `Scheduler:StateTimeoutsSeconds` đang rỗng nên không có timeout.

Đề xuất: bộ theo dõi trạng thái chung cho cả hai engine, không phụ thuộc chế độ điều phối; 5/10 đưa vào đối soát và giữ tài nguyên.

### E. Kiến trúc

- **Đúng mô hình không:** không. Mô hình thực tế là "WCS tạo Task → chờ xác nhận Pick/Drop → (nếu đích chọn sau) continue một lần".
- **Gửi quá sớm:** có thể (continue ngay khi chọn đích, không chờ trigger – F-03, F-07).
- **Gửi trùng:** tạo Task được chống tốt. Continue Phase 1 được chống bằng trạng thái; nếu khoảng backoff đầu (2 s) ngắn hơn timeout (10 s) có thể gửi chồng, nhưng cùng `reqCode`.
- **Bỏ lỡ trigger:** có (F-01, F-02, F-05, F-06, F-09).
- **Nhiều Task Template (F-15):** Phase 1 một `taskTyp` cho mỗi flow, đường đi chỉ Source/Request. Phase 2 một template cho mọi leg. Không có khai báo Sub Task, trigger hay điều kiện.

## 4. Điểm khác mô hình giả định nhưng hợp lý

- Một leg = một Task RCS đơn Source → Destination, đích chốt trước (CR-079): phù hợp tài liệu API, không cần continue. Dùng được nếu RCS có template chạy thẳng và nghiệp vụ không cần WCS chặn AMR tại cổng. Nếu cổng PLC cần cho phép trước khi AMR vào hoặc trao rack thì bắt buộc phải có trigger.
- Không coi callback hay `taskStatus=9` là bằng chứng giao hàng: nên giữ.

## 5. Đề xuất hướng xử lý (mỗi bước cần Change Request được duyệt)

| Bước | Nội dung | Phát hiện | Cần RCS thật |
|---|---|---|---|
| 1 | **Thu dữ liệu**: nhận và lưu mọi callback đã xác thực, trả `code 0`, không đổi nghiệp vụ | F-01 | Không để làm, có để thu |
| 2 | Sửa an toàn: không suy luận từ `executing`; continue bị từ chối thì giữ AGV; continue của leg qua outbox | F-05, F-06, F-07 | Không |
| 3 | Dùng `data` làm Task ID; so khớp callback cả hai engine và cả khi response chưa về; theo dõi trạng thái | F-02, F-08, F-09, F-10 | Không |
| 4 | Chốt bằng chứng Pick/Drop | F-04 | Quyết định chủ dự án |
| 5 | Cấu hình theo template: `taskTyp` → danh sách bước {method, vị trí, điều kiện (PLC), `taskSeq`, định danh, có gửi đích không}; mỗi bước một bản ghi trạng thái: chờ trigger → đã nhận → đủ điều kiện → đã gửi → được chấp nhận → đã hoàn thành | F-03, F-12, F-13, F-15 | Có, sau khi có bảng template |

Không nên viết cố định mapping `Q1PICKcopy` (seq 2, 4) vào mã.

## 6. Thông tin cần từ RCS Task Template hoặc thực nghiệm

1. XML/ảnh cấu hình `Q1PICKcopy` và các template sẽ dùng: Sub Task, `needTrigger`, `triggerTyp`, Execution Order.
2. Mỗi `method` được phát ở thời điểm nào (bắt đầu hay kết thúc Sub Task); có phải do template đặt tên; log thô đầy đủ kèm thời gian và `reqCode` của lần thử.
3. `seq` / `subTaskNum` luôn rỗng hay do cấu hình; nếu rỗng thì phân biệt hai Sub Task cùng method bằng gì (vị trí, thứ tự).
4. Trả lời `code 1` hoặc không trả lời callback thì RCS làm gì; có giữ `reqCode` khi gửi lại.
5. `data` của `genAgvSchedulingTask` khi có và không gửi `taskCode`.
6. `queryTaskStatus` với Task không tồn tại; trạng thái khi Task chờ continue.
7. `continueTask`: gửi sớm, gửi lặp, gửi `taskSeq` đã qua, gửi kèm `nextPositionCode` với template nội bộ trả về gì.
8. File `Log(1).txt` nếu muốn đối chiếu luồng WCS–RCS–PLC.

Phần lớn mục 4–7 đã có trong [VENDOR_QUESTIONS_CR-028.md](../03_RCS_Interface/VENDOR_QUESTIONS_CR-028.md) và chưa được trả lời.

## 7. Giới hạn của kiểm chứng

Kết luận về mã dựa trên đọc mã. Các test hiện có kiểm tra adapter với **RCS giả lập theo tài liệu** (`Cr030`, `Cr035`), nên test đạt không chứng minh tương thích với RCS-2000 thật.
