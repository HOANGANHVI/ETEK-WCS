# CR-091 – Tự cấp quyền thư mục sao lưu khi triển khai

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-01). Đã triển khai trên nhánh `feature/cr-091-backup-volume`, **chưa commit / merge** |
| **Yêu cầu** | Máy deploy vẫn báo "Thư mục sao lưu chưa sẵn sàng" sau CR-089 |
| **Nguyên nhân** | Volume `etek_wcs_config_backups` đã có từ trước vẫn thuộc `root`; sửa Dockerfile (CR-089) chỉ được kiểm tra trên volume mới |

## Thay đổi

- Dịch vụ một lần `volume-init` (image backend, chạy bằng `root`, không có mạng): `chown -R app:app /config-backups`. Backend chỉ khởi động sau khi nó kết thúc thành công.
- Chỉ đổi chủ sở hữu; không xóa, không sửa nội dung tệp.
- Smoke test dựng lại volume thuộc `root`, khởi động lại và kiểm tra ghi được, tệp cũ còn nguyên.

## Ảnh hưởng

Không đổi mã ứng dụng, database, API, RCS, PLC. Rollback: triển khai lại bản trước. Rủi ro: nếu `volume-init` lỗi thì backend không khởi động; xem `docker compose logs volume-init`.

## Kiểm thử

Cú pháp smoke test đã kiểm tra. **Chưa chạy**: máy phát triển không có Docker; smoke test chạy trên CI khi nhánh được đẩy lên.
