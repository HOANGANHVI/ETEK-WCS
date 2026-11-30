# CR-080 – Kết quả: tích hợp RCS (S1, S2) và Dòng thời gian thực thi

| | |
|---|---|
| **Ngày** | 2026-11-30 |
| **Nền** | `main` `1e9f2ef` |
| **Trạng thái** | Đã merge vào `main` (`334dec2`, merge `d4dca8a`) và khởi động lại trên máy cục bộ ngày 2026-11-30 theo chỉ thị của chủ dự án. Chế độ Simulator; không bật Real Mode |
| **Giới hạn kiểm chứng** | Chỉ RCS giả lập và Simulator. **Chưa kiểm với RCS-2000, AMR hay PLC thật** |

## 1. Hành vi đã triển khai

### S1 – Session và callback (chỉ adapter Real)
- Session được lưu **trước** khi gửi `genAgvSchedulingTask`, tách ba định danh: Session ID, `taskCode` của WCS, RCS Task ID.
- RCS Task ID lấy từ `data` (hoặc xác nhận bằng `queryTaskStatus`); dùng cho query, continue, callback. Chưa xác nhận được thì không gửi continue.
- Callback đã xác thực: lưu (che token) rồi mới trả `code 0`; method bất kỳ; khớp cả task Phase 1 và leg Phase 2; chưa khớp thì thử lại trong 24 giờ.
- Gửi lại cùng nội dung: đếm, không xử lý lần hai. Cùng `reqCode` khác nội dung: `Conflict`, không áp dụng. Thiếu trường bắt buộc hoặc không lưu được: `code 1`.
- Chỉ `start`/`outbin`/`end`/`cancel` giữ tác động như trước; method khác chỉ ghi nhận.

### S2 – continueTask và trạng thái
- Mỗi yêu cầu continue là một dòng outbox (một lần cho mỗi task và đích), gửi **một lần**.
- Bị từ chối hoặc không rõ kết quả (kể cả backend dừng khi đang gửi): giữ Task, AGV, Rack, Reservation; không Failed, không hủy, không timeout, không tự gửi lại.
- Status `executing` không còn được coi là đã nhận.
- Admin: gửi lại **cùng** `reqCode`, xác nhận đã chạy tiếp, hoặc đóng session (API `/api/rcs-integration`).
- Theo dõi status mỗi 15 giây: 5/10 đánh dấu cần đối soát, không giải phóng gì; 9 không hoàn thành nghiệp vụ.
- Tự đóng session chỉ khi RCS Completed **và** đã xác nhận Drop **và** không có trạm PLC **và** không còn continue chưa quyết định. Có trạm PLC: Admin đóng sau khi kiểm tra.

## 2. Dòng thời gian thực thi

### Cơ chế cũ được dùng lại
`task_history`, `routing_events`, `rcs_messages`, `rcs_callback_log` (thêm cột), `inventory_transactions`, `station_transactions`, `plc_comm_log`, `plc_exchange_log`, `audit_log`, `system_log`. Dòng thời gian ghép các nguồn này **khi đọc**, không sao chép dữ liệu.

### Khảo sát trước khi bổ sung

| Câu hỏi | Trước CR-080 | Nay |
|---|---|---|
| Request/response RCS | Đã lưu | Thêm vào timeline |
| Callback nguyên văn | Chỉ trong `rcs_messages`, leg Phase 2 không gắn được | Hộp thư riêng, có phản hồi WCS |
| PLC request/response | Frame theo PLC; audit lệnh ghi thật | Thêm vào timeline (frame: chỉ lệnh ghi) |
| Thay đổi giá trị tín hiệu | Không lưu bền | `IO_VALUE_CHANGED`, `SIM_SIGNAL` trong `plc_comm_log` |
| Before / after | Chỉ audit thao tác Admin và sổ tồn kho | Bảng mới `data_changes` |
| Truy ngược về lệnh | Không đủ cho PLC, system log | Theo ID; PLC theo trạm và thời gian (có ghi nhãn) |

### Đã bổ sung
- `data_changes`: trường thay đổi, trước/sau, nguồn (Operator, RCS Callback, Background Worker, Simulator), người, lý do, correlation. Ghi cùng transaction. Đối tượng: TransportOrder, TransportLeg, TransportTask, Rack, Reservation, StationTransaction, Agv, RCS session, continue request.
- API: `/api/trace/orders/{id}`, `/tasks/{id}` (mọi người đăng nhập; không phải Admin thì ẩn nội dung kỹ thuật), `/detail`, `/search` (Admin).
- Màn hình: mục "Dòng thời gian" trong chi tiết lệnh đa chặng và chi tiết nhiệm vụ; tab **Truy vết** trong Nhật ký & chẩn đoán.
- Bộ lọc: nút nhanh (Tất cả, RCS, Callback, PLC, Dữ liệu, Lỗi), loại, nguồn, sự kiện, kết quả, khoảng thời gian. Bấm dòng để xem chi tiết, có nút sao chép.
- Tìm theo: ID lệnh/nhiệm vụ/chặng/session/giao dịch cổng, RequestKey, RCS Task ID, `taskCode`, `reqCode`, mã AMR; thấy cả callback chưa gắn được.

### Sự kiện được trace và dữ liệu lưu

| Nhóm | Dữ liệu |
|---|---|
| CreateTask, ContinueTask, Cancel, Query (khi đổi) | Endpoint, payload (không token), HTTP status, response nguyên văn, code, thời lượng, kết quả |
| Callback | Giờ nhận/xử lý, endpoint, IP nguồn, body, trường đã đọc, phản hồi WCS, trạng thái, số lần lặp, có đổi nghiệp vụ không |
| Trigger / continue | Trigger, đích, lý do chưa gửi, `reqCode`, kết quả, ai quyết định |
| PLC | Trạm, tín hiệu, địa chỉ, kiểu, trước/sau, chiều; frame ghi (hex); quyết định ghi thật |
| Nghiệp vụ | Lịch sử task, sự kiện lệnh, giao dịch cổng, tồn kho, before/after |
| Lỗi | Cảnh báo/lỗi system log cùng correlation |

## 3. Kiểm thử đã chạy

| Kiểm thử | Kết quả |
|---|---|
| Toàn bộ test backend | 1492 đạt, **9 lỗi**; cả 9 lỗi có thông báo giống hệt khi chạy trên `main` |
| `Cr080RcsIntegrationTests`, `Cr080TraceTests`, `Cr080LegContinueTests` (sau lần chạy toàn bộ) | 15/15 đạt |
| Frontend build, `i18n/ops/fleet/mode/dashboard:test` | Đạt |
| `check-i18n` | Còn 1 mẫu log thiếu bản dịch, có từ trước |
| Trình duyệt, bản sao dữ liệu + Simulator | 12/13 đạt. Không đạt: cuộn ngang ở 390 px do thanh trên cùng của ứng dụng (cũng xảy ra ở tab Nhật ký thao tác) |
| Công cụ ghi callback E3 | Đã thử với một request cục bộ |

Mười tiêu chí Timeline: 1, 8 (test và trình duyệt); 2, 3, 4, 5, 6, 9, 10 (test với RCS giả lập); 7 mới kiểm tín hiệu PLC **mô phỏng**; đọc giá trị PLC thay đổi chưa có test riêng.

Hai test `Cr030` được sửa theo D-1.

## 4. File thay đổi

| Nhóm | File |
|---|---|
| Domain | `Rcs/RcsIntegration.cs`*, `Logging/DataChange.cs`*, `RcsDiagnostics/RcsDiagnostics.cs`, `Tasks/TransportTask.cs` |
| Application | `RcsIntegration/`* (2 file), `Abstractions/Tracing.cs`*, `RealDispatch/RcsCallbackService.cs`, `RealDispatchOptions.cs`, `Services/TaskOrchestrator.cs`, `TaskScheduler.cs`, `Routing/RouteEngine.cs`, `PlcSignalHandshake.cs`, `Plc/PlcWorker.cs`, `StationIoHandler.cs`, `DependencyInjection.cs` |
| Infrastructure | `HikRcsClient.cs`, `RealLegDispatcher.cs`, `DataChangeInterceptor.cs`*, `RcsIntegrationRepository.cs`*, `TraceQuery.cs`*, cấu hình EF, 2 migration*, `AmrExecutionSimulator.cs`, `DependencyInjection.cs` |
| Api / Runtime | `RcsIntegrationEndpoints.cs`*, `TraceEndpoints.cs`*, `RcsCallbackEndpoints.cs`, `Program.cs`, hosted services |
| Frontend | `pages/trace/`*, `api/traceTypes.ts`*, `trace.css`*, `messages/trace.ts`*, `client.ts`, `App.tsx`, `logsHub.ts`, `RoutingPage.tsx`, `TasksPage.tsx`, bản dịch, `check-i18n.mjs` |
| Test, công cụ | 3 file `Cr080*`*, `MockRcsServer.cs`, `Harness.cs`, `Cr030…`, `scripts/rcs-callback-capture.mjs`* |
| Tài liệu | CR-080, thiết kế, kiểm chứng, E3, báo cáo này, CHANGELOG, CHANGE_REQUESTS, IMPACT_MATRIX, TRACEABILITY |

(*) file mới.

**Database:** `AddRcsIntegration` (2 bảng, cột cho `rcs_callback_log` và `transport_tasks`), `AddExecutionTrace` (`data_changes`, index). Chỉ thêm. Đã áp lên `wcs_db` ngày 2026-11-30 sau khi sao lưu (41 migration).

## 5. Giới hạn còn lại

### Tích hợp RCS
1. **Phase 1 ở Real chưa chạy trọn:** D-5 giữ người vận hành xác nhận, nhưng Phase 1 **chưa có** nút hoặc API xác nhận Pick/Drop. Cần quyết định để bổ sung.
2. Chưa có trigger engine, không gửi `taskSeq`, luôn gửi `nextPositionCode` (S3).
3. Leg Phase 2 ở Real hầu như không gọi continue (đích chốt trước); đổi rack PH2-05/06 vẫn không gửi được (F-14). Outbox của leg mới được test ở mức lưu trữ.
4. Quyết định của Admin chỉ có API, chưa có màn hình.
5. RCS trả `code 6` không có `data` khi gửi lại tạo Task: ID chưa xác nhận, continue bị giữ đến khi query thấy Task. Nếu RCS bỏ qua `taskCode` của WCS và mất phản hồi tạo Task thì không truy vấn được (E1).
6. Xác thực callback không đổi; khả năng RCS gửi header riêng chưa xác nhận (E2).
7. Callback chuẩn `cancel`/`end` vẫn xử lý như cũ kể cả khi task đang bị giữ.

### Trace
| Chưa trace được | Lý do |
|---|---|
| Sub Task trên RCS | API V3.3 không cung cấp |
| Header HTTP của callback; callback bị từ chối xác thực | Không lưu (chỉ log cảnh báo) |
| Mỗi lần đọc PLC | Chỉ lưu khi giá trị đổi; frame đọc không đưa vào timeline; bỏ HeartBit |
| Liên hệ chắc chắn giữa dòng PLC thật và lệnh | PLC không gửi định danh giao dịch; ghép theo trạm và thời gian |
| Handshake PLC thật | Chưa triển khai (CR-029) |
| Before/after của lịch sử cũ | Chỉ có từ khi áp migration |
| Thay đổi ghi bằng lệnh cập nhật hàng loạt; cấu hình Location | Không qua change tracker hoặc ngoài danh sách đối tượng |
| Gọi API thủ công ở "Chẩn đoán RCS" | Không gắn với lệnh nào |

- `data_changes` chưa có chính sách xóa theo thời gian; dữ liệu sẽ tăng theo số lệnh. Cần theo dõi dung lượng.
- Mô tả trong timeline còn hiện GUID ở một số trường (ví dụ vị trí của rack).

## 6. Bước tiếp theo
1. Chủ dự án kiểm tra trên giao diện (hệ thống đang chạy ở Simulator).
2. Chạy E3 theo [kịch bản](RCS_E3_CALLBACK_CAPTURE.md), sau đó E4–E6.
3. Hỏi đội PLC (P1 trong báo cáo thiết kế).
4. Quyết định giới hạn 1 và 4.
