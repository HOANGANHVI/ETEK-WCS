# CR-097 – Tắt / bật điểm nhanh và nhận lại tín hiệu yêu cầu

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-01). **Đã triển khai, đã merge vào `main`** (5aa11c2, merge 4b9229a), áp dụng trên máy phát triển 2026-12-01 |
| **Yêu cầu** | Chủ dự án, 2026-12-01: tắt một điểm thì tác vụ liên quan không chạy, chuyển sang điểm khác được phép; trạm giữ giá trị yêu cầu mà không tạo lệnh cần nút nhận lại |

## 1. Tắt / bật điểm

- Nút **Tắt điểm / Bật điểm** (Admin, có xác nhận) trên trang *Vị trí và tồn kho*; chỉ đổi trạng thái bật.
- Điểm tắt không được chọn làm nguồn hay đích (có từ trước); WCS chọn điểm kế tiếp quy trình cho phép, hết điểm thì lệnh chờ.
- Mới: yêu cầu PLC của một trạm đang tắt bị giữ (`LOCATION_DISABLED`) và được nhận khi bật lại.
- Không tắt được điểm đang được giữ chỗ cho lệnh (`LOCATION_HAS_RESERVATION`). Chặng đã gửi không bị đổi.

## 2. Nhận lại tín hiệu

- Khung *Tín hiệu PLC thật*: nút **Nhận lại tín hiệu** cạnh `PLC_MissionRequest` khác 0 (Admin, có xác nhận, ghi nhật ký).
- WCS coi giá trị đang có là yêu cầu mới và áp dụng các quy tắc yêu cầu thông thường: có thể gửi Task, AMR có thể di chuyển.
- Không áp dụng cho `PLC_ReaddyTranfer`, `PLC_MissionCompleted`. Từ chối khi lệnh của giá trị đó chưa kết thúc. WCS không ghi gì xuống PLC ở thao tác này.

## Ảnh hưởng

API mới: `POST /api/rcs-plans/plc/stations/{station}/accept`, `POST /api/config/locations/{code}/enabled`. Mã: `PlcSignalHandshake`, `RcsPlanService`, `OperationalConfigService`, hai trang giao diện. Không migration; RCS và tín hiệu ghi PLC không đổi. Rollback: triển khai lại bản trước.

## Kiểm thử

Ngày 2026-12-01, PLC và RCS giả lập: toàn bộ test backend 1546 / 1555 đạt; 9 lỗi đều đã có sẵn trên `main`, không có lỗi mới. Giao diện build, các bộ test và kiểm tra trình duyệt trên bản sao database đạt. Chưa kiểm với thiết bị thật.
