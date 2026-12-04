# CR-129 – Tinh gọn nội dung và mật độ thông tin giao diện

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-04: yêu cầu "TINH CHỈNH UI/UX – LOẠI BỎ NỘI DUNG THỪA VÀ GIẢM MẬT ĐỘ THÔNG TIN", "Hãy thực hiện trực tiếp trên code hiện tại"). **Đã triển khai trên nhánh `feature/cr-129-ui-density`, chưa merge** |
| **Phạm vi** | Chỉ frontend: câu chữ và cách hiển thị. Không đổi nghiệp vụ, API, phân quyền, validation, database |

## Thành phần dùng chung

- `InfoTip` (mới, `components/ui.tsx`): biểu tượng (i); nội dung hiện khi rê chuột hoặc focus bằng bàn phím, có `aria-label` cho trình đọc màn hình. Không thêm thư viện.
- `PageHeader`: phần mô tả không còn là đoạn văn dưới tiêu đề, mà chuyển vào InfoTip cạnh tiêu đề. Áp dụng cho 7 trang: Tài khoản, Chuyển cấu hình, Chẩn đoán, Vận hành, Mô phỏng PLC, Chẩn đoán RCS, Lệnh vận chuyển.
- `Panel`: thêm thuộc tính `info` (InfoTip cạnh tiêu đề). Các phụ đề là lời giải thích được chuyển sang `info`; phụ đề là dữ liệu (số tín hiệu, nguồn file, số API, đơn vị) giữ nguyên.
- `EmptyState`: một dòng, biểu tượng nhỏ (trước đây là khối lớn với biểu tượng 52 px).

## Trang đã chỉnh

- **Đoạn giải thích → InfoTip:**
  - Tổng quan: tỷ lệ, chu kỳ.
  - Vận hành: kết nối, tạo yêu cầu, các bước của task, bảng trạm.
  - Kế hoạch RCS: giới thiệu, cấu hình chung, bảng quy trình, chế độ tạo lệnh bằng tay.
  - Cấu hình chạy thật: giới thiệu, callback.
  - Chuyến RCS: xuất log.
  - Chẩn đoán RCS: tổng quan, TCP và API, gửi, trường chung, xem trước, lịch sử, callback, tham số.
  - Chẩn đoán hệ thống: nội dung gói, log PLC.
  - Chuyển cấu hình: sao lưu, bảo trì, mô hình, xuất, nhập, xem trước, không xóa mô hình.
  - Kết nối PLC: kiểm tra kết nối, bật kết nối.
  - Giám sát IO.
  - Thêm PLC: cổng.
  - Bản đồ: nhập file, quy đổi tọa độ, thay bản đồ, chọn điểm để ẩn, danh sách điểm đã ẩn.
  - Tài nguyên máy chủ.
  - Mô phỏng PLC và AMR.
  - Lịch sử tự động.
  - Tổng quan yêu cầu.
- **Câu chữ rút gọn (VI và EN cùng lúc):** 36 chuỗi, gồm:
  - các thông báo che bí mật;
  - các ghi chú vận hành vẫn hiển thị (không gửi lại, bảo vệ ghi PLC, hủy / reset);
  - trạng thái trống;
  - các câu kiểu "Màn hình này…", "Vui lòng…", "Hãy…";
  - phiên hết hạn;
  - mô tả trang.
- **Không bỏ:** cảnh báo an toàn, thông số kỹ thuật, lịch sử / audit. Mọi nội dung giải thích vẫn xem được qua InfoTip.

## Kiểm thử

- tsc, i18n:check, toàn bộ 13 smoke script (504 PASS, 0 FAIL), vite build đạt. eslint = baseline (1 lỗi cũ ở ExecutionTimeline).
- Backend không đổi.

## Rủi ro / rollback

- Người dùng mới phải rê chuột vào (i) để xem giải thích. Trên màn hình cảm ứng, chạm vào (i) cũng mở được nội dung.
- Rollback: revert commit.
