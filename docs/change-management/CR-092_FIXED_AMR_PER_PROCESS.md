# CR-092 – Cố định AMR cho từng quy trình

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-01). **Đã triển khai, đã merge vào `main`** (786689c, merge 95b2b93), áp dụng trên máy phát triển 2026-12-01 |
| **Yêu cầu** | Chủ dự án, 2026-12-01: gán mã AMR cho quy trình để thử từng AMR. Có mã thì bản tin tạo Task mang mã đó; để trống thì không gửi, RCS tự chọn |
| **Nền** | `main` `bcc0446` |

## 1. Hiện trạng

- Kế hoạch RCS có ô `sendAgvCode`: nếu bật, WCS gửi mã của AGV do **WCS** chọn theo loại rack. Mặc định tắt (RCS chọn).
- Ở chế độ điều phối mặc định (`Legacy`), WCS vẫn giữ một AGV nội bộ theo loại rack cho mỗi chặng để bảo đảm `PER_AGV`, kể cả khi không gửi mã.

## 2. Quyết định (2026-12-01)

| Mã | Trả lời của chủ dự án |
|---|---|
| Q1 | WCS **vẫn gửi lệnh**; hàng chờ do RCS tự xử lý |
| Q2 | Cho nhập mã chưa khai ở trang AGV |
| Q3 | Chỉ gán theo từng quy trình; không nhập thì bản tin tạo Task để trống, RCS tự chọn |

**Thay đổi một quy tắc được bảo vệ:** theo Q1, với quy trình **có mã AMR cố định** ở chế độ Real, WCS không còn giữ `PER_AGV`: có thể có nhiều Task chưa xong cho cùng một AMR, RCS xếp hàng. Quy trình để trống mã giữ nguyên cách cũ.

## 3. Hành vi đã triển khai

| Quy trình có kế hoạch RCS, lệnh Real | Bản tin `genAgvSchedulingTask` | AGV nội bộ của WCS |
|---|---|---|
| Có mã AMR | `agvCode` = mã đã nhập | Không giữ, không chờ; bỏ qua AGV bận, bị tắt hoặc đang bị giữ |
| Để trống | Không có `agvCode` | Như trước (một AGV theo loại rack cho mỗi chặng, `PER_AGV`) |

- Ô **Mã AMR cố định** (tối đa 5 ký tự) trên từng quy trình; cấu hình dùng chung không có.
- Chi tiết lệnh ghi sự kiện `LEG_DISPATCHING agvCode <mã>`. `RobotCode` của chặng vẫn lấy từ callback của RCS (D-2).
- Quy tắc một giao dịch đang hoạt động tại mỗi cổng trạm vẫn giữ.
- Ô `sendAgvCode` đã bỏ; giá trị đã lưu bị bỏ qua.
- Chặng gán AMR cố định đang chạy không làm kiểm tra đổi chế độ điều phối từ chối khi khởi động lại.

## 4. Ảnh hưởng

| Hạng mục | Nội dung |
|---|---|
| Mã | `RcsPlans`, `HikRcsClient`, `RealLegDispatcher`, `RouteEngine`, `RoutingRepository`, `DispatchModeGuard`, `RcsPlansPage` |
| Database, PLC | Không đổi, không migration. `Mission_Feedback` vẫn theo bảng AMR → 1-3 |
| Không đổi | Phase 1, Simulator, trao đổi rack, quy trình không có kế hoạch RCS, công cụ *Chạy thử RCS* |
| Rủi ro | Chưa kiểm chứng RCS hiện trường chấp nhận `agvCode` với `taskTyp` đang dùng. Mã sai: RCS từ chối hoặc Task đứng chờ |
| Rollback | Xóa mã trên giao diện, hoặc triển khai lại bản trước |

## 5. Kiểm thử

Ngày 2026-12-01, PLC và RCS giả lập: toàn bộ test backend 1542 / 1552 đạt. 10 lỗi: 9 đã có sẵn trên `main`; 1 là `PlcWorkerTests.One_PLC_going_offline…` (phụ thuộc thời gian; mã liên quan không đổi; chạy riêng 5 lần đều đạt 8 / 8). Giao diện build và các bộ test đạt. Chưa thử trên trình duyệt và chưa chạy với RCS thật.
