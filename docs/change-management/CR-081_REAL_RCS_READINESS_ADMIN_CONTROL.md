# CR-081 – Sẵn sàng chạy RCS thật và chuyển các cổng chặn từ `.env` sang quyền Admin

| | |
|---|---|
| **Trạng thái** | `APPROVED theo đề xuất Q1–Q5 (chủ dự án, 2026-11-30) – ĐÃ HIỆN THỰC, kiểm trên RCS giả lập và Simulator – ĐÃ MERGE VÀO MAIN (1992801, merge adfb742) và áp trên máy cục bộ 2026-11-30` |
| **Yêu cầu** | Chủ dự án, 2026-11-30: đánh giá sẵn sàng chạy RCS thật; bỏ các cơ chế chặn thao tác / chuyển đổi cấu hình bằng `.env`; chỉ cần tài khoản Admin là thao tác được toàn bộ |
| **Nền** | `main` `511b25d` |

## 1. Kết luận

**Chưa sẵn sàng chạy thật.** Bỏ cổng chặn không đủ để chạy được: còn thiếu cấu hình tại hiện trường, một số chức năng và việc kiểm chứng với RCS thật.

## 2. Việc còn thiếu để chạy với RCS thật

| # | Hiện trạng | Hệ quả khi chạy Real | Ai xử lý |
|---|---|---|---|
| R1 | Chưa có `positionCode` của các vị trí, `taskTyp` của luồng, `LegTemplate` | Không chuyển được sang Real; không gửi được lệnh | Đội RCS cung cấp; WCS nhập |
| R2 | Chưa thử lần nào với RCS-2000 thật; lần kiểm tra kết nối gần nhất là mô phỏng; E3–E6 chưa chạy | Không biết RCS chấp nhận định dạng, method callback, `continueTask` hay không | Thử tại hiện trường |
| R3 | Phase 1 không có nút hoặc API xác nhận Pick/Drop | Task đứng ở Executing, không hoàn thành | WCS (D-5) |
| R4 | Phase 2: mỗi leg là một Task Source → Destination; chưa có trigger, `taskSeq` (S3) | Chỉ đúng nếu RCS có template chạy thẳng, AMR không chờ cho phép tại trạm | Quyết định + template |
| R5 | PH2-05 / PH2-06 (đổi rack): leg tạo không có đích | Không chạy được ở Real (F-14) | WCS + template |
| R6 | PLC thật chưa nối, chưa có handshake thật (CR-029) | WCS không phối hợp cửa / liên động trạm khi AMR vào | Đội PLC; WCS |
| R7 | "Trạm yêu cầu nhận" (CR-079) chỉ ghi từ tín hiệu mô phỏng, bị từ chối ở Real | Trạm PLC chỉ nhận rack khi đã có lệnh giao hàng của trạm đó | WCS |
| R8 | Callback chưa bật; chưa biết RCS gửi được header xác thực hay không | Không nhận phản hồi; có thể phải lọc theo địa chỉ nguồn | Cấu hình hai phía |
| R9 | Không hủy được leg đã gửi; quyết định của Admin cho `continueTask` bị giữ chỉ có API | Xử lý sự cố phải làm trên RCS hoặc gọi API | WCS |
| R10 | Đang có một lệnh PH2-01 Simulator chưa kết thúc | Chặn chuyển sang Real cho đến khi kết thúc | Vận hành |

## 3. Cổng chặn hiện có và đề xuất

| Cấu hình `.env` | Đang chặn | Đề xuất |
|---|---|---|
| `RCS_REAL_DISPATCH_ENABLED` | Chọn chế độ AGV thật; mọi lệnh thật | Bỏ; chế độ do Admin chọn trên giao diện |
| `RCS_REAL_DISPATCH_CONFIG_FILE` | Mapping vị trí, `taskTyp`, template | Màn hình Admin, lưu database |
| `RCS_CALLBACK_ENABLED`, `_SHARED_SECRET`, `_ALLOWED_SOURCE` | Nhận callback | Màn hình Admin; vẫn bắt buộc có xác thực |
| `RCS_FLEET_SOURCE` | Fleet thật (điều kiện để chuyển Real) | Tự theo chế độ vận hành |
| `RCS_ALLOW_SIMULATOR_IN_PRODUCTION` | Gửi lệnh mô phỏng ở Production | Bỏ; Admin chọn chế độ Simulator là đủ |
| `RCS_DISPATCH_MODE` | Cách chọn AMR | Giữ `Legacy`, không đưa lên giao diện |
| `WCS_ALLOW_NETWORK_PROBE` | Thử kết nối TCP | Màn hình Admin |
| `PLC_MODE`, `PLC_ALLOW_LIVE_CONNECTION`, `PLC_WRITE_ENABLED`, `PLC_ALLOW_SIMULATOR_IN_PRODUCTION` | Kết nối và ghi PLC thật | Màn hình Admin, có xác nhận và audit |
| `PLC_WRITE_ALLOWLIST` và `Plc:Write:ReservedAddresses` | Ghi vào địa chỉ chưa khai báo / chưa xác nhận | **Cần quyết định Q2** |
| `WCS_CONFIG_TRANSFER_ENABLED`, `Simulator:ExposeApi`, `VITE_ENABLE_ENGINEERING_TOOLS` | Công cụ kỹ thuật, không chặn vận hành | Giữ nguyên |

### Kiểm tra không nằm trong `.env`

| Kiểm tra | Đề xuất |
|---|---|
| Còn task / lệnh dở dang khi đổi chế độ; dispatch Real chưa rõ kết quả sau khi khởi động lại | Giữ: tránh gửi trùng và lệch tồn kho |
| Kết nối RCS, mapping, callback, fleet mới khi chuyển Real | **Cần quyết định Q3** |
| `PER_AGV`, khóa AGV / rack / vị trí, idempotency, không ghi rack tới đích khi mới gửi lệnh, BP-04 `REVIEW` | Giữ: quy tắc được bảo vệ, không phải cổng cấu hình |

## 4. Câu hỏi cần chủ dự án quyết định

| Mã | Câu hỏi | Đề xuất |
|---|---|---|
| Q1 | Chuyển toàn bộ công tắc RCS và mạng ở mục 3 sang màn hình Admin? | Có |
| Q2 | Với ghi PLC thật, có bỏ cả danh sách điểm được khai báo và vùng thanh ghi bị khóa của IO map chưa xác nhận? | **Không bỏ.** Ghi nhầm thanh ghi có thể tác động cửa hoặc chuyển động; trái CLAUDE.md 7.5, 7.9 (CR-044). Bỏ chỉ khi PLC engineer xác nhận IO map, hoặc chủ dự án chỉ thị rõ |
| Q3 | Điều kiện chuyển Real: giữ chặn, hay cho Admin bỏ qua kèm lý do? | Giữ chặn với kết nối và mapping (thiếu thì không gửi được); callback và fleet thành cảnh báo, Admin xác nhận kèm lý do |
| Q4 | Bổ sung xác nhận Pick/Drop cho Phase 1 (nút Admin)? | Có (bắt buộc để chạy Real) |
| Q5 | Lần chạy thật đầu tiên dùng luồng nào? | Một luồng Phase 2 đơn giản, một AMR, khu vực không cần liên động PLC |

## 5. Ảnh hưởng nếu được duyệt theo đề xuất

- **Module:** `RealDispatchOptions` và nơi đọc, `ExecutionModeService`, `RcsDispatchGuard`, `RcsCallbackEndpoints`, đăng ký fleet client, cấu hình PLC runtime, trang Vận hành / Kết nối, API Phase 1 xác nhận Pick/Drop, `docker-compose.yml`, `.env.example`.
- **Database:** migration thêm bảng cấu hình RCS và PLC runtime; chỉ thêm.
- **API / tích hợp:** thêm API Admin; endpoint callback luôn được đăng ký, bật tắt khi chạy; giá trị cũ trong `.env` được nhập một lần làm giá trị đầu.
- **Test hồi quy:** `Cr030`, `Cr035`, `Cr038`, `Cr044`, `Cr080`, toàn bộ backend, frontend build.
- **Rủi ro:** một tài khoản Admin bật được điều khiển AGV thật; giảm bằng hộp xác nhận, lý do, audit, mặc định tắt sau khi nâng cấp.
- **Rollback:** quay lại bản trước; bảng mới không ảnh hưởng bản cũ.

R4–R7 và R9 không nằm trong CR này, trừ khi chủ dự án yêu cầu thêm.

## 6. Đã hiện thực

| Quyết định | Nội dung |
|---|---|
| Q1 | Trang **Cấu hình chạy thật** (Admin): điều phối RCS (cổng, mã vị trí, luồng, mẫu leg), callback, kiểm tra mạng, nguồn đội xe, ba công tắc PLC. Lưu vào bảng `runtime_settings`, có lý do và audit, dùng ngay không khởi động lại. Chưa lưu thì dùng giá trị cấu hình triển khai |
| Q1 | Bỏ `Rcs:RealDispatch:Enabled`: chế độ vận hành do Admin chọn là công tắc duy nhất. Endpoint callback luôn đăng ký, trả 404 khi tắt. API mô phỏng và mô phỏng AMR không hoạt động ở chế độ Real |
| Q1 | Production không còn từ chối khởi động vì PLC hoặc đội xe mô phỏng (chỉ cảnh báo); vẫn từ chối PLC mô phỏng cùng `Plc:Integration:Enabled` |
| Q2 | Giữ `PLC_WRITE_ALLOWLIST`, vùng thanh ghi bị khóa và duyệt ghi từng IO |
| Q3 | `CALLBACK_CONFIG`, `FLEET_REAL_FRESH` là cảnh báo, Admin chấp nhận và được ghi audit; kết nối, mapping, việc dở dang, khôi phục vẫn chặn |
| Q4 | `POST /api/tasks/{id}/confirm-pick` và `confirm-drop` (Admin) cùng nút trong chi tiết nhiệm vụ |

## 7. Giới hạn sau khi hiện thực

- Chưa kiểm với RCS-2000, AMR hay PLC thật. R1, R2, R4–R10 còn nguyên.
- Xác nhận Pick/Drop Phase 1 vẫn theo quy tắc 1.6: tại vị trí yêu cầu PLC cho phép (A1, A2, B1, B2) phải có `PLC permission`. Khi PLC thật chưa nối thì không có tín hiệu này, nên chỉ luồng không qua trạm PLC (ví dụ BP05) chạy trọn ở Real. Bỏ quy tắc cần quyết định riêng.
- Ở chế độ Real nếu PLC để Simulator thì giá trị PLC vẫn là mô phỏng (như trước); cần kiểm tra mục PLC trước khi chuyển Real.
- Cấu hình chạy thật chưa nằm trong xuất / nhập cấu hình.
- Thiết kế cho một tiến trình backend.
- Đổi mapping khi đang có việc Real không bị chặn; có audit.
- Điều kiện chuyển Real vẫn đòi `positionCode` cho **mọi** vị trí mà luồng Phase 1 khai báo (F1–F5, A1, A2, B1, B2), kể cả khi vị trí đó không tồn tại trong database hoặc luồng không dùng. Trang cấu hình có nút thêm đủ các vị trí này.

## 8. Kiểm thử đã chạy (2026-11-30)

| Kiểm thử | Kết quả |
|---|---|
| Toàn bộ test backend | 1502 đạt, 9 lỗi; cả 9 lỗi có thông báo giống hệt khi chạy trên `main` |
| `Cr081RuntimeSettingsTests` và các nhóm liên quan, chạy lại sau chỉnh sửa cuối | 175/175 đạt |
| Frontend build, `i18n/ops/fleet/mode/dashboard:test` | Đạt |
| `check-i18n` | Còn 1 mẫu log thiếu bản dịch, có từ trước |
| `Test-DeploymentLogging`, `Test-PlcWriteConfig`, `Test-DockerAcceptancePackage` | Đạt (bài cuối chạy từ PowerShell: 49/49; chạy qua Git Bash lỗi 1 bài do mã hóa chữ) |
| Trình duyệt, bản sao dữ liệu + Simulator, địa chỉ RCS là cổng đóng trên máy | 18/18 đạt |
| `compose-smoke.sh` (đã sửa) | Đạt trong CI của commit merge `adfb742` (máy cục bộ không có Docker) |
