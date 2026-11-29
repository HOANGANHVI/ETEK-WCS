# CR-076 – Thư mục sao lưu mặc định cho xuất / nhập cấu hình

| | |
|---|---|
| **Trạng thái** | `APPROVED, IMPLEMENTED – nhánh feature/cr-076-default-backup-folder, CHƯA MERGE` |
| **Nguồn phê duyệt** | Chủ dự án, 2026-11-29 ("đồng ý" với đề xuất thư mục mặc định) |
| **Migration** | Không |

Thay quyết định OQ-3 của CR-026 (không có mặc định, phải cấu hình từng máy). Lỗi gặp phải: nhập cấu hình báo "Thư mục sao lưu chưa sẵn sàng" trên máy chạy trực tiếp.

1. Chạy **ngoài container** mà không khai báo `ConfigTransfer:BackupPath`: dùng `<LocalApplicationData>/ETEK-WCS/config-backups` của tài khoản chạy WCS (Windows: `C:\Users\<tài khoản>\AppData\Local\ETEK-WCS\config-backups`); hệ thống tự tạo.
2. Trong **container**: không có mặc định (file trong container mất khi tạo lại); `docker-compose.yml` đã khai báo volume như trước.
3. Đường dẫn đã khai báo luôn được giữ; các kiểm tra cũ (đường dẫn tuyệt đối, không nằm trong Temp, ghi được, đủ dung lượng) giữ nguyên.
4. `ConfigTransfer:UseDefaultBackupFolder=false`: hành vi như trước.
5. Trang Xuất / nhập cấu hình hiển thị thư mục đang dùng (chỉ Admin).

Lưu ý vận hành: đổi tài khoản chạy WCS thì thư mục mặc định đổi theo; nên đưa thư mục vào kế hoạch sao lưu, hoặc khai báo đường dẫn cố định. Rollback: quay lại bản trước và khai báo `BackupPath`.
