# CR-109 – Số AGV lấy đúng từ RCS

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03, chọn "Không đếm, vẫn xem được"). **Đã triển khai, đã merge vào `main`** (a12fac5, merge f69428b), áp dụng trên máy phát triển 2026-12-03 |
| **Yêu cầu** | Chủ dự án, 2026-12-03: tổng số AGV ở trang tổng quan không đúng số AGV query từ RCS; bật mô phỏng RCS thì lấy từ mô phỏng, chạy RCS thật thì mọi trang phải đúng |

## Nguyên nhân

1. Trang Tổng quan đếm *Tổng số AGV*, *Đang làm việc*, *Đang chờ* theo bảng AGV nội bộ của WCS (AGV1 / AGV2), không theo đội xe RCS.
2. Đội xe RCS (CR-027 / CR-031) giữ lại AMR đã rời phản hồi RCS (trạng thái `Missing`) và vẫn đếm chúng. Ví dụ ngày 2026-12-03: RCS mô phỏng trả 2 AMR nhưng WCS còn nhớ 4 mã nên hiện 4.

## Quy tắc mới

- Số AGV ở mọi trang = các AMR trong **phản hồi thành công gần nhất** của truy vấn đội xe: RCS mô phỏng khi đang bật mô phỏng, RCS thật khi chạy thật (nguồn đã có sẵn theo chế độ, không đổi).
- AMR đã rời phản hồi: **không đếm, không hiện** ở Tổng quan, header / dải kết nối Vận hành, bản đồ AMR, danh sách bản đồ đã báo. Vẫn xem được trên trang *Giám sát AGV* bằng bộ lọc dữ liệu *Không còn trong phản hồi*. Bản ghi trong database giữ nguyên, không xóa.
- Tổng quan: *Đang làm việc* = AMR có nhiệm vụ WCS, có bước RCS đang chạy, hoặc RCS báo trạng thái đang làm; *Đang chờ* = dữ liệu mới, không có việc, RCS báo rảnh hoặc đã xong. AMR sạc, dừng, lỗi hay dữ liệu cũ không thuộc hai ô này.

## Thay đổi

- Chỉ giao diện: `lib/fleetModel.ts` (`reportedAmrs`, `isWorking`, `isWaiting`, KPI đội xe), `DashboardPage`, `FleetPanel`, `AmrMap`, `ops/ConnectionStrip`, `lib/opsConsole.ts` (cảnh báo không có AMR), `config/MapTab`; thêm chữ i18n nguồn số AGV.
- Backend, API, database, PLC, RCS: **không đổi**, không migration. Trường `count` của API đội xe vẫn giữ nghĩa cũ (gồm cả AMR đã rời) để không phá hợp đồng API; giao diện không dùng nó để đếm nữa.

## Không đổi

- PER_AGV, BP-04, tồn kho, A3/A4–D1/D2 (CR-073), không bind rack, bộ bảo vệ ghi PLC. Không gửi gì tới RCS/AGV/PLC.
- Khối thẻ AGV1 / AGV2 và tóm tắt AGV nghiệp vụ ở chế độ Legacy giữ nguyên (đó là AGV nghiệp vụ của WCS, không phải số đội xe).

## Kiểm thử

Ngày 2026-12-03: build giao diện, lint, i18n đạt; `fleet` 50/50 (thêm test CR-109), `ops` 92/92, `dashboard` 24/24, `i18n` 76/76, `monitor` 23/23, `mode` 47/47.

## Rủi ro / rollback

- Mã trạng thái RCS ngoài bảng tài liệu được xếp *Không rõ*: AMR đó không vào ô *Đang làm việc* / *Đang chờ* (trừ khi có nhiệm vụ). Cần đối chiếu với RCS thật.
- Rollback: triển khai lại bản giao diện trước.
