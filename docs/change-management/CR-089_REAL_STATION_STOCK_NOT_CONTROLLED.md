# CR-089 – Chế độ Real: chỉ quản lý tồn kho ở vị trí không có PLC

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-01: "đúng, theo đề xuất"). **Đã triển khai, đã merge vào `main`** (3c182a7, merge 313ff11), áp dụng trên máy phát triển 2026-12-01 |
| **Yêu cầu** | Chủ dự án, 2026-12-01: mô phỏng thì quản lý rack tại trạm; chạy thật chỉ kiểm soát tồn kho ở buffer, trạm gọi thì ra lấy, không quan tâm có rack hay không |
| **Nền** | `main` `259869d` |

## 1. Quy tắc (chế độ vận hành Real, quy trình Giai đoạn 2)

| Tình huống | WCS làm |
|---|---|
| Trạm PLC gọi ra lấy | Chạy, không kiểm tra tồn kho tại trạm. Chưa có bản ghi rack thì tạo một bản ghi khi lập chặng (lịch sử ghi lý do CR-089) |
| Trạm PLC yêu cầu nhận | Chỉ dựa vào yêu cầu; không xét rack đang ghi tại trạm. Vẫn chỉ một lệnh đang chạy cho mỗi chỗ |
| Trạm PLC làm nguồn cho lệnh của trạm khác | **Không chọn**: trạm chỉ đưa rack đi qua yêu cầu của chính nó; lệnh cấp lấy từ vị trí không có PLC |
| Buffer, QC thủ công (không có PLC) | Quản lý như cũ: nguồn phải có rack đúng loại, đích phải còn chỗ |
| Bản ghi tồn kho đang có tại trạm | Giữ nguyên, bỏ qua |

Chế độ Simulator, task Giai đoạn 1 và trao đổi rack (PH2-05 / 06): **không đổi**.

## 2. Quyết định liên quan

Trả lời đề xuất 1–5: theo chế độ vận hành Real (kể cả PLC mô phỏng); `M5`, `M6`, `F5` quản lý như buffer; trạm đích không kiểm tra rack; chỉ Giai đoạn 2; giữ bản ghi cũ.

**Thay đổi một quy tắc được bảo vệ:** D-4 (CLAUDE.md 7.8 / ADR-0011) yêu cầu xác nhận có rack tại trạm. Ở chế độ Real, chủ dự án bỏ yêu cầu kiểm tra tồn kho tại trạm. Hệ quả chủ dự án chấp nhận: trạm gọi nhầm khi không có rack thì AMR vẫn chạy tới.

## 3. Kèm theo: sửa lỗi triển khai

Nhập cấu hình trên máy deploy báo "Thư mục sao lưu chưa sẵn sàng": Dockerfile không cấp quyền thư mục `/config-backups` cho người dùng ứng dụng. Đã sửa và thêm kiểm tra vào smoke test. Máy đã cài: Docker không tự đổi quyền một thư mục đã có dữ liệu; nếu volume còn trống thì lần deploy sau nhận quyền mới, nếu không dùng lệnh `chown` trong hướng dẫn.

## 4. Ảnh hưởng

| Hạng mục | Nội dung |
|---|---|
| Mã | `RouteConditionEvaluator`, `RouteEngine`, `PlcSignalHandshake`, `ModelContext`; Dockerfile backend, smoke test |
| Database, API, RCS, PLC | Không đổi, không migration |
| Hệ quả khác | Hai quy trình đang bật cùng một trạm và cùng loại yêu cầu: WCS không còn chọn theo rack ghi tại trạm, tín hiệu bị từ chối `PROCESS_AMBIGUOUS` |
| Tồn kho tại trạm | Có thể tích lũy bản ghi cũ ở trạm trong chế độ Real; khi quay lại Simulator nên dọn |
| Rollback | Triển khai lại bản trước |

## 5. Kiểm thử

Ngày 2026-12-01, PLC và RCS giả lập: toàn bộ test backend 1542 / 1551 đạt; 9 lỗi đều đã có sẵn trên `main`, không có lỗi mới. Các trường hợp CR-089 nằm trong `Cr086RealPlcCycleTests`. Kiểm tra thư mục sao lưu chạy trong smoke test trên CI. Chưa chạy với thiết bị thật.
