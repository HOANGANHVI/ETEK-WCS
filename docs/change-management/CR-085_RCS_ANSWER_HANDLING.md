# CR-085 – Xử lý phản hồi continueTask theo hành vi RCS thật

| | |
|---|---|
| **Trạng thái** | **S1 được chủ dự án quyết định** (2026-11-30: "mã 6 không phải thành công, mã 0 mới là thành công") và **đã triển khai, đã merge vào `main`** (7d8660f, merge 9d5d320), áp dụng trên máy phát triển 2026-11-30. S2, S3, S4: `PENDING_APPROVAL` |
| **Nguồn** | Log máy deploy `wcs-rcs-trip-log-20261130-165416.json` (bản `8dea549`), không đưa vào repository |
| **Nền** | Sau CR-084 |

## 1. Bằng chứng

| # | Quan sát trong log (ngày 29 và 30/11) | Ý nghĩa với WCS |
|---|---|---|
| E1 | `continueTask` trả **code `6`** "The request number has already existed" khi bước **chưa** được tiếp tục (lần gửi trước lỗi `99`; sau đó cùng bước mới gửi thành công, code `0`) | WCS đang coi `6` là **đã chấp nhận** (`HikRcsClient`, `RcsTripService`): có thể ghi "đã continue" trong khi AMR đứng yên, và không cho gửi lại |
| E2 | Gửi trước khi AMR chờ tại điểm trigger: code `99` (có lúc `100`) "Status error or sub-task corresponding to trigger ID not found" | Chỉ gửi sau callback "AMR tới" (CR-083 đã làm). Vẫn cần cách gửi lại khi gặp lỗi này |
| E3 | Gửi lại **cùng** `reqCode` sau lỗi: đa số được nhận, vài lần bị từ chối "request number already existed" (code `1` / `6`) khi gửi sát nhau | Lần gửi lại sau một lỗi rõ ràng nên dùng `reqCode` mới |
| E4 | `queryTaskStatus` bị từ chối trùng `reqCode`: trang *Chạy thử RCS* đặt mã theo giây | Mã truy vấn phải duy nhất |

## 2. Đề xuất

| Mã | Thay đổi |
|---|---|
| S1 | Code `6` của `continueTask` → **Chưa rõ** (giữ, chờ Admin), không phải "đã chấp nhận". Code `6` của tạo Task → chưa rõ, hỏi `queryTaskStatus` rồi mới kết luận |
| S2 | Admin gửi lại sau khi RCS **trả lời lỗi** (`1`, `99`, `100`, `6`): `reqCode` mới. Sau timeout / mất kết nối: giữ `reqCode` cũ |
| S3 | Riêng quy trình có kế hoạch RCS: gặp đúng lỗi "sub-task … not found" thì tự gửi lại tối đa 5 lần, cách nhau 5 giây, mỗi lần `reqCode` mới; hết lượt thì chờ Admin. Mọi lỗi khác: không tự gửi lại |
| S4 | Trang *Chạy thử RCS*: mã truy vấn duy nhất; cảnh báo khi "vị trí chờ" không có dạng mã vị trí của callback |

## 3. Ảnh hưởng

| Hạng mục | Nội dung |
|---|---|
| Mã | `HikRcsClient`, `RcsIntegrationService`, `RcsIntegration` (đếm lượt), `RcsPlans`, `RcsTripService`, trang kế hoạch / chạy thử |
| Database | S3 có thể cần cột đếm lượt gửi lại (migration chỉ thêm); đã có cột `Attempts` sẽ được dùng nếu đủ |
| Quy tắc đã duyệt bị đổi | CR-080: "gửi một lần, gửi lại cùng `reqCode`" (S2, S3); CR-030: code `6` được coi là chấp nhận (S1) |
| Test | RCS giả lập trả `6`, `99`, `100`; hết lượt; timeout giữ mã cũ; toàn bộ test backend |
| Rủi ro | S3 gửi lặp lệnh chuyển động: chỉ với đúng thông báo "chưa tới bước", sau callback tới và PLC cho phép. Rollback: triển khai lại bản trước |

## 4. Câu hỏi

| Mã | Câu hỏi | Đề xuất |
|---|---|---|
| Q1 | Đổi cách hiểu code `6` (S1)? | Có |
| Q2 | `reqCode` mới khi gửi lại sau lỗi (S2)? | Có |
| Q3 | Cho tự gửi lại có giới hạn (S3)? | Có, 5 lần × 5 giây |

## 5. S1 đã triển khai

- Chỉ code `0` là thành công, cho mọi lệnh gửi RCS (`HikRcsClient`) và trang *Chạy thử RCS* (`RcsTripService`).
- Code `6` = **chưa rõ**: `continueTask` bị giữ chờ Admin; tạo Task thì WCS hỏi `queryTaskStatus` trước, không tự coi là đã tạo; `cancelTask` chưa được coi là đã hủy; truy vấn trạng thái trả `6` là không kết luận.
- `taskStatus = 6` (đang gửi lại) của `queryTaskStatus` là giá trị khác, không đổi.
- Không migration. Rollback: triển khai lại bản trước.
- **Còn lại khi chưa làm S2:** Admin gửi lại dùng cùng `reqCode`, RCS có thể tiếp tục trả `6`; khi đó kiểm tra trên RCS rồi chọn "Xác nhận AMR đã chạy tiếp" nếu AMR đã chạy.

## 6. Kiểm thử

Ngày 2026-11-30, RCS giả lập: toàn bộ test backend 1528 / 1537 đạt; 9 lỗi đã có sẵn trên `main`. Không đổi giao diện.
