# CR-126 – Số AMR gửi PLC: 1 đến 9, 10 là lỗi

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-04: "AMR số 4 thì tiếp tục đặt số thứ tự là 4 nếu có. Số lượng AMR sẽ giới hạn <10. để đảm bảo nếu là 10 thì là có lỗi"; "CR-126 Duyệt"). **Đã triển khai trên nhánh `feature/cr-126-amr-numbers-1-9`, chưa merge** |
| **Thay đổi một phần** | CR-098 (WCS tự đánh số 1–3) |

## Thay đổi

- `RcsPlanService.AmrNumberAsync`: WCS tự đánh số AMR 1..9 theo thứ tự gặp AMR (trước: 1..3). AMR thứ 10 không có số: `Mission_Feedback` = 10 (lỗi). Số đã gán được giữ.
- Số Admin nhập tay: 1..9 (trước 1..3); ô chọn trên trang kế hoạch RCS có AGV1..AGV9; câu hướng dẫn cập nhật (VI/EN).
- Giữ nguyên: mã AGV gửi RCS (AGV khai báo trong quy trình hoặc để trống), các giá trị 10 khi lỗi chốt / đối soát (CR-107).
- Không migration, không đổi API.

## Cần xác nhận với PLC

- Chương trình PLC phải chấp nhận `Mission_Feedback` 4..9 (trước đây chỉ gặp 1..3 và 10).

## Kiểm thử

- `Cr086RealPlcCycleTests` (đánh số: AMR thứ 4 → 4, … thứ 9 → 9, thứ 10 → 10 và không lưu số) + nhóm RcsPlan: 38/38. i18n:check, tsc đạt.

## Rollback

- Revert commit; các số 4..9 đã lưu trong bảng số AMR có thể sửa tay trên trang kế hoạch RCS.
