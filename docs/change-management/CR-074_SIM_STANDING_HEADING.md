# CR-074 – AMR mô phỏng đứng sai góc

| | |
|---|---|
| **Trạng thái** | `IMPLEMENTED – nhánh feature/cr-074-amr-standing-heading, CHƯA MERGE` |
| **Nguồn** | Chủ dự án, 2026-11-29: AMR1 đứng chéo, tải lại trang thì đúng góc |
| **Migration** | Không |

Nguyên nhân (`SimMover`): thân AMR chỉ xoay khi còn quãng đường để vẽ. Khi hình vẽ tới cuối đường đúng lúc đang xoay dở (trình duyệt bỏ khung hình do ẩn tab / thu nhỏ, hoặc dừng ngay sau góc cua), góc đứng lại ở giá trị dở dang đến khi tải lại trang.

Sửa: `bodyAngle` – đang chạy thì theo đường; đã đứng thì xoay về hướng mô phỏng báo. Chỉ frontend, chỉ hình vẽ mô phỏng; dữ liệu, điều phối và AMR thật không đổi.

Kiểm thử: `fleet:test` (hai kiểm tra mới), build, trình duyệt trên bản sao dữ liệu (không thấy vị trí đứng nào sai góc; lỗi gốc không tái hiện được trong trình duyệt tự động). Rollback: quay lại bản trước.
