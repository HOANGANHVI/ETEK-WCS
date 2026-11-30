# CR-083 – Quy trình Phase 2 E1 → E2: continueTask theo tín hiệu PLC

| | |
|---|---|
| **Trạng thái** | `APPROVED` theo đề xuất (2026-11-30). **G1 đã triển khai, đã merge vào `main`** (`cd34fcd`, merge `17bdac2`) và áp dụng trên máy phát triển 2026-11-30 (migration `AddRcsPlans`). G2 chưa làm |
| **Yêu cầu** | Chủ dự án, 2026-11-30: thêm nghiệp vụ vận chuyển E1 → E2 như các quy trình PH2, giao tiếp RCS thật; WCS gửi `continueTask` khi PLC cho lấy / cho thả; tín hiệu PLC mô phỏng hoặc thật theo công tắc mô phỏng; trình tự 9 bước đã xác nhận đúng |
| **Nền** | `main` `8dea549` |

## 1. Quy trình

Mã `PH2-15`, "E1 có rack đầy → E2". Tạo lệnh bằng nút chọn quy trình hoặc tín hiệu yêu cầu tại E1. Đích cố định E2; E2 chỉ cần trống, **không** cần yêu cầu nhận. Task RCS: đường đi `E1` → `E2`, `type` `00`.

| # | Sự kiện | WCS làm |
|---|---|---|
| 1 | Tạo lệnh | Gửi tạo Task |
| 2 | Callback AMR tới `E1_1` | `AGV_RequestTranfer = 1` |
| 3 | E1 `PLC_ReaddyTranfer = 1` | `continueTask` `taskSeq 2` |
| 4 | Callback `release` tại `E1_1` | `AGV_TranferCompleted = 3` |
| 5 | E1 `PLC_MissionCompleted = 2` | Ghi đã lấy rack |
| 6 | Callback AMR tới `E2_1` | `AGV_RequestTranfer = 4` |
| 7 | E2 `PLC_ReaddyTranfer = 2` | `continueTask` `taskSeq 4` |
| 8 | Callback `release` tại `E2_1` | `AGV_TranferCompleted = 6` |
| 9 | E2 `PLC_MissionCompleted = 2` | Ghi đã thả rack, hoàn tất |

`taskTyp`, vị trí chờ, method của callback và `taskSeq` là **cấu hình** của quy trình, không viết cứng trong mã.

### Khi bất thường

- Tín hiệu sai giá trị, sai bước, hoặc đến trước callback: không gửi, ghi lại.
- `MissionCompleted = 1`: dừng, không đổi tồn kho, chờ Admin.
- `continueTask` bị từ chối hoặc chưa rõ: giữ AGV, rack, đặt chỗ; không tự gửi lại; Admin gửi lại cùng `reqCode`.
- Không nhận được callback: Admin xác nhận tay AMR đã tới / đã ra, có lý do.
- Khởi động lại backend: trạng thái handshake được lưu, tiếp tục đúng bước, không gửi lại.

## 2. Hai giai đoạn

| Giai đoạn | Tín hiệu PLC | Điều kiện |
|---|---|---|
| **G1** | Mô phỏng (công tắc mô phỏng **bật**), AMR thật | Q1 |
| **G2** | PLC thật (công tắc mô phỏng **tắt**): WCS đọc `D15xx`, ghi `AGV_RequestTranfer` / `AGV_TranferCompleted` | Q2: kỹ sư PLC xác nhận địa chỉ |

Công tắc mô phỏng quyết định nguồn tín hiệu; không bao giờ lấy cả hai cùng lúc. Đổi công tắc khi đang có lệnh PH2-15 chưa xong bị từ chối.

## 3. Ảnh hưởng

| Hạng mục | Thay đổi |
|---|---|
| Điều phối | Chặng có "kế hoạch trigger": gửi tạo Task từ mẫu riêng của quy trình, chờ callback và tín hiệu, `continueTask` có `taskSeq`, không `nextPositionCode` |
| Callback | Gắn với chặng đang chạy và chuyển bước (hiện chỉ ghi nhận) |
| PLC | Handshake được lưu trong database; G2 thêm đọc / ghi PLC thật |
| Tồn kho | Ghi lấy / thả tại bước 5 và 9 |
| Chế độ thật | Chỉ đòi cấu hình RCS cho quy trình được bật dùng ở chế độ thật |
| Database | Migration chỉ thêm |
| Giao diện | Cấu hình trigger của quy trình; tiến trình 9 bước trên chi tiết lệnh; xuất log gồm cả quy trình này |
| Quy trình khác | PH2-01…14, Phase 1: không đổi |
| Công cụ CR-082 | Giữ nguyên |
| Test | RCS và PLC giả lập: đủ 9 bước, sai thứ tự, lặp, timeout, khởi động lại, hai nguồn tín hiệu; toàn bộ test backend |

**Rủi ro chính:** AMR đi vào trạm theo tín hiệu. Ở G1 tín hiệu là người bấm: phải có người giám sát và nút dừng khẩn. Ở G2 địa chỉ PLC sai có thể ghi nhầm thiết bị.

## 4. Câu hỏi cần quyết định

| Mã | Câu hỏi | Đề xuất |
|---|---|---|
| Q1 | Quy định hiện hành: tín hiệu PLC mô phỏng **không** tới RCS thật (CR-041). Bỏ cho PH2-15? | Có, **chỉ** quy trình được đánh dấu; bật mô phỏng ở chế độ thật phải xác nhận, giao diện hiện cảnh báo thường trực |
| Q2 | G2 cần ghi thanh ghi đang bị khóa và chưa được xác nhận (E1 `D1600`–`D1601`, E2 `D1610`–`D1611`). Cho phép? | Chưa. Làm G1 trước; G2 khi kỹ sư PLC xác nhận địa chỉ E1, E2 (log thử cũ dùng dải `D149x`) |
| Q3 | `Mission_Feedback` có ghi không? | Không ghi (chưa thống nhất ý nghĩa) |
| Q4 | Method callback nhận là "AMR tới": `applyToAgv` tại `E1_1`, `applyFromAgv` tại `E2_1`; "đã ra": `release`? | Có; cấu hình được |
| Q5 | `taskTyp` của quy trình? | `Q1PICKcopy` (nhập trên giao diện) |

## 5. Quyết định (2026-11-30)

Chủ dự án duyệt **theo đề xuất**: Q1 có (chỉ quy trình được đánh dấu, phải xác nhận, cảnh báo thường trực); Q2 chưa ghi PLC thật; Q3 không ghi `Mission_Feedback`; Q4 `applyToAgv@E1_1`, `applyFromAgv@E2_1`, `release`; Q5 `Q1PICKcopy`.

## 6. Đã triển khai (G1)

| Hạng mục | Nội dung |
|---|---|
| Quy trình | `PH2-15` trong danh mục quy trình có sẵn: điểm yêu cầu E1, rack đầy, đích E2 |
| Kế hoạch RCS | Trang **Quy trình RCS theo PLC** (Admin): `taskTyp`, vị trí, callback tới / ra, `taskSeq`; tùy chọn bỏ yêu cầu nhận, cho PLC mô phỏng điều khiển AMR thật, gửi mã AMR. Lưu trong database, đổi bị từ chối khi đang có lệnh chạy |
| Điều phối | Gửi một Task `E1 → E2`; `continueTask` kèm `taskSeq`, không `nextPositionCode`, gửi một lần qua outbox của CR-080; nút Continue chung bị từ chối cho chặng này |
| An toàn | Chế độ thật chỉ tạo được lệnh khi mô phỏng PLC đang bật **và** đã xác nhận điều khiển AMR thật; không tắt được mô phỏng khi lệnh đang chạy |
| Thao tác tay | Admin ghi "AMR đã tới" / "AMR đã ra" / thử lại sau lỗi PLC (có lý do); gửi lại hoặc xác nhận `continueTask` bị giữ |
| Log | Xuất log trên trang *Chạy thử RCS* gồm thêm kế hoạch, lệnh, bước, sự kiện, phiên RCS và `continueTask` của quy trình |
| Kiểm tra chuyển chế độ | Khi có quy trình bật kế hoạch RCS, các kiểm tra mapping chung (quy trình / vị trí / template chặng) là **cảnh báo** Admin chấp nhận |
| Database | Migration `AddRcsPlans`: bảng mới `process_rcs_plans`, `leg_trigger_states` |
| Vị trí mặc định | Danh mục vị trí v4 thêm `E1`, `E2` (Station, 1 rack, cần PLC) – chỉ **thêm khi chưa có**; vị trí đã có không đổi. Thiếu hai vị trí này thì `PH2-15` bị giữ ở Draft |

Chưa có kế hoạch RCS được bật thì hành vi của các quy trình không đổi.

## 7. Kiểm thử

Ngày 2026-11-30, RCS và PLC đều là giả lập:

| Kiểm tra | Kết quả |
|---|---|
| Toàn bộ test backend | 1523 / 1532 đạt; 9 lỗi đã có sẵn trên `main` (Cr040 ×2, Cr039 ×3, Cr036A1 ×1, Cr035 ×2, Cr010Api ×1) |
| `Cr083PlcDrivenContinueTests` | 7 / 7 đạt |
| Giao diện | build đạt; i18n 76, ops 92, mode 47, fleet 48, dashboard 24 đạt; `check-i18n` còn 1 lỗi có sẵn |
| Trình duyệt trên bản sao database, RCS giả lập tại máy | Đủ 9 bước: 1 lệnh tạo, 2 `continueTask`, rack từ E1 sang E2; không lỗi JavaScript, không lỗi server |

## 8. Giới hạn còn lại

- Phải khai báo **phạm vi hàng đợi** cho `PH2-15` (trang *Quy trình*), nếu không lệnh ở trạng thái chờ `SCOPE_UNDETERMINED`.
- Nếu máy còn quy trình khác cũng lấy rack tại E1, tín hiệu `PLC_MissionRequest = 1` bị từ chối `PROCESS_AMBIGUOUS` (tín hiệu không mang loại rack; WCS không tự chọn). Tạo lệnh bằng cách chọn quy trình, hoặc tắt trigger E1 của quy trình kia.
- **Chưa kiểm chứng với RCS thật.** Ý nghĩa callback và `taskSeq` 2 / 4 dựa trên một lần thử ngày 29/11.
- PLC thật **chưa nối** cho quy trình này (G2): tắt mô phỏng PLC ở chế độ thật thì không tạo được lệnh `PH2-15`.
- Trạng thái bật mô phỏng và thanh ghi mô phỏng nằm trong bộ nhớ: sau khi khởi động lại backend, Admin phải bật và xác nhận lại; các bước đã lưu vẫn giữ.
- Quy trình dùng kế hoạch RCS phải có đúng một điểm yêu cầu, một chặng, một đích cố định.
- Mặc định không gửi `agvCode`: RCS chọn AMR.
- Tín hiệu mô phỏng là người bấm: phải có người giám sát AMR và nút dừng khẩn.

## 9. Rollback

Tắt kế hoạch RCS của `PH2-15` (sau khi không còn lệnh đang chạy) để ngừng dùng. Quay lại bản trước: triển khai lại mã trước CR-083; hai bảng mới không được bản cũ sử dụng, có thể giữ nguyên (không xóa dữ liệu).
