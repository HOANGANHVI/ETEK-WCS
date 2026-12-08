# CR-149 – AMR thật di chuyển mượt và hiển thị đường đi / điểm đích trên bản đồ

| | |
|---|---|
| **Trạng thái** | `APPROVED` và `IMPLEMENTED` 2026-12-08 (chủ dự án duyệt; chưa deploy). Xem mục 8 |
| **Ngày** | 2026-12-08 |
| **Loại** | **Chỉ hiển thị** trang Giám sát AGV. Không đổi tạo task, PLC, RCS, tồn kho |

## 1. Yêu cầu (chủ dự án, 2026-12-08)
- Mô phỏng AMR di chuyển rất mượt; chạy thật lấy toạ độ từ RCS theo chu kỳ nên AMR **bị giật** (nhảy từ vị trí này sang vị trí khác).
- Bản đồ **không có đường thể hiện lối đi và điểm đích** của AMR thật.

## 2. Hiện trạng (đã đọc mã)
| # | Nội dung | Hiện trạng |
|---|---|---|
| 1 | Nguồn dữ liệu | `queryAgvStatus` mỗi `Rcs:Fleet:IntervalSeconds` = **5 giây**; mỗi AMR có `posX`, `posY` (mm), `robotDir`, `speed` (mm/s), `status`, `podCode`, `path` (danh sách chuỗi), `activeTaskId` |
| 2 | Vẽ AMR thật | [AmrMap.tsx:301](../../src/frontend/wcs-web/src/components/AmrMap.tsx#L301): `transform=translate(x y)` đặt thẳng theo lần trả lời mới nhất, **không chuyển động nội suy** → mỗi 5 s nhảy một cú |
| 3 | Vẽ AMR mô phỏng | `SimMover` ([SimMover.tsx](../../src/frontend/wcs-web/src/components/SimMover.tsx)) có sẵn: chạy theo đường đã đi, nội suy theo khung hình. Mô phỏng có `path` và `travelled` nên mượt; AMR thật **không dùng** `SimMover` |
| 4 | Đường đi / điểm đích AMR thật | Không vẽ. `path` của RCS đã được đọc và lưu ([HikQueryAgvStatusParser.cs:42](../../src/backend/WCS.Application/Fleet/HikQueryAgvStatusParser.cs#L42)) nhưng **ý nghĩa chưa kiểm chứng** (chưa có phản hồi thật nào có AMR; mọi gói chẩn đoán gần đây trả 0 AMR). Việc đang chạy của AMR có `activeTaskId`; các điểm của lệnh (`positionCodePath`) do WCS tự gửi nên WCS biết điểm đích |

## 3. Đề xuất (nhãn đề xuất, chưa phải quy tắc nghiệp vụ)
Tất cả **chỉ ở trình duyệt**, chỉ cho AMR thật; mô phỏng giữ nguyên; không thêm lời gọi RCS (dùng dữ liệu đội xe đã có).
1. **Chuyển động mượt**: khi có lần trả lời mới, AMR trượt từ vị trí đang vẽ tới vị trí mới trong khoảng một chu kỳ poll (hiển thị chậm hơn thực tế khoảng một chu kỳ nhưng không nhảy, không vượt quá vị trí thật). Quay đầu xe mượt theo `robotDir`. AMR đứng yên thì không chạy hiệu ứng. Khoảng cách nhảy quá lớn hoặc đổi bản đồ/mất dữ liệu thì đặt thẳng, không trượt xuyên bản đồ.
2. **Bám lối đi**: đoạn trượt đi theo **đồ thị đường** của bản đồ (cạnh nối các điểm) giữa hai vị trí, không cắt chéo qua ô trống. Nếu không tìm được đường nối thì trượt thẳng.
3. **Đường đi và điểm đích**: vẽ nét đứt từ AMR tới đích và đánh dấu điểm đích (cùng kiểu mô phỏng `Routes`).
   - Nguồn ưu tiên **WCS** (dữ liệu chắc chắn): điểm của chặng đang chạy của lệnh gắn với AMR (`activeTaskId`).
   - `path` do RCS trả: chỉ dùng khi **được xác nhận ý nghĩa** (xem Q-2); hiển thị nhãn nguồn.
   - Không có nguồn thì không vẽ, không đoán.
4. Hộp chọn bật/tắt "Hiện đường đi" trên bản đồ (lưu trong trình duyệt, như hộp PICK/DROP của CR-145); mặc định bật cho đường đi, hiệu ứng mượt luôn bật.
5. Tuỳ chọn cấu hình (không cần mã): **giảm `Rcs:Fleet:IntervalSeconds`** (ví dụ 2 s) cho dữ liệu dày hơn; tăng tải truy vấn RCS, cần người phụ trách RCS đồng ý.

## 4. Không đổi
Tạo task, gửi RCS, PLC, tồn kho, mô phỏng, quy trình, API bản tin RCS. Không migration. Backend: ở mức tối thiểu có thể cần thêm một trường chỉ đọc cho điểm của chặng đang chạy nếu API hiện tại chưa đủ; không đụng nơi tạo task.

## 5. Tác động (dự kiến)
| Hạng mục | Tác động |
|---|---|
| Quy tắc được bảo vệ | Không đổi |
| Database | Không migration |
| Backend | Không (hoặc một trường đọc thêm ở API Giám sát) |
| UI | `AmrMap.tsx`, thành phần chuyển động mới cho AMR thật (dùng lại logic của `SimMover` nếu phù hợp), lớp vẽ đường đi, i18n vi/en, hộp bật/tắt |
| PLC / RCS | Không đổi |
| Kiểm thử | Smoke giao diện: không nhảy khi cập nhật vị trí, nhảy lớn thì đặt thẳng, mất dữ liệu thì không chạy hiệu ứng, đường đi theo đồ thị, mô phỏng không đổi |

## 6. Rủi ro và rollback
- Hiển thị chậm hơn thực tế khoảng một chu kỳ (chấp nhận được để mượt; giảm bằng chu kỳ poll ngắn hơn).
- `path` của RCS chưa rõ nghĩa: không dùng cho tới khi có dữ liệu thật hoặc xác nhận của nhà cung cấp.
- Đồ thị đường của bản đồ có thể thiếu cạnh: có đường lùi là trượt thẳng.
- Rollback: tắt hộp "Hiện đường đi" hoặc bỏ thay đổi giao diện; không để lại dữ liệu.

## 7. Câu hỏi mở cho chủ dự án
- Q-1: Chấp nhận AMR hiển thị **trễ khoảng một chu kỳ poll** (5 s) để chuyển động mượt? Có muốn thêm giảm chu kỳ poll xuống 2–3 s (cần đồng ý phía RCS)?
- Q-2: Điểm đích lấy từ **WCS** (chặng đang chạy của lệnh) là đủ, hay cần cả đường đi do RCS báo (`path`)? Nếu cần `path`, cần gửi một phản hồi `queryAgvStatus` thật có AMR đang chạy (hoặc hỏi nhà cung cấp) để xác nhận nghĩa.
- Q-3: Đường đi vẽ **tới đích của chặng hiện tại** hay **toàn bộ lệnh** (cả chặng lấy và chặng trả)?
- Q-4: Áp dụng cho **mọi AMR thật** có việc gắn với lệnh WCS; AMR không gắn lệnh (hoặc lệnh do RCS tự điều ở RcsManaged chưa có chặng) chỉ có hiệu ứng mượt, không có đường. Đúng ý?

## 8. Quyết định và triển khai (2026-12-08)
- Q-1: chấp nhận hiển thị trễ khoảng một chu kỳ; chu kỳ poll **3 s** là giá trị triển khai `Rcs:Fleet:IntervalSeconds` (không đổi bằng mã). Q-2: lấy đường đi từ RCS (`path`) trước, rồi chặng WCS. Q-3: chỉ chặng hiện tại. Q-4: AMR không gắn chặng WCS và RCS không báo `path` thì chỉ có hiệu ứng mượt.
- Mới: [realMotion.ts](../../src/frontend/wcs-web/src/lib/realMotion.ts), [RealMover.tsx](../../src/frontend/wcs-web/src/components/RealMover.tsx), [RealRoutes.tsx](../../src/frontend/wcs-web/src/components/RealRoutes.tsx); sửa AmrMap, AmrMapPanel, i18n agv, amrmap.css.
- `path` của RCS chỉ dùng cho các mã gọi tên một điểm của bản đồ (mã điểm hoặc mã vị trí/call code); mã không khớp bị bỏ, không đoán. Nghĩa của `path` vẫn **chưa được xác nhận bằng dữ liệu thật**.
- Chặng WCS: các chặng đang chạy có `robotCode` (RcsManaged); đọc `/api/routing/orders` (chỉ đọc) mỗi 5 s khi bật hộp và nguồn đội xe là Real. Chặng Legacy không có `robotCode` nên không cho đích.
- Không đổi backend, tạo task, PLC, RCS, migration. Kiểm thử: real-motion-smoke 13, fleet 55, stationrequest 14, i18n 76.
- Sửa 2026-12-08 (lỗi hiển thị do chủ dự án báo kèm ảnh): nét đứt đường đi bắt đầu từ **vị trí RCS báo mới nhất**, còn AMR được vẽ **trễ một chu kỳ** nên giữa AMR và đầu nét đứt có một đoạn hở. Nay đường đi bắt đầu từ **vị trí AMR đang được vẽ**, đi tiếp phần trượt còn lại tới vị trí vừa báo rồi tới đích (`routeFromDrawn`, `RealMover` chia sẻ vị trí đang vẽ qua `glide`). Chỉ giao diện; kiểm thử real-motion-smoke 15.
