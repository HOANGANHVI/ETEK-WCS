# CR-141 – Hỏi "Giữ hay Làm mới" khi khởi động có dữ liệu cũ

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-07: "Duyệt nhé") – đã làm, nhánh feature/cr-141-startup-reset |
| **Yêu cầu gốc** | Chủ dự án 2026-12-07: khi mở app hỏi có giữ các tác vụ đang chạy/đang giữ không; nếu không thì huỷ hết lệnh dở và xoá sạch tồn kho |
| **Quyết định đã có** | Mức tồn kho: **c (xoá sạch)**; thời điểm: **mỗi lần khởi động có dữ liệu cũ**; phạm vi: **cả thật và mô phỏng, xác nhận 2 lớp** |
| **Quy tắc được bảo vệ chạm tới** | "WCS sở hữu tồn kho và trạng thái vị trí" – chủ dự án chấp nhận ngoại lệ có kiểm soát cho thao tác Làm mới; PER_AGV, BP-04, CR-073/121 không đổi |

## 1. Hành vi đề xuất
- Khi Admin vào ứng dụng và hệ thống có dữ liệu cũ (lệnh chưa kết thúc, trạm/cổng/AMR đang bị giữ, giao dịch trạm chưa xong) thì hiện hộp thoại: **Giữ lại** hoặc **Làm mới**. Không có dữ liệu cũ thì không hỏi.
- **Giữ lại**: không đổi gì; hộp thoại không hiện lại cho đến lần khởi động sau.
- **Làm mới** (chỉ Admin; Operator chỉ thấy thông báo "chờ Admin quyết định"):
  1. Xem trước số lượng sẽ bị tác động (lệnh, chặng, giao dịch trạm, rack, vị trí).
  2. Xác nhận lớp 1: bấm "Làm mới"; lớp 2: gõ lại chữ xác nhận.
  3. Với lệnh/chặng đã gửi RCS: gọi huỷ sang RCS; kết quả từng lệnh được ghi (thành công / RCS báo đã kết thúc / lỗi). Lỗi RCS không chặn các bước sau nhưng được hiện rõ.
  4. Huỷ mọi lệnh và chặng chưa kết thúc, giải phóng giữ chỗ (rack, vị trí, AMR, trạm).
  5. Đóng giao dịch trạm đang mở; yêu cầu PLC đang chờ được bỏ (trạm phải đặt lại yêu cầu 0→1/2 như hiện nay).
  6. Xoá sạch tồn kho: mọi rack gỡ khỏi vị trí, mọi vị trí về trống. Danh mục (trạm, vị trí, quy trình, cấu hình, người dùng) giữ nguyên.
  7. Toàn bộ trong một giao dịch cơ sở dữ liệu cho phần WCS; ghi audit `STARTUP_RESET` kèm số lượng và kết quả RCS; lịch sử cũ giữ (không xoá lịch sử nhiệm vụ/audit).
- Không ghi gì ra PLC. Không đổi cấu hình, không bật Real Mode.

## 2. Việc cố ý KHÔNG làm
- Không xoá lịch sử nhiệm vụ, audit, nhật ký.
- Không tự chạy khi không có Admin bấm; không dùng `.env`.
- Không làm Làm mới âm thầm khi khởi động.

## 3. Tác động
| Hạng mục | Tác động |
|---|---|
| Database | Không migration (dùng trạng thái hiện có; "Giữ lại" không lưu gì). Có thể thêm một dòng cấu hình nếu cần nhớ lựa chọn trong phiên |
| API | Thêm mới, chỉ Admin: `GET /api/system/startup-state` (có dữ liệu cũ không + số lượng), `POST /api/system/startup-reset` (xác nhận 2 lớp). API hiện có không đổi |
| RCS | Gọi huỷ nhiệm vụ cho lệnh đã gửi; có thể thất bại từng phần, được ghi lại |
| PLC | Không ghi. Yêu cầu PLC đang chờ bị bỏ |
| Frontend | Hộp thoại ở khung ứng dụng, chỉ Admin; trang khác không đổi |
| Kiểm thử | Test: Giữ lại không đổi gì; Làm mới huỷ lệnh/giải phóng/xoá tồn kho; lệnh đã gửi RCS (thành công, RCS đã kết thúc, RCS lỗi); Operator bị từ chối; thiếu chữ xác nhận bị từ chối; chạy lại lần hai là vô hại; audit ghi đủ; hồi quy PER_AGV, CR-073/121, CR-108 |

## 4. Rủi ro và rollback
- **Mất tồn kho không hoàn tác**: lớp xác nhận thứ hai và bản xem trước số lượng; khuyến nghị sao lưu cơ sở dữ liệu trước khi dùng ở hệ thống thật.
- **WCS lệch rack thật** sau khi xoá: Admin phải kiểm kho và nhập lại/đối soát.
- **AMR vẫn chạy** nếu RCS huỷ thất bại: kết quả từng lệnh hiện rõ, Admin xử lý tay trên RCS.
- Rollback code: hoàn tác thay đổi; dữ liệu đã làm mới chỉ khôi phục từ sao lưu.

## 5. Điều cần chủ dự án duyệt
Duyệt CR-141 theo phạm vi trên. Sau khi duyệt mới code.

## 6. Kết quả thực hiện (2026-12-07)
- Backend: `StartupResetService` (Application/Startup), `StartupResetStore` (Infrastructure/Startup), endpoint `GET /api/system/startup` và `POST /api/system/startup/reset` (chỉ Admin; audit `STARTUP_RESET`). Chữ xác nhận lớp hai là `RESET`.
- Quy trình: huỷ từng lệnh mở bằng đường huỷ có sẵn (CR-124, force; báo RCS cho nhiệm vụ đã gửi; lỗi từng lệnh được ghi chú, không chặn lệnh khác) → đóng phần còn lại trong WCS (lệnh/chặng, giao dịch trạm, nhiệm vụ cũ, giữ chỗ) → xoá mọi rack, bỏ cờ đối soát của vị trí. Lịch sử, audit, cấu hình giữ nguyên.
- Frontend: `StartupResetDialog` (chỉ Admin, hỏi một lần mỗi phiên trình duyệt khi có dữ liệu cũ; "Giữ lại" không gọi gì).
- Không migration. Không ghi PLC trực tiếp (việc huỷ lệnh có thể khiến chu trình PLC có sẵn ghi 0/0 cho trạm như mọi lần huỷ).
- "Dữ liệu cũ" = còn lệnh/giao dịch/giữ chỗ/nhiệm vụ cũ chưa kết thúc; chỉ có tồn kho thì không hỏi.
- Hạn chế: chưa thử với RCS thật (test dùng bộ mô phỏng); lệnh có AMR đang ở trạm vẫn được đóng trong WCS nhưng Admin phải kiểm tra tay trên RCS (ghi trong ghi chú kết quả).
