# CR-118 – Kiểm tra kết nối RCS dùng kết quả polling queryAgvStatus

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "RCS liên tục polling để check số AMR, nếu có feedback thì cái này phải thành OK"; "Duyệt CR-118"). **Đã triển khai trên nhánh `feature/cr-118-rcs-check-uses-polling`, chưa merge** |
| **Phạm vi** | Chỉ bài kiểm tra kết nối RCS (`ConnectionConfigService.TestAsync`) và bản dịch thông báo. Không đổi việc polling, không gửi thêm gì tới RCS, không đụng luồng PH2 |

## Hiện trạng trước CR-118

- Bài kiểm tra chỉ mở cổng TCP rồi đóng; khi cổng mở luôn báo "Cổng TCP đang mở. Chưa gọi API RCS nên chưa kiểm tra được xác thực và giao thức", kể cả khi việc polling `queryAgvStatus` (FleetService) đang nhận phản hồi đều đặn.
- Ghi nhận 2026-12-03 trên máy phát triển: polling nguồn Real chưa từng thành công (`RCS_TIMEOUT`, hơn 3600 lần liên tiếp) dù cổng TCP mở.

## Thay đổi

Khi cổng TCP mở được (kiểm tra mạng thật đang bật), WCS đọc trạng thái polling đã lưu của nguồn Real (`rcs_fleet_state`); độ "mới" theo `Rcs:Fleet:StaleAfterSeconds` (mặc định 3 chu kỳ, tối thiểu 15 s):

| Trạng thái polling | Kết quả |
|---|---|
| Lần thành công gần nhất còn mới | **Thành công** – `[RCS_API_OK]`: RCS đang trả lời queryAgvStatus (thời điểm, số AMR); giao thức và xác thực đã được xác nhận qua polling |
| Polling đang chạy nhưng không có phản hồi thành công mới | **Lỗi** – `[RCS_API_NOT_ANSWERING]`: mã lỗi gần nhất, số lần liên tiếp, lần thành công cuối (nếu có) |
| Nguồn Simulator, chưa có dữ liệu, hoặc polling không chạy | Như trước: `[RCS_TCP_OPEN]` |
| Không mở được cổng TCP | Như trước |

- Kết quả kiểm tra chỉ để hiển thị; không là điều kiện chuyển chế độ Real.
- Không có migration, không đổi API (chỉ nội dung thông báo).

## Kiểm thử (2026-12-03)

- `Cr118RcsCheckPollingTests` (5): phản hồi mới → OK; polling lỗi → Lỗi; thành công cũ không được tính khi đang lỗi; Simulator / polling dừng / chưa có dữ liệu → giữ kết quả TCP; cổng đóng → như trước; bài kiểm tra không gọi RCS. `ConnectionConfigServiceTests` đạt nguyên trạng.
- i18n:check, i18n-smoke 76, tsc đạt. Toàn bộ test backend: chạy trên `main` sau khi gộp CR-116…CR-119.

## Rủi ro / rollback

- Ở nơi RCS chưa phản hồi queryAgvStatus, bài kiểm tra nay báo Lỗi thay vì "cổng mở" – đúng thực tế, cần kiểm tra cấu hình RCS / mạng.
- Rollback: revert commit.
