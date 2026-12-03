# CR-119 – Giám sát tài nguyên: CPU / RAM và dung lượng của chính ứng dụng WCS

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "bổ sung thêm thông tin tổng dung lượng mà ứng dụng đang sử dụng bao gồm code và dữ liệu trong database… CPU / RAM ứng dụng chiếm dụng"; "Duyệt CR-119", ngưỡng mặc định). **Đã triển khai và merge vào `main` 2026-12-03 (merge 6097225, commit 09b8798)** |
| **Phạm vi** | Thêm số liệu (chỉ đọc). Không có chức năng xóa dữ liệu – việc đặt thời hạn lưu cho các bảng lớn là một CR riêng khi chủ dự án quyết định |

## Thay đổi

- Trang Tổng quan → *Giám sát tài nguyên máy chủ*: thêm tab **"Ứng dụng WCS"** cạnh *Container WCS* và *Máy chủ*:
  - **CPU ứng dụng**: % CPU của tiến trình backend WCS (100% = mọi lõi), đo giữa hai mẫu.
  - **RAM ứng dụng**: bộ nhớ đang dùng (working set), % so với RAM của máy, số luồng.
  - **Dung lượng ứng dụng**: mã ứng dụng (thư mục cài đặt) + database (`pg_database_size`), kèm tách từng phần.
  - **Thời gian chạy ứng dụng**; biểu đồ lịch sử CPU / RAM của ứng dụng.
  - **Các bảng dữ liệu lớn nhất** (10 bảng): dung lượng, số dòng (ước tính của PostgreSQL), cách tự dọn hiện có (`system_log` sau 90 ngày, `plc_comm_log` sau 30 ngày, `rcs_api_tests` giữ các lần gần nhất; các bảng khác: không).
  - Ghi chú: PostgreSQL và web server là tiến trình / container riêng nên CPU, RAM của chúng không nằm trong số liệu này.
- Ngưỡng dung lượng database (cấu hình `ResourceMonitoring:DatabaseWarningGb` = 5, `DatabaseCriticalGb` = 20): vượt ngưỡng → trạng thái Cảnh báo / Nghiêm trọng và gợi ý các bảng lớn chưa có tự dọn.
- Dung lượng đo 5 phút một lần (`ResourceMonitoring:StorageIntervalMinutes`), lần đầu khoảng 10 giây sau khi khởi động; tiến trình đo theo chu kỳ lấy mẫu hiện có (5 giây).
- API `GET /api/system/resources`: thêm `app` (nhóm số liệu nguồn `App`), `storage` (thời điểm đo, ngưỡng, các bảng lớn nhất) và `appCpu` / `appMemory` trong lịch sử. Không đổi trường cũ.
- Không có migration, không đụng luồng PH2.

## Kiểm thử (2026-12-03)

- `Cr119AppProcessTests` (3), `Cr119AppStorageTests` (2, PostgreSQL thật): đo tiến trình, ngưỡng database, trạng thái "chưa đo", đo dung lượng và các bảng lớn nhất, cách tự dọn, API. `ResourceMonitoringTests`, `ResourceApiTests` đạt nguyên trạng (46/46).
- Giao diện: monitor 25 (thêm 2), các bộ test khác, i18n:check, i18n-smoke 76, tsc, build đạt. Lint: 1 lỗi có sẵn trên `main`.
- Trình duyệt trên bản sao dữ liệu (10/10): 4 thẻ của ứng dụng, dung lượng tách mã / database, bảng lớn nhất kèm tự dọn, ghi chú phạm vi, tab Máy chủ không đổi, API, không có lỗi JavaScript hay máy chủ.

## Rủi ro / rollback

- Đo dung lượng thư mục cài đặt duyệt toàn bộ file mỗi 5 phút (vài chục MB – không đáng kể).
- Rollback: revert commit.
