# CR-145 – Hiển thị yêu cầu của trạm (PICK / DROP) và loại rack theo vai trò CNC / QC

| | |
|---|---|
| **Trạng thái** | `APPROVED` và `IMPLEMENTED` 2026-12-08 (chủ dự án duyệt: Q-1 chỉ chữ DROP; Q-2 hiển thị trên bản đồ; Q-3 trạm chưa khai báo chỉ hiện PICK/DROP). Xem mục 9 |
| **Ngày** | 2026-12-08 |
| **Loại** | **Chỉ hiển thị.** Không đổi tồn kho, không đổi việc tạo task. Bản trước (đổi trạng thái rack trong sổ khi trạm gọi Pick) **bị thay thế hoàn toàn** và không còn trong phạm vi |

## 1. Yêu cầu (chủ dự án, 2026-12-08)
- Trạm nào yêu cầu **Pick** (tín hiệu 1) thì hiển thị **PICK**; trạm nào yêu cầu **Drop** (tín hiệu 2) thì hiển thị **DROP**.
- Khi Pick, hiển thị loại rack: trạm **CNC** → rack **đầy**; trạm **QC** → rack **trống**.
- Hiển thị đồng nhất với phần mô phỏng hiện tại (hiệu ứng chờ, hiệu ứng nâng/hạ rack), vì chủ dự án thấy đẹp.
- Thêm **trang khai báo** để Admin quy định trạm nào là CNC, trạm nào là QC.
- **Tuyệt đối không ảnh hưởng việc gọi task hiện tại.**

## 2. Kiểm tra đối chiếu quy trình (2026-12-08)
Theo dữ liệu chạy thật (gói chẩn đoán 2026-12-08) và `reference-processes.json`: A1–A4 và X1–X4 Pick = rack đầy; B1, B2, D1, D2 Pick = rack trống; E1, E2, G1, G2 Pick = rack trống (dữ liệu thật). Mã nguồn mặc định còn tên Y1/Y2, Z1/Z2 và PH2-15 (E1 Full) khác dữ liệu thật; không sửa trong CR này. Loại rack thật của một lần Pick do quy trình quyết định, vì vậy phần hiển thị theo vai trò là **nhãn khai báo để nhìn**, không phải nguồn sự thật cho việc tạo task.

## 3. Hiện trạng (đã đọc mã)
- Màn **Bảng trạm** ([StationBoard.tsx](../../src/frontend/wcs-web/src/pages/ops/StationBoard.tsx), CR-127) đã có một ô cho mỗi trạm PLC, đọc `request` (tín hiệu 1/2), `phase`, `stage`.
- Mô phỏng AMR dùng `RackIcon` và hiệu ứng `sim-lift`, `sim-lower` ([SimLayer.tsx](../../src/frontend/wcs-web/src/components/SimLayer.tsx), [amrmap.css](../../src/frontend/wcs-web/src/styles/amrmap.css)).
- `StationRole` (`CncStation`, `AutoQcStation`, …) đã có trên vị trí và API lưu vị trí đã nhận `stationRole`; **giao diện chưa có chỗ chọn**. Trong mã tạo task, chỉ `ManualQcStation` được đọc ([ModelIsolation.cs:81](../../src/backend/WCS.Application/Routing/ModelIsolation.cs#L81), [ProcessValidator.cs:156](../../src/backend/WCS.Application/Routing/ProcessValidator.cs#L156)); `CncStation` và `AutoQcStation` không được đọc ở đâu trong luồng tạo task.

## 4. Phạm vi và hành vi đề xuất
1. **Bảng trạm**: mỗi ô trạm thêm nhãn **PICK · Đầy/Trống** hoặc **DROP** khi `request` = 1 hoặc 2; ẩn khi 0 hoặc trạm không có yêu cầu. Hiệu ứng: nhấp nháy/chờ khi yêu cầu chưa được phục vụ; hiệu ứng nâng rack (`sim-lift`) khi bước Pick đang chạy, hạ rack (`sim-lower`) khi Drop, dùng lại CSS và `RackIcon` có sẵn.
2. **Loại rack khi Pick** = theo vai trò khai báo: CNC → đầy, QC → trống. Trạm chưa khai báo vai trò chỉ hiện **PICK** (không hiện loại rack). Với **DROP** chỉ hiện chữ **DROP** (không suy loại rack; xem câu hỏi mở).
3. **Trang khai báo vai trò** (Admin): danh sách trạm PLC, mỗi trạm chọn *CNC* / *QC* / *Chưa khai báo*; lưu qua API vị trí có sẵn. Trang **không** cho đổi hoặc xoá vai trò `ManualQcStation` (M5/M6) và không sửa trường nào khác của vị trí. Ghi nhật ký kiểm toán. Không hard-code mã trạm.
4. Chỉ **đọc** dữ liệu để vẽ. Không ghi tồn kho, không tạo/huỷ task, không ghi PLC, không gọi RCS.
5. Cờ cấu hình `Ops:StationRequestBadge:Enabled` (mặc định **tắt** cho tới khi Admin bật trên giao diện); tắt thì Bảng trạm như hiện tại.

## 5. Không đổi (bảo đảm)
Điều kiện tạo task, thứ tự xử lý, quy trình PH2-01…15, đổi rack trực tiếp CR-073/121, BP-04, CR-079 (yêu cầu nhận chỉ ghi nhận), CR-089 (tồn kho trạm PLC không kiểm soát ở Real), tín hiệu PLC, giao thức RCS, tồn kho và sức chứa. **Không** ghi đè trạng thái rack, **không** tạo bản ghi rack.

## 6. Tác động
| Hạng mục | Tác động |
|---|---|
| Quy tắc được bảo vệ | Không đổi. WCS sở hữu tồn kho |
| Database | **Không migration**: dùng cột `StationRole` có sẵn |
| Backend | Bảng trạm trả thêm `stationRole` (đọc); cờ cấu hình; điểm lưu vai trò dùng API vị trí có sẵn hoặc một điểm hẹp chỉ đổi vai trò (xem rủi ro) |
| UI | Nhãn và hiệu ứng ở Bảng trạm; mục khai báo vai trò cho Admin; chuỗi i18n vi/en |
| PLC / RCS | Không đổi |
| Kiểm thử | Nhãn PICK/DROP đúng với `request` 1/2/0; CNC Pick → Đầy, QC Pick → Trống; trạm chưa khai báo → chỉ PICK; không cho sửa vai trò ManualQc; **so sánh trước/sau: kết quả tạo task và tồn kho không đổi khi gán/xoá vai trò**; hồi quy Cr036/Cr089/Cr073/121, PlcSignalHandshake |

## 7. Báo cáo trước khi viết mã (CLAUDE.md mục 5) – chờ duyệt
- **Phạm vi**: như mục 4.
- **File dự kiến đổi**: DTO và endpoint Bảng trạm (thêm `stationRole`), [StationBoard.tsx](../../src/frontend/wcs-web/src/pages/ops/StationBoard.tsx), CSS dùng lại, thêm mục khai báo vai trò trong trang cấu hình vị trí, [i18n](../../src/frontend/wcs-web/src/i18n/messages), cờ cấu hình, test.
- **Database**: không migration.
- **API/tích hợp**: thêm trường chỉ đọc vào phản hồi Bảng trạm (tương thích ngược); PLC/RCS không đổi.
- **Test hồi quy**: Cr036, Cr089, Cr073/121, Cr039/040/010, PlcSignalHandshake, test mới ở mục 6.
- **Rủi ro**: (1) Lưu vai trò qua `SaveLocation` có thể cập nhật `LastInventoryChangeAt` của vị trí; sẽ kiểm và, nếu ảnh hưởng, dùng điểm lưu hẹp chỉ đổi vai trò. (2) Nhãn theo vai trò khai báo có thể lệch với loại rack thật của quy trình nếu Admin sửa quy trình; nhãn chỉ để nhìn.
- **Rollback**: tắt cờ; vai trò khai báo không ảnh hưởng luồng khác nên có thể để nguyên.

## 8. Câu hỏi mở cho chủ dự án
- Q-1: DROP có hiện loại rack không (CNC nhận rack trống, QC nhận rack đầy), hay chỉ chữ DROP? Đề xuất: chỉ chữ DROP.
- Q-2: Hiển thị thêm trên **bản đồ AMR** hay chỉ ở Bảng trạm? Đề xuất: Bảng trạm trước.
- Q-3: Trạm chưa khai báo vai trò: chỉ hiện PICK/DROP không kèm loại rack (đề xuất).

## 9. Triển khai (2026-12-08)
- **Bản đồ AMR** (trang Giám sát AGV): hộp chọn *Hiện yêu cầu của trạm (PICK / DROP)* ở trên bản đồ; nhãn vẽ tại điểm của trạm, vòng nhấp nháy khi chờ, hiệu ứng nâng/hạ rack của mô phỏng khi bước Pick/Drop đang chạy tại trạm.
- **Trang khai báo**: cột *Vai trò trạm (CNC / QC)* trong bảng *Cấu hình vị trí* (Cấu hình > Tham số vận hành; Admin; chỉ trạm có PLC). Điểm lưu hẹp `PUT /api/config/locations/{code}/display-role` chỉ đặt `StationRole` = CNC / QC / bỏ trống, ghi kiểm toán `CONFIG_LOCATION_DISPLAY_ROLE`; không đổi mô hình, sức chứa, dấu tồn kho; từ chối vai trò khác (QC thủ công, buffer, khác) và không ghi đè chúng.
- **Bảng trạm** trả thêm `stationRole` (chỉ đọc).
- **Lệch có chủ đích so với mục 4.5**: cờ bật/tắt là lựa chọn xem của trình duyệt (`localStorage`, mặc định **tắt**), không phải cờ cấu hình máy chủ, vì phần hiển thị chỉ đọc. Bảng trạm (CR-127) không đổi giao diện.
- Không migration. Không đổi tạo task, tồn kho, PLC, RCS.
- Kiểm thử: `Cr086RealPlcCycleTests` CR145 (3), `station-request-smoke.ts` (14). Hồi quy: xem CHANGELOG.
