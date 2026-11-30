# Tích hợp WCS – RCS – PLC: Audit, Gap analysis và Thiết kế đề xuất

| | |
|---|---|
| **Ngày** | 2026-11-30 |
| **Mã nguồn** | `main`, commit `1e9f2ef`. **Chưa sửa code** |
| **Change Request** | [CR-080](../change-management/CR-080_RCS_INTEGRATION_LAYER.md) – `PENDING_APPROVAL` |
| **Bổ sung cho** | [RCS_INTEGRATION_VERIFICATION.md](RCS_INTEGRATION_VERIFICATION.md) (chi tiết F-01…F-15) |

## 0. Ký hiệu căn cứ

Ba loại căn cứ được giữ riêng, không gộp thành quy trình đã xác nhận.

| Ký hiệu | Nguồn | Độ tin cậy |
|---|---|---|
| **[API]** | UD35865B V3.3 | Căn cứ giao tiếp |
| **[SRC]** | Mã nguồn `1e9f2ef` | Hiện trạng |
| **[TEST]** | Lần thử `Q1PICKcopy1A226FCB0A186W0` (số liệu bạn cung cấp); export RCS `TaskListExportData-20261129181556.xls`; sổ tay thử API `RCS2000_API_RESEARCH_AND_INTEGRATION_GUIDE.md` (hai file trong thư mục Downloads) | Hành vi đã quan sát, đúng cho template và lần thử đó |
| **[CFG]** | `Hướng dẫn sử dụng RCS-2000_v1.docx` (bản dịch, trong Downloads) | Khả năng cấu hình, chưa đối chiếu trên RCS đang dùng |
| **[REF]** | [Log.txt](../05_RCS_task_process/Log.txt) | Chưa kiểm chứng |
| **[GĐ]** | Giả định | Phải xác minh |

Về tên gọi: Phase 1 (BP-01…06) và Phase 2 (PH2-xx) là quy trình nghiệp vụ. Trong [SRC] mỗi bên đang dùng một bộ thực thi và bảng riêng (`transport_tasks`; `transport_orders`/`transport_legs`). Thiết kế dưới đây không thêm phase, không đổi quy trình.

## 1. Phát hiện mới từ dữ liệu

1. **[REF] mâu thuẫn với [TEST] về việc đóng phiên.** Log.txt báo `SESSION_CLOSED … SUCCESS` lúc 11:00:59 cho `Q1PICKcopy1A22572F8877R0L`. Export RCS ghi Task này **`Cancelled`**, sửa lúc 11:10:56. Đồng hồ RCS nhanh hơn ứng dụng khoảng 29 s (suy ra từ `reqTime`, từ giờ tạo 10:57:01 so với 10:56:32), nên phiên đóng khoảng 11:01:28 giờ RCS, khi Task trên RCS chưa hoàn thành. Template có 5 Sub Task mà log chỉ có một lần continue.
2. **[REF] dùng địa chỉ PLC không khớp IO map.** Log dùng `D1496`–`D1499` cho trạm E2. IO map 22/11 và catalog của hệ thống: E2 = `D1510`, `D1511`, `D1512`, `D1610`, `D1611`. Tên tín hiệu cũng khác.
3. **Trigger trong cả hai bản log là thủ công.** [REF] ghi rõ `Manual Trigger`. [TEST]: continue seq 2 sau callback đầu 2 phút 52 giây. Chưa có bằng chứng nào về điều kiện tự động.
4. **`release` không phải sự kiện cuối.** [TEST] có hai `release` trong một Task (E1_1 và E2_1). Gán `release` = kết thúc ([REF] `FinalReleaseOrEnd`) là không đúng cho template này.
5. **Tên method do Task Template cấu hình.** [TEST] sổ tay: bật `Notify Third-Party` trên từng bước, tự đặt `method name` (đã thử `note`) và đường dẫn. [CFG]: mỗi Sub Task có tên method riêng cho "bắt đầu" và "hoàn thành", đường dẫn bên thứ ba, công tắc `Trigger`, loại trigger.
6. **Loại trigger.** [CFG]: số nhiệm vụ, call sign, vị trí AGV hiện tại, mã AGV, số rack. [TEST]: bước phải bật `Trigger`, AMR dừng ở trạng thái chờ gửi tiếp. Tương ứng với `taskCode`/`wbCode`/`agvCode`/`podCode` là [GĐ].
7. **RCS tự sinh Task ID** khi không gửi `taskCode` ([TEST]: `QTESTmove1A211DA7541214G`). Chưa thử trường hợp có gửi.
8. **RCS gửi lại được bản tin lỗi** (`Reprocess` trong `Sent Message(Other)`) [TEST]. Chưa biết có giữ `reqCode`.
9. **PLC thật chưa có đường vào theo IO map mới** [SRC]: [PlcStationSignalService.cs:30](../../src/backend/WCS.Application/Plc/PlcStationSignalService.cs#L30) chỉ đọc `Pickup_Request`/`Delivery_Request`/`Request_ID` của mẫu cũ. Handshake theo 22/11 chỉ có trong mô phỏng.

## 2. Luồng hiện tại [SRC]

| Bước | Phase 1 | Phase 2 |
|---|---|---|
| Phát sinh yêu cầu | `TaskOrchestrator.CreateTaskAsync` | `RouteEngine.StartAsync` → `CreateLegAsync` |
| "Session" | Dòng `transport_tasks` | Dòng `transport_legs` |
| Gửi tạo Task | `DispatchToRcsAsync` → `RoutedRcsClient` → `HikRcsClient` | `DispatchLegAsync` → `RoutedLegDispatcher` → `RealLegDispatcher` → `HikRcsClient` |
| Task ID lưu | `RcsTaskCode` = mã WCS | `AgvTaskCode` = mã WCS |
| Callback | `RcsCallbackService` → `HandleSignalAsync` | Không có |
| Trigger | Không có | Không có |
| Continue | `SendContinueAsync` (có retry) | `TryContinueAsync` (một lần) |
| PLC | `RequestTransferPermissionAsync` chỉ ghi log | `station_transactions`; PLC thật chưa handshake |
| Hoàn tất | `DropConfirmed` (Real: không có nguồn) | `ConfirmDropAsync` (Real: Admin) |

### Đối chiếu API V3.3

| API | Khớp | Chưa khớp |
|---|---|---|
| `genAgvSchedulingTask` | `reqCode` cố định, `positionCodePath`, xử lý mã 0/1/6/99 | Bỏ `data`; không gửi `podCode` |
| `continueTask` | Một định danh; `reqCode` giữ khi retry | Không `taskSeq`; luôn gửi `nextPositionCode`; `reqCode` không phân biệt bước; leg bỏ kết quả |
| `agvCallback` | Trả `code/message/reqCode`; chống trùng | Từ chối method ngoài 5 giá trị; chỉ đọc 4 trường |
| `queryTaskStatus` | Gửi `taskCodes`, đọc trạng thái và `agvCode` | Suy continue từ `2`; không theo dõi 5/10 ngoài luồng hủy |

### Nguyên nhân F-01 → F-06

| Mã | Nguyên nhân gốc | Vị trí |
|---|---|---|
| F-01 | Danh sách method cố định | [RcsCallbackService.cs:117](../../src/backend/WCS.Application/RealDispatch/RcsCallbackService.cs#L117) |
| F-02 | Chỉ tra `transport_tasks.RcsTaskCode`; không có bảng session chung | [TaskOrchestrator.cs:414](../../src/backend/WCS.Application/Services/TaskOrchestrator.cs#L414) |
| F-03 | `ProcessMapping` không có khái niệm bước/trigger | [RealDispatchOptions.cs:54](../../src/backend/WCS.Application/RealDispatch/RealDispatchOptions.cs#L54) |
| F-04 | Callback bị cấm xác nhận (CR-030); PLC thật chưa nối (CR-029) | `RcsCallbackService`, `PlcStationSignalService` |
| F-05 | Kết quả `ContinueAsync` bị bỏ; không lưu yêu cầu | [RouteEngine.cs:786](../../src/backend/WCS.Application/Routing/RouteEngine.cs#L786) |
| F-06 | Dùng trạng thái cấp Task làm bằng chứng cho một request | [TaskOrchestrator.cs:604](../../src/backend/WCS.Application/Services/TaskOrchestrator.cs#L604) |

## 3. Đối chiếu Log.txt

| Bước trong log | Đánh giá | Căn cứ |
|---|---|---|
| 1. Lưu session trước khi gọi CreateTask | Có bằng chứng một phần | Nguyên tắc đúng; [SRC] cũng lưu task/leg trước khi gửi |
| 2. RCS trả Task ID | **Đã xác nhận** | Export có đúng ID này |
| 3. Callback `Move` tại E2_1 | Có bằng chứng một phần | Cùng dạng payload với [TEST]; nghĩa "đã tới trạm" chưa chứng minh |
| 4a. Địa chỉ D1496–D1499 | **Không phù hợp** | IO map 22/11 |
| 4b. `Mission_Feedback = 3` = AGV3 | **Không phù hợp quyết định hiện hành** | Workbook ghi 3 = AGV3, nhưng ADR-0011 D-2 cấm dùng 1–3 làm định danh |
| 4c. Thứ tự tín hiệu PLC, không có `PLC_MissionRequest` | Chưa kiểm chứng | Ba tín hiệu đổi cùng mili-giây |
| 5. `continueTask`, `code 0` | Có bằng chứng một phần | Trigger thủ công; không thấy `taskSeq` |
| 6. Callback `release` | Có bằng chứng một phần | Đã quan sát |
| 6b. `release` = kết thúc | **Không phù hợp** | Mục 1.4 |
| 7. Ghi `AGV_Transfer = 3` | Chưa kiểm chứng | Giá trị 3 khớp "xong Pick" của IO map; thời điểm ghi chưa chứng minh |
| 8. `PLC_MissionCompleted = 2` | Chưa kiểm chứng | Giá trị khớp; địa chỉ sai |
| 9. Đóng session thành công, xóa tín hiệu | **Không phù hợp** | Mục 1.1 |

### Lần thử 29/11 [TEST]

| Thời gian | Sự kiện |
|---|---|
| 18:07:04 | Task được tạo (export) |
| 18:08:26 | `Move`, `applyToAgv` tại E1_1 |
| 18:11:18 | continue seq 2, `code 0` |
| 18:12:34 | `release` E1_1 |
| 18:12:49 | `tranfer`, `applyFromAgv` E2_1 |
| 18:12:53 | continue seq 4, `code 0` |
| 18:13:55 | `release` E2_1; export ghi Task `Completed` cùng giây |

Chưa gán nghĩa cho method nào. Phép thử E3 (mục 9) dùng để xác định.

## 4. Phản biện và ràng buộc

1. **API không có truy vấn Sub Task** [API]. `queryTaskStatus` chỉ trả trạng thái cấp Task. Bước "kiểm tra request đã được RCS xử lý chưa" chỉ làm được bằng: response, callback của bước **sau**, trạng thái kết thúc của Task, hoặc người xem màn hình RCS.
2. **Không gửi `taskCode` thì không đối soát được lần tạo bị timeout** vì chưa có ID để truy vấn. Đề xuất tiếp tục gửi `taskCode` của WCS [API cho phép], lưu `data` làm ID chính thức, và thử E1.
3. **`seq`/`subTaskNum` rỗng** [TEST]. Nhận diện bước chắc chắn nhất là đặt **tên method duy nhất cho từng bước** trong template [CFG], ví dụ `S1_DONE`, `S3_DONE`. Việc này cần sửa template trên RCS.
4. **Xác thực callback:** không thấy cấu hình header riêng [CFG]. Dùng danh sách IP nguồn; sau nginx phải cấu hình forwarded headers. Body có trường `tokenCode` (log đã che) – kiểm tra E2.
5. **Không sắp thứ tự theo `reqTime`** vì đồng hồ lệch.

## 5. Kiến trúc đề xuất

```mermaid
flowchart LR
  B["Business layer (giữ nguyên)<br/>TaskOrchestrator, RouteEngine"] -->|yêu cầu vận chuyển| S[RCS Session]
  S --> C[HikRcsClient]
  C <--> R[(RCS-2000)]
  R -->|agvCallback| I[Callback inbox] --> M[Correlator] --> N[Chuẩn hóa theo template]
  N --> T[Trigger engine]
  T -->|hỏi điều kiện| G[Gate: đích, người vận hành, PLC]
  T --> O[Continue outbox] --> C
  N -->|bằng chứng được duyệt| B
  P[PLC layer] --> G
```

| Quyết định thiết kế | Căn cứ |
|---|---|
| Bảng session chung, không đổi cột của `transport_tasks`/`legs` | [SRC] F-02 |
| Callback: xác thực → lưu bền → trả lời → xử lý sau | [API], [TEST] |
| Mapping method theo template, không viết cố định | [CFG], [TEST] |
| Mỗi trigger một bản ghi có khóa duy nhất | [API] quy tắc `reqCode` |
| Integration hỏi điều kiện qua interface, không tự quyết nghiệp vụ | Yêu cầu của bạn |
| Chỉ áp dụng cho chế độ Real; Simulator giữ đường hiện tại | [SRC] CR-038 |

### 5.1 Sequence

```mermaid
sequenceDiagram
  participant B as Business
  participant I as Integration
  participant R as RCS
  participant G as Gate (PLC / người)
  B->>I: yêu cầu (task hoặc leg)
  I->>I: lưu session + reqCode (cùng transaction)
  I->>R: genAgvSchedulingTask
  R-->>I: code 0, data = Task ID
  I->>I: gắn Task ID, xử lý lại callback đang chờ khớp
  R->>I: agvCallback
  I->>I: lưu nguyên văn
  I-->>R: code 0
  I->>I: khớp session, phân loại theo template
  I->>G: điều kiện của trigger?
  G-->>I: đạt
  I->>I: tạo yêu cầu continue (duy nhất)
  I->>R: continueTask(taskCode, taskSeq)
  R-->>I: code 0 (đã nhận, chưa phải đã xong)
  R->>I: callback bước sau (bằng chứng đã chạy)
  I->>B: bằng chứng Pick/Drop theo chính sách được duyệt
```

### 5.2 State machine

```mermaid
stateDiagram-v2
  [*] --> CreatePending
  CreatePending --> Creating
  Creating --> Active: code 0 hoặc 6
  Creating --> CreateRejected: code 1
  Creating --> CreateUnknown: timeout, 99, HTTP lỗi
  CreateUnknown --> Active: đối soát thấy Task
  CreateUnknown --> Creating: gửi lại cùng reqCode
  Active --> RcsCompleted: status 9
  Active --> RcsCancelled: status 5
  Active --> RcsInterrupted: status 10
  RcsCompleted --> Closed: nghiệp vụ đã kết thúc
  RcsCancelled --> Closed: đã đối soát
  RcsInterrupted --> Closed: đã đối soát
```

Năm trạng thái được lưu riêng: RCS Task, từng bước trigger, Pick/Drop, chu trình PLC, nghiệp vụ. `RcsCompleted` không tự đóng nghiệp vụ.

### 5.3 Dữ liệu (một migration, chỉ thêm)

| Bảng | Nội dung chính | Khóa duy nhất |
|---|---|---|
| `rcs_task_sessions` (mới) | loại và ID chủ sở hữu, chế độ, mã WCS, `reqCode` tạo, `rcs_task_id`, `taskTyp`, AGV, trạng thái | mã WCS; `rcs_task_id` |
| `rcs_callback_log` (đã có, thêm cột) | nguyên văn, `reqCode`, `method`, `taskCode`, `robotCode`, vị trí, session, trạng thái: Received / Unmatched / Unclassified / Classified / Triggered | `reqCode` + `taskCode` |
| `rcs_trigger_requests` (mới) | session, trigger ID, `taskSeq`, `reqCode`, nội dung gửi, trạng thái, số lần, HTTP/code/message, bằng chứng xác nhận | session + trigger ID; `reqCode` |

### 5.4 Callback và correlation

- Trả `code 0` khi đã **lưu bền**, kể cả chưa khớp hoặc chưa phân loại; lỗi lưu thì trả khác 0. Hai chữ "tiếp nhận", "phân loại", "kích hoạt" là ba trạng thái khác nhau.
- Khớp theo `rcs_task_id`, dự phòng theo mã WCS. Chưa khớp: thử lại khi session nhận ID; quá hạn thì cảnh báo Admin.
- Cùng `reqCode` khác nội dung: ghi xung đột, không kích hoạt.
- `start`/`outbin`/`end`/`cancel` giữ hành vi hiện tại.

### 5.5 Trigger

Cấu hình `Rcs:Templates:<taskTyp>:Triggers[]` (giai đoạn đầu trong file cấu hình, chưa cần UI):

| Trường | Ý nghĩa |
|---|---|
| `Id`, `After` | Định danh; trigger phải xong trước |
| `On` | `method` và vai trò vị trí (Source / Destination) |
| `TaskSeq` | Sub Task cần tiếp tục |
| `Identifier` | `taskCode` / `wbCode` / `podCode` / `agvCode` theo loại trigger của template |
| `SendNextPosition` | Có gửi `nextPositionCode` |
| `Requires` | Tên các gate: `DestinationAssigned`, `OperatorConfirm`, `PlcReady` |

Chế độ mỗi template: **Off** (mặc định) → **Shadow** (chỉ ghi "sẽ gửi gì") → **Manual** (Admin bấm duyệt) → **Auto**. Chỉ lên Auto sau khi Shadow khớp thực tế. Template không khai trigger chạy như hiện nay.

Sự kiện lặp (callback hoặc PLC) không tạo yêu cầu thứ hai vì khóa session + trigger ID.

### 5.6 ContinueTask, retry, phục hồi

| Tình huống | Xử lý |
|---|---|
| `code 0` / `6` | `Accepted`; chờ bằng chứng bước sau để thành `Confirmed` |
| `code 1` | `Rejected`; **không** Fail task, giữ AGV và tài nguyên, chờ Admin (sửa F-07) |
| Timeout, `99`, HTTP lỗi, backend dừng khi đang gửi | `Unknown` → truy vấn status |
| status 9 | Không gửi lại |
| status 5 / 10 | Hủy yêu cầu, chuyển đối soát |
| status 2 | Không kết luận. Chỉ tự gửi lại cùng `reqCode` khi cấu hình `ResendAfterUnknown` bật (sau khi E4 đạt); nếu không, Admin chọn gửi lại hoặc ghi nhận đã chạy |
| Có callback của bước sau | `Confirmed`, dừng retry |

Mỗi session tối đa một yêu cầu đang bay. Sau restart, worker đọc outbox và inbox chưa xử lý. Theo dõi status cho mọi session đang mở, cả hai chế độ điều phối.

| Lỗi khác | Xử lý |
|---|---|
| PLC không phản hồi / báo 10 | Gate không đạt, không gửi continue, cảnh báo, giữ trạng thái |
| Callback trễ sau khi đóng | Lưu, không tác động |

### 5.7 PLC và bằng chứng Pick/Drop

- PLC layer cung cấp gate `PlcReady` và bằng chứng hoàn tất; không quyết định vận chuyển.
- Handshake thật theo IO map 22/11 **chưa được phép triển khai** (CLAUDE.md 7.9, CR-029): chờ kỹ sư PLC, ghi PLC mặc định bị cấm. Trong mô phỏng, handshake CR-077 giữ nguyên.
- Chính sách bằng chứng theo trạm: `Operator` (mặc định, như hiện nay) / `RcsStep` / `Plc` / kết hợp. `PLC_MissionCompleted = 2` cần nhưng chưa đủ (ADR-0011 D-4).

| Nguồn | Chứng minh được | Còn thiếu |
|---|---|---|
| Callback bước hoàn thành | RCS báo bước đã chạy | Không chứng minh rack đúng; nghĩa method chưa xác nhận |
| PLC | Máy xác nhận giao/nhận | Mapping chưa xác nhận; định danh giao dịch |
| Người vận hành | Quan sát thực tế | Thủ công. Phase 1 **chưa có** thao tác này |

## 6. Kế hoạch triển khai (chỉ sau khi duyệt)

| Bước | Giải quyết | Nội dung | Đổi hành vi |
|---|---|---|---|
| S1 | F-01, F-02, F-08, F-09 | Session, inbox, correlation | Method lạ được nhận (`code 0`) |
| S2 | F-05, F-06, F-07, F-10 | Outbox, retry, theo dõi status | Continue bị từ chối không còn Fail task |
| S3 | F-03, F-12, F-13 | Trigger engine, Off/Shadow/Manual | Không, khi Off |
| S4 | F-04 | Nguồn bằng chứng | Cần quyết định riêng và CR-029 |

### File dự kiến

| File | Thay đổi | Bước |
|---|---|---|
| `WCS.Domain/Rcs/` (thêm entity), `RcsDiagnostics.cs` | Session, callback, trigger request | S1–S3 |
| `WCS.Application/RcsIntegration/` (mới) | Correlator, normalizer, trigger, outbox, monitor, interface gate | S1–S3 |
| `RealDispatch/RcsCallbackService.cs` | Lưu rồi chuyển cho inbox | S1 |
| `RealDispatch/RealDispatchOptions.cs` | Cấu hình template, trigger | S3 |
| `Abstractions/Integration.cs`, `Routing/RoutingAbstractions.cs` | Continue có `taskSeq`, định danh, `reqCode` (thêm tham số, giữ tương thích) | S2 |
| `Infrastructure/RealDispatch/HikRcsClient.cs`, `RealLegDispatcher.cs` | Dùng `data`; query theo Task ID | S1–S2 |
| `Services/TaskOrchestrator.cs`, `Routing/RouteEngine.cs` | Chỉ tại điểm gửi continue và nhận bằng chứng (chế độ Real) | S2 |
| `Persistence/` + migration `AddRcsIntegration` | Bảng và cột mới | S1 |
| `Api/Api/RcsCallbackEndpoints.cs`, `RcsDiagnosticsEndpoints.cs`; trang Callback Monitor | Hiển thị, duyệt Manual | S1, S3 |
| `tests/` (`MockRcsServer`, `Cr030…`, `Cr035RealLegDispatcherTests`, `Cr080…` mới) | Xem mục 8 | mọi bước |

## 7. Rủi ro với quy trình hiện có

| Rủi ro | Giảm thiểu |
|---|---|
| Sửa `TaskOrchestrator`/`RouteEngine` ảnh hưởng FIFO, reservation, PER_AGV | Chỉ chạm đường Real; chạy test hồi quy hai luồng |
| Trả `code 0` cho callback chưa hiểu: RCS không gửi lại | Lưu bền, WCS tự xử lý lại, cảnh báo |
| Trigger cấu hình sai làm AMR chạy sai thời điểm | Mặc định Off, qua Shadow và Manual |
| Đổi Task ID so với mã WCS | Giữ cả hai, khớp theo cả hai |
| Test cũ mong `Unknown method` bị từ chối | Cập nhật theo CR được duyệt |

Rollback: tắt `RealDispatch` hoặc đặt template Off; migration chỉ thêm nên bản cũ chạy được.

## 8. Test sẽ bổ sung

Tạo Task và lưu ID từ `data`; correlation cho cả task Phase 1 và leg Phase 2; method lạ; callback trùng, đến trước response, không khớp; trigger đúng và sai điều kiện; `taskCode` và `taskSeq` gửi đúng; timeout rồi gửi lại cùng `reqCode`; status 2 không xác nhận continue; PLC timeout và giá trị bất thường (mô phỏng); RCS xong nhưng nghiệp vụ chưa xong; restart giữa chừng; Simulator không đổi.

Test dùng RCS giả lập; không thay cho thử nghiệm thực tế.

## 9. Cần xác nhận trên hệ thống thật

Thực hiện khi hiện trường an toàn, bằng template thử.

| Mã | Phép thử / câu hỏi | Quyết định phụ thuộc |
|---|---|---|
| E1 | Tạo Task **có** `taskCode`: `data` trả gì; gửi lại cùng `reqCode` trả gì | Đối soát tạo Task |
| E2 | Callback thô đầy đủ: header, `tokenCode`, IP, `reqCode` khi `Reprocess`; trả `code 1` thì RCS làm gì | Xác thực, chống trùng |
| E3 | Đặt tên method riêng cho "bắt đầu" và "hoàn thành" của cả 5 bước; ghi thời điểm, **không gửi continue** vài phút ở mỗi điểm dừng | Mapping trigger, bằng chứng Pick/Drop |
| E4 | Gửi lại `continueTask` cùng `reqCode` sau khi bước đã chạy; gửi sớm; gửi `taskSeq` đã qua; có/không `nextPositionCode` | `ResendAfterUnknown`, xử lý `code 1` |
| E5 | `queryTaskStatus` khi đang chờ trigger, và với ID không tồn tại | F-06, F-11 |
| E6 | Export XML template `Q1PICKcopy`; `taskSeq` đánh số thế nào | Cấu hình trigger |
| P1 | Kỹ sư PLC: mapping 22/11, thứ tự handshake, reset, định danh giao dịch; nguồn của `D1496`–`D1499` trong Log.txt | S4 |
