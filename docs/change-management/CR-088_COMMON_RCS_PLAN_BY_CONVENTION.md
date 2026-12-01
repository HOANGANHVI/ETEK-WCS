# CR-088 – Một cấu hình RCS dùng chung; vị trí suy theo quy ước

| | |
|---|---|
| **Trạng thái** | Chủ dự án trả lời đủ Q1–Q3 (2026-12-01). **Đã triển khai, đã merge vào `main`** (5883d7e, merge 9ed6564), áp dụng trên máy phát triển 2026-12-01 |
| **Yêu cầu** | Chủ dự án, 2026-12-01: khai bảng vị trí cho từng quy trình quá khó. Quy ước: tại điểm `A1`, lấy rack đầy hay thả rack trống AMR đều chờ `continueTask` ở `A1_1`; mọi điểm còn lại tương tự (`A2` → `A2_1`) |
| **Nền** | `main` `b23606b` |

## 1. Thay đổi đề xuất

| Mã | Nội dung |
|---|---|
| C1 | **Quy ước vị trí:** `positionCode` = mã vị trí WCS, `type` = `00`, điểm AMR chờ = `<mã>_1`, dùng cho cả lấy và thả. Không cần khai bảng |
| C2 | **Một cấu hình chung:** `taskTyp`, callback tới / ra, `taskSeq`, bảng AMR → AGV1-3, chế độ PLC thật. Khai một lần |
| C3 | Mỗi quy trình chỉ **bật / tắt** dùng cấu hình chung. Bảng vị trí và giá trị riêng chỉ dành cho ngoại lệ |
| C4 | Kế hoạch đã lưu theo kiểu hiện tại vẫn chạy như cũ |

## 2. Ảnh hưởng

| Hạng mục | Nội dung |
|---|---|
| Mã | `RcsPlans` (suy vị trí, ghép cấu hình chung), `RealPlcCycle` (danh sách trạm), trang kế hoạch |
| Database | Migration chỉ thêm hoặc một dòng cấu hình chung; không đổi dữ liệu cũ |
| Điều kiện giữ nguyên | Quy trình đúng một chặng; trao đổi rack PH2-05 / 06 không dùng được |
| Test | Suy vị trí cho nhiều quy trình, ghi đè ngoại lệ, kế hoạch cũ; toàn bộ test backend; trình duyệt |
| Rủi ro | Vị trí không theo quy ước sẽ gửi sai mã tới RCS: RCS từ chối tạo Task, hoặc callback không khớp và lệnh đứng chờ. Khai ngoại lệ cho vị trí đó |
| Rollback | Triển khai lại bản trước |

## 3. Câu hỏi

| Mã | Câu hỏi | Đề xuất |
|---|---|---|
| Q1 | Quy ước áp dụng cả buffer và QC thủ công (`P1`–`P4`, `M5`, `M6`)? | Có |
| Q2 | Mọi quy trình dùng chung `taskTyp` `Q1PICKcopy`, bước `2` / `4`, callback `applyToAgv` / `applyFromAgv` / `release`? | Có; quy trình khác biệt thì ghi đè |
| Q3 | Chế độ PLC thật (không dùng / chạy bóng / chạy thật) đặt chung hay theo quy trình? | Theo quy trình, để đưa từng luồng vào chạy thật |

## 4. Quyết định (2026-12-01)

| Mã | Trả lời |
|---|---|
| Q1 | Quy trình ra / lấy ở buffer, QC thủ công không bắt tay PLC: thấy callback thì mặc định `continueTask` (phương án A) |
| Q2 | Đúng: dùng chung `taskTyp`, bước `2` / `4`, callback; quy trình khác thì ghi đè |
| Q3 | Chế độ PLC thật đặt theo từng quy trình |

## 5. Đã triển khai

- Cấu hình chung lưu cùng bảng kế hoạch với mã dành riêng `*` (không migration); chính nó không chạy gì.
- Quy trình mới mặc định dùng cấu hình chung: chỉ bật, chọn chế độ PLC thật; có thể khai `taskTyp` riêng và vị trí ngoại lệ. Muốn khác nhiều hơn thì bỏ chọn "dùng cấu hình chung" và khai như trước.
- Vị trí suy theo mã: `positionCode` = mã, `type` `00`, điểm chờ `<mã>_1`.
- Không đổi cấu hình khi đang có lệnh dùng nó.
- Kế hoạch đã lưu trước đây chạy như cũ.

## 6. Kiểm thử

Ngày 2026-12-01, PLC và RCS giả lập: toàn bộ test backend 1537 / 1547 đạt. 10 lỗi: 9 đã có sẵn trên `main`; 1 là `PlcWorkerTests.One_PLC_going_offline…` (phụ thuộc thời gian; mã liên quan không đổi; chạy riêng 5 lần đều đạt 8 / 8).

Giao diện build và các bộ test đạt; trang kế hoạch trên bản sao database: khai cấu hình chung rồi bật PH2-15, PH2-09 không nhập vị trí.
