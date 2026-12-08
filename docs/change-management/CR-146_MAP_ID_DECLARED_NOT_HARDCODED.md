# CR-146 – Map ID / Map Code của truy vấn đội xe (vẽ AGV) chỉ được khai báo, không hard-code

| | |
|---|---|
| **Trạng thái** | `APPROVED` và `IMPLEMENTED` 2026-12-08 (chủ dự án duyệt; MAP ID thật của hệ thống là **CC**; chưa deploy). Xem mục 8 |
| **Ngày** | 2026-12-08 |
| **Loại** | Cấu hình / tích hợp RCS. Không đổi quy trình vận chuyển, PLC, tồn kho |

## 1. Yêu cầu (chủ dự án, 2026-12-08)
- **Phạm vi: chỉ phần truy vấn đội AMR để vẽ AGV ở trang Giám sát AGV** (`queryAgvStatus` và việc so khớp để vẽ). **Không đụng tới tạo task** (đang đúng, và không gửi map ID).
- Map ID và Map Code là **một giá trị**.
- Mọi chỗ dùng Map ID / Map Code phải lấy từ **khai báo**, **không hard-code** trong mã (đúng CLAUDE.md mục 4).

## 2. Hiện trạng (đã đọc mã)
| # | Vị trí | Hiện trạng |
|---|---|---|
| 1 | [RcsDiagnosticsService.cs:26](../../src/backend/WCS.Application/RcsDiagnostics/RcsDiagnosticsService.cs#L26) | `MapId = "TT"` là **giá trị mặc định cứng** khi Admin chưa lưu và cấu hình không đặt `Rcs:Diagnostics:MapId` (không có `appsettings*.json` hay `deployment` nào đặt nó) |
| 2 | [FleetInfrastructure.cs:46-72](../../src/backend/WCS.Infrastructure/Fleet/FleetInfrastructure.cs#L46-L72) | Truy vấn đội xe gửi `mapCode` = tham số `mapId` (Admin lưu, rồi mặc định cứng ở dòng 1) |
| 3 | [RcsParameterCatalog.cs:16](../../src/backend/WCS.Application/RcsDiagnostics/RcsParameterCatalog.cs#L16) | Tham số `mapId` điền sẵn `mapShortName` / `mapCode` ở trang chẩn đoán RCS |
| 4 | [rcsMap.ts:79-95](../../src/frontend/wcs-web/src/lib/rcsMap.ts#L79-L95) | Vẽ AMR so `mapCode` của AMR với `MapID` của XML đã nhập, `MapQRCode`, mã Admin thêm, mã trong Excel. **Nguồn thứ hai, độc lập** với mục 2 |
| 5 | Văn bản và mẫu | Trợ giúp `mapId` có chữ "(TT)" ([rcsDiag.ts:33,280](../../src/frontend/wcs-web/src/i18n/messages/rcsDiag.ts#L33)); body mẫu `syncMapDatas` có `"mapShortName": "TT"` ([RcsApiCatalog.cs:180](../../src/backend/WCS.Application/RcsDiagnostics/RcsApiCatalog.cs#L180)) |
| 6 | Tạo task, continue, cancel, query task | **Ngoài phạm vi**, không đổi (cũng không gửi map ID) |
| 7 | Bằng chứng gói chẩn đoán 08/12 (03:42–03:45) | Mọi lần poll `queryAgvStatus`: HTTP 200, 3 ms, **0 AMR**, trong khi AMR 34296 và 22445 đang chạy task. Nhật ký **không ghi `mapCode` đã gửi**, nên chưa chứng minh được giá trị gửi (suy luận: RCS trả danh sách rỗng vì map không khớp) |

## 3. Đề xuất (nhãn đề xuất, chưa phải quy tắc nghiệp vụ)
1. **Bỏ mặc định "TT" trong mã.** Mặc định của `RcsDiagnosticsOptions.MapId` là rỗng.
2. **Một nguồn khai báo** cho Map ID / Map Code. Thứ tự lấy giá trị: (a) giá trị Admin lưu ở tham số `mapId`; (b) nếu chưa lưu, `MapID` của bản đồ XML đã nhập (do Admin khai báo khi nhập); (c) cấu hình triển khai `Rcs:Diagnostics:MapId`. Không có giá trị nào thì **không tự điền**: truy vấn đội xe báo rõ "chưa khai báo MAP ID" (mã lỗi có dịch) thay vì gửi một giá trị đoán.
3. Phần vẽ AMR dùng cùng nguồn: mã khai báo ở mục 2 luôn được tính là mã của bản đồ.
4. Nhật ký poll `RCS_FLEET_POLL_SUCCESS` / lỗi ghi thêm `mapCode` đã gửi (giá trị khai báo, không phải bí mật) để đối chiếu khi RCS trả 0 AMR.
5. Văn bản trợ giúp và body mẫu không còn chứa "TT" cố định (chỉ chữ, không ảnh hưởng gọi RCS).
6. Bản cài đặt đang chạy đã có "TT" nhờ mặc định cứng: **phải khai báo "TT" một lần** (trên giao diện, quyền Admin) trước khi triển khai bản mới, nếu không truy vấn đội xe sẽ báo thiếu MAP ID.

## 4. Không đổi
Tạo task và các API RCS khác, PLC, tồn kho, quy trình, giao thức RCS, bảng cơ sở dữ liệu (không migration).

## 5. Tác động (dự kiến)
| Hạng mục | Tác động |
|---|---|
| Quy tắc được bảo vệ | Không đổi |
| Database | Không migration (dùng bảng tham số chẩn đoán RCS có sẵn) |
| Backend | `RcsDiagnosticsOptions`, `FleetInfrastructure.ResolveMapIdAsync` (thêm bước (b), bỏ mặc định), mã lỗi mới `MAP_ID_NOT_DECLARED` + dịch vi/en |
| UI | Trợ giúp `mapId`, thông báo thiếu MAP ID ở trang đội xe / giám sát AGV |
| RCS | Truy vấn đội xe không còn gửi "TT" khi chưa khai báo (RCS sẽ không được hỏi) |
| Kiểm thử | Test Cr031/Cr032 đang kỳ vọng mặc định "TT" phải cập nhật (đã xác định: Cr031:263, Cr032:544-548, 654-659); test mới: Admin lưu > XML > cấu hình > báo thiếu |

## 6. Rủi ro và rollback
- Rủi ro chính: máy đang chạy dựa vào "TT" ngầm; không khai báo trước khi nâng cấp thì mất dữ liệu đội xe cho tới khi khai báo (hiển thị lỗi rõ ràng, không ảnh hưởng tạo task).
- Rollback: khôi phục mặc định cũ hoặc khai báo giá trị.

## 7. Câu hỏi mở cho chủ dự án
- Q-1: Thứ tự ưu tiên ở mục 3.2 có đúng không (Admin lưu, rồi `MapID` XML, rồi cấu hình)? Hay chỉ dùng một nơi duy nhất là tham số Admin lưu?
- Q-2: Khi chưa khai báo MAP ID, truy vấn đội xe báo lỗi thiếu (đề xuất) hay vẫn gọi RCS không kèm map?

## 8. Triển khai (2026-12-08)
- Bỏ mặc định "TT" (`RcsDiagnosticsOptions.MapId` rỗng). `ResolveMapIdAsync`: giá trị Admin lưu, rồi `Rcs:Diagnostics:MapId`; **không dùng `MapID` của file XML** (sửa 2026-12-08 sau khi thấy bản đồ thật có MapID `AA_102` nhưng mapCode của RCS là `CC`); không có thì **không gửi** truy vấn và báo `MAP_ID_NOT_DECLARED` (dịch vi/en).
- Nhật ký poll ghi `mapCode sent`; `FleetView.mapCode` (cộng thêm) cho phần vẽ AGV dùng cùng mã.
- **Chỗ khai báo**: ô *MAP ID (mapCode) của hệ thống* ở *Cấu hình > Kết nối RCS* (lưu bằng tham số `mapId` có sẵn). Giá trị cần khai báo: **CC**.
- Không đổi tạo task / PLC / tồn kho. Không migration.
- Kiểm thử: Cr027, Cr031 (2 test mới: không khai báo thì không gửi; dùng MapID của bản đồ), Cr032, Cr033 cập nhật theo quy tắc mới; fleet-smoke 55/55.

- Điều chỉnh so với mục 3.2: bỏ bước `MapID` của file XML khỏi truy vấn đội xe (vẫn được chấp nhận khi vẽ AMR cùng Map QR Code).
