# CR-082 – Chuyến chạy thử RCS: Admin duyệt từng continueTask

| | |
|---|---|
| **Trạng thái** | `APPROVED theo đề xuất Q1–Q4 (chủ dự án, 2026-11-30), được phép dùng với RCS thật – ĐÃ HIỆN THỰC, mới kiểm trên RCS giả lập – ĐÃ MERGE VÀO MAIN (f34dec1, merge d10956d) và áp trên máy lập trình 2026-11-30` |
| **Yêu cầu** | Chủ dự án, 2026-11-30: chạy thử E1 lấy rack → E2 thả rack, `continueTask` theo đúng quy trình, "Admin bấm duyệt từng continueTask" |
| **Quy trình nền** | `../reports/TEST_E1_E2_CONTINUETASK.md` |
| **Nền** | `main` `1af63a4` |

## 1. Phạm vi

Một công cụ **chạy thử** riêng: WCS tạo Task trên RCS, nhận callback, hiển thị bước đang chờ; **Admin bấm duyệt** thì WCS mới gửi `continueTask`.

**Không làm:** tự gửi theo callback hoặc PLC (S3 của CR-080); thay đổi tồn kho, rack, đặt chỗ, AGV; ghi hoặc đọc PLC; thay đổi quy trình Phase 1, Phase 2.

## 2. Hành vi

### Mẫu chuyến (Admin khai báo, không viết cứng trong mã)

| Trường | Ví dụ E1 → E2 |
|---|---|
| Tên, `taskTyp` | `E1 → E2`, `Q1PICKcopy` |
| Đường đi (`positionCode`, `type`) | E1, E2 (`type` cần xác nhận) |
| Mã AMR | tùy chọn |
| Các bước: thứ tự, tên, `taskSeq`, vị trí chờ, danh sách việc phải xác nhận | 1: "Cho vào lấy", `2`, `E1_1`; 2: "Cho vào thả", `4`, `E2_1` |

### Chạy

1. Admin chọn mẫu, tích xác nhận "gửi tới **RCS thật**", ghi lý do → lưu session trước, gửi `genAgvSchedulingTask`, lưu Task ID từ `data`.
2. Màn hình hiện trạng thái Task, bước kế tiếp, callback đã nhận (giờ, method, vị trí, mã AMR).
3. Bước kế tiếp chỉ gửi khi Admin **tích đủ danh sách xác nhận** và bấm duyệt. Chỉ duyệt được bước kế tiếp, không nhảy bước.
4. Chưa thấy callback tại vị trí chờ của bước: hiện cảnh báo, Admin phải tích thêm một xác nhận riêng. WCS không suy nghĩa của method.
5. `continueTask` gửi `taskCode` và `taskSeq`, **không** gửi `nextPositionCode`; gửi một lần. Bị từ chối hoặc không rõ kết quả: giữ nguyên, Admin chọn gửi lại **cùng `reqCode`**, hoặc xác nhận bước đã chạy.
6. Nút hủy Task (`cancelTask`, `forceCancel 0`) và đọc trạng thái.
7. Admin đóng chuyến, chọn Đạt / Không đạt, ghi chú. Không tự đóng.
8. Mọi lần gửi, callback, quyết định được lưu và xem được trên dòng thời gian (CR-080).

### Ràng buộc

- Mỗi lúc chỉ một chuyến chưa đóng.
- Không tạo được chuyến khi còn task / lệnh chế độ Real chưa kết thúc.
- Chỉ Admin. Không gửi gì khi chưa lưu kết nối RCS.

## 3. Ảnh hưởng

| Hạng mục | Thay đổi |
|---|---|
| Backend | Mới: entity mẫu chuyến / chuyến / bước, service, API Admin `/api/rcs-trips`. Sửa: `HikRcsClient` (tạo Task từ đường đi nhập tay; continue có `taskSeq`), gắn callback vào chuyến, dòng thời gian |
| Database | 1 migration `AddRcsTrips`, chỉ thêm 3 bảng |
| Giao diện | Trang **Chạy thử RCS** (Admin) |
| Đang chạy | Phase 1, Phase 2, Simulator, tồn kho, PLC: không đổi |
| Test | RCS giả lập: tạo, hai lần duyệt, từ chối, timeout, gửi lại, duyệt trùng, nhảy bước, callback trước response, không phải Admin; toàn bộ test backend; trình duyệt |
| Rollback | Bỏ trang và API; bảng mới không ảnh hưởng bản cũ |

**Rủi ro chính:** AMR di chuyển thật theo nút bấm của Admin, WCS không kiểm tra liên động PLC. An toàn dựa vào người xác nhận tại hiện trường và nút dừng khẩn.

## 4. Triển khai tại hiện trường (cần để nhận callback)

Backend trên máy hiện tại chỉ nghe `localhost:5007`. Để RCS gọi tới được: cho backend nghe trên địa chỉ LAN, mở firewall, đăng ký ứng dụng trên RCS trỏ tới đường dẫn callback của WCS, bật callback và khai báo địa chỉ nguồn của RCS tại *Cấu hình chạy thật*.

## 5. Câu hỏi cần quyết định

| Mã | Câu hỏi | Đề xuất |
|---|---|---|
| Q1 | Chạy chuyến thử khi WCS đang ở chế độ nào? | **Mọi chế độ**, như công cụ *Chẩn đoán RCS*, có xác nhận "RCS thật" mỗi lần tạo. Bắt buộc chế độ Real sẽ đòi mã vị trí cho mọi luồng, kể cả không dùng |
| Q2 | Chưa thấy callback tại vị trí chờ: chặn hẳn hay cho duyệt kèm xác nhận riêng? | Cho duyệt kèm xác nhận riêng, vì cấu hình callback chưa được kiểm chứng |
| Q3 | Điều kiện "chưa làm S3 trước khi có E3–E6" (CR-080) có áp dụng cho công cụ duyệt tay này không? | Không áp dụng: không có trigger tự động, và công cụ tạo ra dữ liệu E3 |
| Q4 | Có đổi cách backend nghe (mục 4) trên máy này khi triển khai? | Có, chỉ mở cho địa chỉ của RCS trong firewall |

## 6. Khác với thiết kế ở trên

| Thiết kế | Hiện thực | Lý do |
|---|---|---|
| Sửa `HikRcsClient` | Gửi qua mô-đun *Chẩn đoán RCS* sẵn có | Dùng lại lịch sử gọi, che dữ liệu nhạy cảm và audit; không đụng đường điều phối |
| Dùng session và dòng thời gian CR-080 | Chuyến thử có bảng riêng; màn hình chuyến hiện lệnh đã gửi và callback | Chuyến thử không bị bộ theo dõi trạng thái tự xử lý |
| Q4: đổi cách nghe trên "máy này" | Máy này là máy lập trình, không nối RCS (chủ dự án, 2026-11-30): **không đổi**. Máy deploy dùng đường `/rcs/` sẵn có của nginx | Thêm tùy chọn `Deployment:RemoteCallbackOnly` cho bản chạy không qua Docker, mặc định tắt |

## 7. Giới hạn

- Chưa kiểm với RCS-2000, AMR hay PLC thật.
- Không gửi `tokenCode` (quyết định trước của công cụ chẩn đoán). Nếu RCS tại hiện trường đòi token thì lệnh bị từ chối.
- Không gửi `taskCode` khi tạo Task (như lần thử 29/11): nếu mất phản hồi, Admin đọc Task ID trên RCS rồi nhập vào.
- WCS không kiểm tra liên động PLC; không đổi tồn kho, nên phải sửa tồn kho sau chuyến.
- Địa chỉ nguồn của callback qua Docker Desktop có thể không phải địa chỉ RCS (xem `deployment/README.md`).
- Callback không bị xóa khỏi hộp thư khi chuyến đóng.

## 8. Log để phân tích lỗi (bổ sung theo yêu cầu 2026-11-30)

Log có cấu trúc cho mỗi lệnh, phản hồi, thao tác và lần từ chối duyệt; một dòng cho mỗi lời gọi HTTP tới đường callback (lời bị từ chối kèm nội dung đã che); nút **Xuất log** tạo một tệp JSON; script `collect-trip-log.ps1` gom log container.

## 9. Kiểm thử đã chạy

| Kiểm thử | Kết quả |
|---|---|
| Toàn bộ test backend (trước phần log) | 1514 đạt, 9 lỗi có sẵn trên `main` |
| Sau phần log: các nhóm Cr006/007/021/030/032/033/038/080/081/082 và log | 352/356; 1 lỗi lộ `tokenCode` trong tệp log (đã sửa), 3 lỗi `Cr039` có sẵn |
| Sau khi sửa: Cr030, Cr080, Cr081, Cr082 | 68/68 |
| Frontend build và 5 bộ test | Đạt; còn 1 mẫu log thiếu bản dịch, có từ trước |
| Trình duyệt, bản sao dữ liệu + RCS giả lập trên máy | 16/16 |

## 10. Hướng tiếp theo

Chủ dự án xác định (2026-11-30) nhu cầu là một **quy trình Phase 2 E1 → E2**, `continueTask` gửi theo tín hiệu PLC cho lấy / cho thả (mô phỏng hoặc thật theo công tắc mô phỏng). Việc đó là một thay đổi riêng, **chưa hiện thực**. CR-082 được giữ làm công cụ chạy tay và nguồn log.
