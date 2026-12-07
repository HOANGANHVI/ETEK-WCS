# CR-143 – Bỏ quy định "mỗi AGV một yêu cầu": RCS quản lý xe, WCS chỉ gửi lệnh

| | |
|---|---|
| **Trạng thái** | `APPROVED` và đã triển khai (2026-12-07): công tắc chế độ trên giao diện, MaxInFlightTasks đề xuất 0. Giữ guard "không còn việc dở của chế độ cũ"; mã Legacy không xoá; máy hiện có giữ Legacy tới khi Admin chuyển |
| **Ngày** | 2026-12-07 |
| **Yêu cầu gốc** | "Bỏ quy định quản lý mỗi AGV một yêu cầu đi, việc đó do RCS quản lý, WCS chỉ cần có lệnh là gửi lên cho RCS thôi, cũng không quan tâm có AGV nào để xử lý hay không." |
| **Loại** | Thay đổi **quy tắc được bảo vệ** (PER_AGV, CLAUDE.md §2) → cần chủ dự án duyệt rõ |

## 1. Hiện trạng (đã kiểm tra trong mã và bản chẩn đoán 2026-12-07)
- CR-028 đã có chế độ `Rcs:Dispatch:Mode = RcsManaged`: WCS không chọn AMR, không áp PER_AGV, không dispatch hold, không cần AGV1/AGV2; chặng gửi RCS không kèm mã robot ([RouteEngine.cs:761](../../src/backend/WCS.Application/Routing/RouteEngine.cs#L761)). CR-092 làm tương tự cho quy trình gắn cố định AMR.
- Máy vận hành đang chạy `Legacy` (`Rcs:Dispatch:Mode: Legacy` trong `Configuration/config.json` của gói chẩn đoán V2). Ở Legacy, WCS chọn AGV theo vai trò và xếp hàng khi "AGV busy (PER_AGV)": đây là lý do mọi chặng ngày 07/12 đứng ở `LEG_QUEUED` và không có bản tin gửi RCS.
- Đổi chế độ hiện **chỉ bằng cấu hình + khởi động lại** (CR-028 §9), không có công tắc trên giao diện. Điều này trái ràng buộc của chủ dự án: không đưa việc sửa `.env`, quyền Admin là đủ.
- Khi khởi động, WCS **từ chối chạy** nếu chế độ cũ còn việc dở (`DISPATCH_MODE_CHANGE_REFUSED`). Đơn `84cd66ed` đang kẹt `ReconciliationRequired` với AGV1 (xem CR-144) sẽ chặn việc đổi chế độ.

## 2. Phạm vi đề xuất
1. Quy tắc PER_AGV **không còn áp dụng**; việc xếp hàng và chọn xe do RCS. WCS gửi mỗi chặng thành một task RCS độc lập, không phụ thuộc có AGV hay có AMR rảnh (số AMR từ `queryAgvStatus` chỉ để hiển thị).
2. Đưa chế độ phân phối thành **cài đặt Admin trên giao diện** (nhóm Runtime Settings, CR-081), có audit, thay cho sửa cấu hình rồi khởi động lại; giữ nguyên guard "không đổi khi chế độ cũ còn việc dở" (áp dụng ngay khi bấm đổi, không cần khởi động lại nếu thực hiện được an toàn; nếu không thì nêu rõ).
3. Mặc định chuyển sang `RcsManaged` cho cài đặt mới. Máy đang chạy giữ `Legacy` đến khi Admin đổi.
4. Giữ nguyên: kiểm tra PORT (một giao dịch trạm hoạt động mỗi cổng PLC), PLC handshake, ghép cặp, tồn kho do WCS sở hữu, CR-073/121, BP-04.
5. Giữ `MaxInFlightTasks` (0 = WCS không giới hạn) làm tuỳ chọn.

## 3. Không làm
- Không xoá mã Legacy, bảng `agvs` hay chỉ mục duy nhất PER_AGV (vẫn bảo vệ dữ liệu cũ và máy còn ở Legacy).
- Không đổi hợp đồng gọi RCS, không ghi PLC.

## 4. Tác động
| Hạng mục | Tác động |
|---|---|
| Quy tắc bảo vệ | Sửa CLAUDE.md §2 (PER_AGV), đặc tả, Impact Matrix, Traceability |
| Database | Không migration nếu lưu cài đặt bằng `runtime_settings` hiện có |
| API/UI | Thêm cài đặt chế độ phân phối (Admin); trang AGV hiện cảnh báo đúng chế độ |
| RCS | WCS có thể gửi nhiều task cùng lúc cho cả đội xe; RCS phải nhận và xếp hàng (câu hỏi của nhà cung cấp, CR-028 vendor question 4) |
| Rủi ro | RCS từ chối/quá tải khi nhận nhiều task; hai chặng cùng tranh một rack hoặc một cổng (đã có kiểm tra PORT và khoá rack); mất khả năng WCS tự giữ thứ tự theo xe |
| Rollback | Đặt lại `Legacy` (guard bảo vệ khi còn việc dở) |
| Test | Hồi quy Cr028/Cr092/Cr073; thêm test đổi chế độ bằng cài đặt Admin và guard |

## 5. Cần chủ dự án quyết định
1. Xác nhận bỏ PER_AGV hoàn toàn cho mọi quy trình Phase 2 (kể cả các quy trình trao đổi rack CR-073: hai chặng chạy song song, một chiều sai thì chiều kia đã được xử lý theo CR-121).
2. Làm công tắc trên giao diện (đề xuất) hay chỉ hướng dẫn đổi cấu hình rồi khởi động lại.
3. Máy vận hành đổi sang `RcsManaged` ngay sau khi CR-144 gỡ được đơn kẹt, hay chờ.
4. Có đặt giới hạn `MaxInFlightTasks` ban đầu không (đề xuất 0).
