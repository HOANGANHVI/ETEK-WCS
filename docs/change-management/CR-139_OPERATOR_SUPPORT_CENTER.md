# CR-139 – Trung tâm hỗ trợ vận hành (chẩn đoán tự động + chọn lỗi + đề xuất xử lý)

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-07: quyền xem Admin + Operator; chỉ audit, không bảng lịch sử; danh mục tĩnh; mở nội dung trong ứng dụng; giữ `feature/user-guide` chưa merge) |
| **Yêu cầu gốc** | "Xây giao diện hỗ trợ vận hành: OP vào chọn lỗi hoặc nhấn nút chẩn đoán tự động; hệ thống dựa vào chẩn đoán tự động hoặc lỗi OP chọn để hiển thị đề xuất sửa lỗi / trang hướng dẫn tương ứng." |
| **Loại** | Chức năng mới, **chỉ đọc**, thêm vào (không đổi hành vi hiện có) |
| **Quy tắc được bảo vệ** | Không đụng: PER_AGV, BP-04, WCS sở hữu tồn kho, CR-073/121, FIFO tắt (CR-138), HeartBit (CR-136/137) |

## 1. Phạm vi đề xuất

**A. Chẩn đoán tự động** (nút "Chẩn đoán ngay"): chỉ ĐỌC trạng thái đã có, không gửi lệnh RCS/PLC/AGV, không ghi PLC, không sửa dữ liệu. Mỗi kiểm tra cho ra: mức (Bình thường / Cảnh báo / Lỗi), đối tượng (PLC-02, AGV…), bằng chứng (giá trị đọc được), mã vấn đề ổn định.

Các kiểm tra ban đầu (đều dựa trên nguồn đã có):
1. Cơ sở dữ liệu và bộ lập lịch (từ `/system/health`).
2. Kết nối RCS: chế độ thực thi, RCS có cho phép gửi không (`RCS_NOT_CONNECTED`).
3. Từng PLC: Connected / Disconnected, mã lỗi chẩn đoán gần nhất (`PLC_*`), PLC không bật, thiếu cấu hình.
4. HeartBit: bật nhưng không ghi được (nếu có số liệu sẵn).
5. AGV/AMR: mất kết nối, báo lỗi, pin thấp, đứng lâu.
6. Yêu cầu / nhiệm vụ: yêu cầu kẹt quá ngưỡng, nhiệm vụ Failed / cần đối soát.
7. Tồn kho: chênh lệch cần đối soát (từ đối soát hiện có).
8. Lỗi gần nhất trong nhật ký hệ thống (Error/Critical trong 15 phút).

**B. OP tự chọn lỗi**: danh mục triệu chứng nhóm theo: RCS, PLC, AMR/bản đồ, Nhiệm vụ & yêu cầu, Tồn kho, Đăng nhập & giao diện, Khác. OP chọn một mục là xem ngay đề xuất; không cần quyền Admin.

**C. Đề xuất xử lý** cho mỗi mã vấn đề: ý nghĩa, nguyên nhân có thể, các bước kiểm tra, cách xử lý, khi nào gọi kỹ thuật, **việc OP KHÔNG được tự làm**, liên kết mục tương ứng trong hướng dẫn sử dụng. Nội dung lấy từ chương 4 của bộ hướng dẫn (đã soạn), đưa vào ứng dụng dưới dạng danh mục tĩnh (JSON) để đọc được ngay cả khi mất mạng ra ngoài.

**D. Kết hợp A+B**: kết quả chẩn đoán tự động dẫn thẳng tới đề xuất tương ứng; OP chọn lỗi thì hệ thống chạy thêm kiểm tra liên quan đến lỗi đó và hiện bằng chứng cạnh đề xuất.

## 2. Ngoài phạm vi (cố ý không làm)
- Không có nút "tự sửa" (khởi động lại PLC, gửi lại lệnh, hủy yêu cầu…): chỉ hướng dẫn và dẫn tới màn hình hiện có, nơi các thao tác đó vẫn do quyền hiện hành kiểm soát.
- Không đổi cấu hình, không ghi PLC, không gọi RCS, không bật Real Mode.
- Không đoán nguyên nhân thay người: mỗi kết luận phải kèm bằng chứng; nếu không đủ dữ liệu thì ghi "chưa xác định".

## 3. Tác động

| Hạng mục | Tác động |
|---|---|
| Database | **Không migration.** (Tuỳ chọn, nếu duyệt: bảng lưu lịch sử chẩn đoán – mặc định KHÔNG làm; chỉ ghi audit `SUPPORT_DIAGNOSE` mỗi lần bấm) |
| API | Thêm mới, chỉ đọc: `GET /api/support/catalog` (danh mục lỗi + đề xuất), `POST /api/support/diagnose` (chạy kiểm tra; không đổi dữ liệu nên có thể dùng GET nếu muốn). Quyền: Admin + Operator. API hiện có không đổi |
| RCS / PLC | Không có thêm lưu lượng. Chỉ đọc trạng thái đã được các worker cập nhật sẵn |
| Backend | Module mới `Support` (bộ kiểm tra, mỗi kiểm tra một lớp nhỏ, đăng ký DI), 1 file endpoint. Không sửa mã nghiệp vụ |
| Frontend | Trang mới `/support`, mục menu "Hỗ trợ vận hành" cho mọi vai trò; danh mục tĩnh vi; không sửa trang khác ngoài menu và route |
| Cấu hình | Tuỳ chọn `Support:Enabled` (mặc định bật), ngưỡng "kẹt" lấy từ cấu hình đã có, không hard-code |
| Tài liệu | Cập nhật chương 4/6 của hướng dẫn nếu danh mục đổi; CHANGELOG, Impact Matrix, Traceability |
| Kiểm thử | Test từng bộ kiểm tra với dữ liệu giả (PLC offline, RCS không kết nối, yêu cầu kẹt…); test quyền Operator; test "chẩn đoán không tạo thay đổi nào ngoài audit"; hồi quy trang Tổng quan/Giám sát |

## 4. Rủi ro và rollback
- Chẩn đoán sai gây hiểu nhầm → mỗi kết luận phải có bằng chứng, nhãn "đề xuất", không tự thực thi.
- Truy vấn chẩn đoán nặng → mỗi lần chạy giới hạn thời gian, dùng dữ liệu cache của worker, giới hạn tần suất bấm.
- Lộ thông tin nội bộ ra Operator (IP, đường dẫn) → bằng chứng đã che IP/credential trước khi trả về.
- Rollback: đặt `Support:Enabled=false` hoặc bỏ menu; không có dữ liệu cần hoàn tác.

## 5. Điều cần chủ dự án quyết định (mặc định đề xuất in đậm)
1. Quyền xem: **Admin + Operator** / chỉ Admin.
2. Lưu lịch sử chẩn đoán: **không (chỉ audit)** / có bảng lịch sử (cần migration).
3. Danh mục đề xuất: **tĩnh trong ứng dụng, soạn từ chương 4** / Admin chỉnh sửa được trên giao diện (sau này).
4. Liên kết tài liệu: **mở nội dung ngay trong ứng dụng** / mở file PDF hướng dẫn (cần merge nhánh `feature/user-guide` và phục vụ file tĩnh).
5. Nhánh `feature/user-guide`: **giữ chưa merge** đến khi tính năng xong rồi merge cùng / merge trước.

## 6. Bổ sung (2026-12-07, theo yêu cầu của chủ dự án sau khi dùng thử)
Mỗi đề xuất kèm ảnh chụp màn hình thật (đã che thông tin nhạy cảm) của màn hình cần xem, có chú thích giải thích các số (1)(2)(3). 17 ảnh lấy từ bộ hướng dẫn, đặt tại `public/support-images/`; chỉ giao diện, không đổi API, dữ liệu hay hành vi.
