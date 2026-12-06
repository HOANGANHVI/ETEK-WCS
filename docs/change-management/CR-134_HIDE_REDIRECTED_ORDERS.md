# CR-134 – Ẩn lệnh "Đã chuyển tuyến" khỏi danh sách

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-06: "yêu cầu chuyển tuyến nên ẩn đi khỏi danh sách… bản chất chuyển tuyến là đã được phục vụ rồi") |
| **Bổ sung** | CR-133 (trạng thái Redirected) |

## Thay đổi (chỉ frontend)

- Lệnh ở trạng thái `Redirected` không còn hiện trong: danh sách Nhiệm vụ (lệnh vận chuyển), trang Lệnh vận chuyển, ô tổng hợp trạng thái và bảng tổng quan yêu cầu.
- Vẫn xem được: chọn trạng thái "Đã chuyển tuyến" trong bộ lọc trạng thái, hoặc mở bằng đường dẫn của lệnh.
- Bỏ ô tổng hợp "Đã chuyển tuyến" đã thêm ở CR-133 (để tránh thêm thông tin).
- Không đổi API, không migration, không đổi dữ liệu.

## Kiểm thử

- `scripts/ops-smoke.ts` CR-134. tsc, i18n:check, 13 smoke, vite build đạt; eslint = baseline.

## Rủi ro / rollback

- Lệnh đã chuyển tuyến chỉ còn thấy khi lọc; lịch sử sự kiện và log vẫn đủ. Rollback: revert commit.
