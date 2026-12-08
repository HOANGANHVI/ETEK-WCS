# CR-147 – Đối soát buffer tự động: tự bỏ đối soát khi khớp, bỏ chặn thêm/xoá rack khi lệch

| | |
|---|---|
| **Trạng thái** | `APPROVED` và `IMPLEMENTED` 2026-12-08 (chủ dự án duyệt: Q-1 10 s; Q-2 chỉ buffer; chưa deploy). Xem mục 8 |
| **Ngày** | 2026-12-08 |
| **Loại** | Sửa CR-142 (cảm biến rack ở buffer). Không đổi tạo task, PLC ghi, RCS |

## 1. Yêu cầu (chủ dự án, 2026-12-08)
1. Cảm biến tắt rồi bật lại: **chỉ cần dữ liệu khớp là tự bỏ đối soát**, không bắt bấm nút; cảm biến chập chờn không được làm lệch việc này.
2. Hiện đang **chặn thêm/xoá rack tại buffer khi ghi nhận lệch**: **bỏ chặn**. Khi lệch, người dùng chỉ cần thêm hoặc xoá rack; nếu khớp thì hệ thống tự bỏ đối soát, không cần bấm nút đối soát.
3. Trường hợp **tồn kho báo có rack nhưng cảm biến báo không có rack** hiện không xử lý được. Phải xử lý được (xoá rack trong sổ, hoặc đặt rack thật rồi cảm biến bật).

## 2. Hiện trạng (đã đọc mã)
| # | Vị trí | Hiện trạng |
|---|---|---|
| 1 | [BufferSensors.cs:160-182](../../src/backend/WCS.Application/Plc/BufferSensors.cs#L160-L182) | Lệch kéo dài `StableSeconds` (10 s) thì ghi một yêu cầu đối soát và, nếu `BlockOnMismatch` (mặc định bật), đặt `ReconciliationRequired` cho vị trí |
| 2 | [BufferSensors.cs:187-208](../../src/backend/WCS.Application/Plc/BufferSensors.cs#L187-L208) | Chỉ Admin bấm "đối soát" mới bỏ cờ, và chỉ khi cảm biến đã khớp. **Không có đường tự động**: khi khớp trở lại, cờ vẫn còn |
| 3 | [RackAdminService.cs:156,164](../../src/backend/WCS.Application/Services/RackAdminService.cs#L156) | Sửa, xoá và thêm rack bị từ chối `LOCATION_RECONCILIATION_REQUIRED` khi vị trí đang cần đối soát. Vì vậy trường hợp (3) bế tắc: cờ chặn đúng thao tác cần để sửa lệch |
| 4 | [Location.cs:80,84](../../src/backend/WCS.Domain/Locations/Location.cs#L80) | Vị trí cần đối soát bị loại khỏi nguồn/đích tạo task (HasFreeSlot sai, trạng thái Unknown) |

## 3. Đề xuất (nhãn đề xuất, chưa phải quy tắc nghiệp vụ)
1. **Tự bỏ đối soát**: mỗi lượt so sánh (5 s), nếu buffer đang có yêu cầu đối soát mở và kết quả là **khớp liên tục `ClearStableSeconds`** (mặc định 10 s, cùng cơ chế chống chập chờn với lúc ghi lệch), hệ thống đóng yêu cầu (người xử lý "system", ghi chú "tự động: cảm biến khớp tồn kho") và bỏ cờ của vị trí. Nút của Admin vẫn còn, chỉ không bắt buộc. Lệch rồi khớp dưới 10 s thì không đóng.
2. **Bỏ chặn thêm/xoá/sửa rack ở buffer đang lệch**: `RackAdminService` không còn từ chối `LOCATION_RECONCILIATION_REQUIRED` cho vị trí loại **Buffer** có cờ do cảm biến. Giữ nguyên các kiểm tra khác (rack đang vận chuyển, bị giữ chỗ, thuộc đơn, sức chứa...). Các vị trí khác (trạm PLC) giữ chặn như cũ. Đề xuất, cần xác nhận: phạm vi chỉ buffer.
3. Thêm/xoá rack tạo ra giao dịch tồn kho và kiểm toán như hiện nay; sau đó lượt so sánh kế tiếp tự đóng đối soát nếu khớp (không cần bấm nút).
4. Trường hợp "kho có, cảm biến không": xoá rack khỏi sổ (đã được phép theo mục 2) thì khớp và tự đóng; hoặc đặt rack thật cho cảm biến bật thì khớp và tự đóng.
5. Trong lúc vị trí còn cờ, **việc tạo task vẫn không dùng buffer đó** (giữ nguyên CR-142): chỉ khi khớp và đã tự bỏ cờ thì buffer dùng lại.

## 4. Không đổi
Tạo task và điều phối (ngoài việc buffer được dùng lại sớm hơn khi tự bỏ cờ), PLC (chỉ đọc cảm biến, không ghi), RCS, tồn kho của trạm PLC, các kiểm tra an toàn của thao tác rack. Không migration.

## 5. Tác động (dự kiến)
| Hạng mục | Tác động |
|---|---|
| Quy tắc được bảo vệ | WCS vẫn sở hữu tồn kho: cảm biến chỉ xác nhận hoặc mâu thuẫn, không tự đổi kho |
| Database | Không migration (dùng bảng yêu cầu đối soát có sẵn; trạng thái đóng bởi "system") |
| Backend | `BufferSensorService.EvaluateAsync` (bước tự đóng + bộ đếm khớp), `RackAdminService` (bỏ chặn cho buffer), tuỳ chọn `BufferSensor:ClearStableSeconds` |
| UI | Không bắt buộc; trang đối soát hiện yêu cầu "đã tự đóng" |
| PLC / RCS | Không đổi |
| Kiểm thử | Lệch rồi khớp ≥ 10 s tự đóng và bỏ cờ; chập chờn dưới 10 s không đóng; thêm rack khi lệch được phép và tự đóng khi khớp; xoá rack khi kho có/cảm biến không thì tự đóng; trạm PLC vẫn bị chặn; tạo task trước/sau không đổi; cập nhật các test Cr142 đang kỳ vọng chặn |

## 6. Rủi ro và rollback
- Tự đóng khi cảm biến sai (ví dụ bit gán nhầm nhưng tình cờ khớp): đóng một yêu cầu đúng ý nghĩa "khớp" nhưng che mất lệch sau đó; vẫn có lượt so sánh kế tiếp ghi lệch mới.
- Cho sửa rack khi lệch: người dùng có thể sửa sai kho; vẫn có kiểm toán và giao dịch tồn kho.
- Rollback: tùy chọn tắt tự đóng (`ClearStableSeconds` < 0) và khôi phục chặn bằng cờ.

## 7. Câu hỏi mở cho chủ dự án
- Q-1: Thời gian khớp liên tục trước khi tự đóng: 10 s (đề xuất, bằng `StableSeconds`) hay giá trị khác?
- Q-2: Bỏ chặn sửa rack chỉ cho buffer (đề xuất) hay cho cả mọi vị trí đang cần đối soát?

## 8. Triển khai (2026-12-08)
- `BufferSensorService.EvaluateAsync`: khớp liên tục `BufferSensor:ClearStableSeconds` (mặc định 10 s; âm = không tự động) thì đóng yêu cầu bởi "system" và bỏ cờ vị trí; chỉ khi có yêu cầu đối soát mở (cờ do lý do khác giữ nguyên). Log `BUFFER_SENSOR_AUTO_RESOLVED`.
- `RackAdminService`: thêm/xoá/sửa rack ở vị trí loại **Buffer** đang cần đối soát được phép; trạm và vị trí khác vẫn bị chặn `LOCATION_RECONCILIATION_REQUIRED`.
- Nút đối soát của Admin giữ nguyên. Không migration, không đổi PLC/RCS/tạo task.
- Kiểm thử: Cr142 (+4: tự đóng, khớp ngắn không đóng, xoá rack khi kho có/cảm biến không rồi tự đóng, buffer nhận rack còn trạm vẫn bị chặn).
