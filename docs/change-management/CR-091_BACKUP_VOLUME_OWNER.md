# CR-091 – Tự cấp quyền thư mục sao lưu khi triển khai

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-01). **Đã triển khai, đã merge vào `main`** (02e1bd9, merge 8a7fbaa) 2026-12-01 |
| **Yêu cầu** | Máy deploy vẫn báo "Thư mục sao lưu chưa sẵn sàng" sau CR-089 |
| **Nguyên nhân** | Volume `etek_wcs_config_backups` đã có từ trước vẫn thuộc `root`; sửa Dockerfile (CR-089) chỉ được kiểm tra trên volume mới |

## Thay đổi

- Dịch vụ một lần `volume-init` (image backend, chạy bằng `root`, không có mạng): `chown -R app:app /config-backups`. Backend chỉ khởi động sau khi nó kết thúc thành công.
- Chỉ đổi chủ sở hữu; không xóa, không sửa nội dung tệp.
- Smoke test dựng lại volume thuộc `root`, khởi động lại và kiểm tra ghi được, tệp cũ còn nguyên.

## Ảnh hưởng

Không đổi mã ứng dụng, database, API, RCS, PLC. Rollback: triển khai lại bản trước. Rủi ro: nếu `volume-init` lỗi thì backend không khởi động; xem `docker compose logs volume-init`.

## Kiểm thử

Ngày 2026-12-01: smoke test trên CI (nhánh, máy Linux) đạt, gồm trường hợp volume thuộc `root` được sửa và giữ nguyên tệp. Chưa chạy trên máy deploy Windows.
