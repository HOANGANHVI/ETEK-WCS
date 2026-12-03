# CR-125 – Bỏ khai báo ghi PLC trong `.env`

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "Đề nghị đổi code bằng xóa việc giới hạn này đi đi, tôi đã cấu hình duyệt ghi rồi, việc thêm cấu hình trong .env quá rắc rối"; "CR-125 Duyệt làm"). **Đã triển khai trên nhánh `feature/cr-125-no-env-write-declaration`, chưa merge** |
| **Thay thế một phần** | CR-044 / CR-045 (danh sách điểm được ghi `PLC_WRITE_ALLOWLIST`), CR-086 (`PLC_WRITE_RELEASED_REGISTERS`, thanh ghi dành riêng) |

## Vấn đề

- Máy triển khai 2026-12-03: nhiều IO bị chặn ghi (`WRITE_NOT_DECLARED` tại D1/A1) dù Admin đã duyệt ghi, vì `PLC_WRITE_ALLOWLIST` thiếu các điểm của PLC-01/PLC-02. Mỗi trạm mới phải thêm mục vào `.env` và chạy lại deploy.

## Thay đổi

- Một lần ghi PLC thật cần: hai khóa ghi bật (chế độ RealReadWrite + cho phép kết nối thật), IO chiều WCS → PLC có địa chỉ, và **Duyệt ghi** của Admin trên giao diện. Không còn khai báo trong `.env`.
- Quy tắc cố định trong code (`PlcWriteGuard.Check`, mã `WRITE_INPUT_REGISTER`): không bao giờ ghi vào thanh ghi (kể cả một phần chuỗi) đang được dùng bởi một điểm PLC → WCS **cùng PLC** (D15xx), tính từ cấu hình IO đang chạy.
- Dòng cũ `PLC_WRITE_ALLOWLIST`, `PLC_WRITE_RELEASED_REGISTERS` trong `.env` được bỏ qua, không gây lỗi. Đã bỏ khỏi `docker-compose.yml`, `.env.example`, `plc-write-config.ps1`, `deploy.ps1`, `deployment/README.md`; CLAUDE.md 7.9 cập nhật.
- Khi khởi động ở chế độ thật, nhật ký PLC báo `WRITE_INPUT_REGISTER_CHECK` nếu có điểm WCS → PLC nằm trên thanh ghi đầu vào.
- Giữ nguyên: audit trước mỗi lần ghi, chế độ chỉ đọc, tín hiệu chưa xác nhận bị từ chối, Simulator không bị ảnh hưởng. Không migration, không đổi API (trường `plcWriteDeclarations` / `plcReservedAddresses` của trang cấu hình vẫn có, giá trị 0 / rỗng).

## Kiểm thử

- Viết lại theo quy tắc mới: `Cr044PlcWriteGuardTests`, `Cr045DeployAllowListTests`, `Cr048DefaultAddressTests.A_default_address_permits_no_write`, `Cr081RuntimeSettingsTests`, `PlcWriteApprovalTests`, `Cr046IoMapCatalogTests`.
- Bộ lọc PLC / Cr04x / Cr08x / RuntimeSettings: 508/511 đạt; 2 lỗi thuộc baseline (Cr040), 1 lỗi chập chờn `PlcWorkerTests` (chạy lại 3 lần đều đạt).
- `tests/deployment/Test-PlcWriteConfig.ps1`: 15/15. Frontend: i18n:check, tsc, smoke (i18n, plc-write, reasons, mode, plc-monitor) đạt; eslint = baseline.

## Rủi ro / rollback

- Từ nay quyền ghi chỉ phụ thuộc Duyệt ghi của Admin: Admin cần chỉ duyệt các IO thật sự cần ghi.
- Rollback: revert commit; khi đó phải khai báo lại `PLC_WRITE_ALLOWLIST` trong `.env`.
