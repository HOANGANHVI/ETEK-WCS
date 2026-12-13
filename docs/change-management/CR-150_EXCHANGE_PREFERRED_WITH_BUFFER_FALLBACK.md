# CR-150 – Ghép cặp rack (swap) ưu tiên, dự phòng ra buffer: A1/A2↔B1/B2, X1/X2↔E1/E2, X3/X4↔G1/G2

| | |
|---|---|
| **Trạng thái** | `ON_HOLD` – chủ dự án yêu cầu ghi lại để trao đổi sau (2026-12-09). **Chưa duyệt, chưa triển khai, không sửa mã/cấu hình.** |
| **Ngày** | 2026-12-09 |
| **Loại** | Quy trình vận chuyển (Phase 2) + thay đổi engine. Chạm vào quy tắc được bảo vệ CR-073/CR-121 nếu áp cho A3/A4↔D1/D2 |

## 1. Yêu cầu / ý định của chủ dự án (2026-12-08..09)
- Tình huống thực tế: B1/B2 đầy; AGV1 sang B2 lấy rack trống, trong lúc đó A1 có rack đầy nên AGV2 phải đưa rack đầy ra buffer, chờ AGV1 trả vào A2 xong rồi AGV2 mới lấy từ buffer vào B2. Muốn **tự swap** để vận hành tối ưu hơn.
- Các cặp có thể ghép (cả hai chiều): **A1/A2 ↔ B1/B2**, **A3/A4 ↔ D1/D2** (đã có PH2-05/06, CR-073), **X1/X2 ↔ E1/E2**, **X3/X4 ↔ G1/G2**.
- Thứ tự ưu tiên mong muốn: **tại một thời điểm, ghép cặp được thì ghép cặp; không ghép được mới đưa ra buffer**.

## 2. Hiện trạng (đã đọc mã, 2026-12-09)
| # | Nội dung | Hiện trạng |
|---|---|---|
| 1 | Exchange Group | Thuộc tính của quy trình, Admin đặt được (`SetExchangeGroup`); engine ghép hai lệnh cùng nhóm, khác loại rack, đích của lệnh này chứa trạm yêu cầu của lệnh kia; khởi động cùng lúc hoặc không ([RouteEngine.Exchange.cs](../../src/backend/WCS.Application/Routing/RouteEngine.Exchange.cs)) |
| 2 | Hình dạng quy trình ghép cặp | `ProcessValidator` chỉ cho: PickupRequest, **một** bước di chuyển, đích là ứng viên, chọn sau khi lấy, chờ khi chưa đi được. **Không có buffer** trong quy trình ghép cặp |
| 3 | Không có cặp | Lệnh **chờ** (`EXCHANGE_NO_PARTNER`), trừ khi trạm đích đang xin nhận (CR-121: chạy một chiều). Không rút về buffer. Log 2026-12-08: D1 chờ 10 phút |
| 4 | Giới hạn | **Một cuộc swap tại một thời điểm cho toàn hệ thống** (khóa `exchange` chung, `HasOpenExchange`) và cần 2 AMR rảnh (đội xe thật 3 AMR) |
| 5 | Trùng điều kiện kích hoạt | PH2-01 (A1/A2 Pickup Full), PH2-03 (B1/B2 Pickup Empty), PH2-09 (X1/X2 Full), PH2-11 (E1/E2 Empty) trùng với quy trình ghép cặp mới; PH2-13/14 đã một chiều không buffer |
| 6 | Tên trạm | Danh mục mã còn Y1/Y2, Z1/Z2; DB vận hành E1/E2, G1/G2 (CR-073); PQ-20 (E1,E2,G3,G7 hay G1,G2) còn mở |

## 3. Phân tích (kết luận)
- Ba cặp mới **làm được bằng cấu hình** theo kiểu PH2-05/06 (nhóm trao đổi + thay PH2-01/03/09/11), **nhưng**: mất đường ra buffer khi không có cặp (rủi ro trạm bị chặn chờ), một swap toàn hệ thống, trùng trigger phải thay/tắt quy trình cũ, tên trạm chưa thống nhất.
- Thứ tự ưu tiên "ghép cặp trước, buffer sau" **không làm được bằng cấu hình** (mục 2.2-2.3): cần sửa mã.
- Cần **thời gian chờ ghép cặp T giây**: nếu không, lệnh đến trước được xử lý ngay khi chưa có đối tác và bị đưa ra buffer, nên hầu như không bao giờ ghép được.

## 4. Đề xuất (nhãn đề xuất, chưa phải quy tắc nghiệp vụ)
1. Thêm chế độ quy trình **"ưu tiên ghép cặp, cho phép dự phòng"** song song với chế độ hiện tại **"bắt buộc ghép cặp"** (CR-073, giữ nguyên).
2. Chế độ ưu tiên: lệnh chờ tối đa **T giây** (đề xuất 30 s, chỉnh được) để có đối tác; ghép được (đủ rack, chỗ đích, cổng, 2 AMR rảnh) thì ghép ngay; hết T hoặc `EXCHANGE_BUSY` thì chạy đường thường (B → P → M5…) theo CR-079/121. Cả hai chiều (đầy và trống).
3. Cấu hình (sau khi mã sẵn sàng): quy trình ghép cặp mới cho A1/A2↔B1/B2 (thay PH2-01/03), X1/X2↔E1/E2 (thay PH2-09/11), X3/X4↔G1/G2 (thay/ghép PH2-13/14). A3/A4↔D1/D2 giữ **bắt buộc ghép cặp** trừ khi chủ dự án quyết định khác.
4. Triển khai theo giai đoạn: chạy thử **A↔B** vài ca (đo thời gian chờ đối tác, số lần `EXCHANGE_BUSY`, số lần cần Admin), rồi mới mở rộng.
5. Tuỳ chọn tách khóa "một swap" theo nhóm khi đội xe lớn hơn (ngoài phạm vi nếu chưa duyệt).

## 5. Tác động (dự kiến)
| Hạng mục | Tác động |
|---|---|
| Quy tắc được bảo vệ | CR-073/CR-121 giữ nguyên cho PH2-05/06 nếu không đổi; PER_AGV, BP-04, WCS sở hữu tồn kho không đổi |
| Database | Migration: cột chế độ ghép cặp + T trên quy trình (additive) |
| Backend | `BusinessProcess`, `ProcessValidator`, `ProcessAdminService`, `RouteEngine.Exchange.cs` (chờ T rồi rút về đường thường), cấu hình xuất/nhập (`ConfigGroups`) |
| UI | Trường chế độ và T ở trang quy trình, i18n vi/en |
| PLC / RCS | Không đổi giao thức; lưu ý bắt tay hai PLC khác nhau, D-1 (FIFO theo PLC) chưa có |
| Kiểm thử | Hồi quy Cr073, Cr121, Cr079; test mới: ghép được trong T, hết T rút về buffer, EXCHANGE_BUSY rút về buffer, thiếu AMR, lấy hỏng một bên |

## 6. Rủi ro và rollback
- Chờ T làm trạm gửi rack đầy chờ thêm tối đa T giây (PLC có thể có timeout bắt tay).
- AMR giữ rack chờ đối tác lấy xong; lấy hỏng một bên: AMR kia giữ rack chờ Admin (quy tắc CR-073).
- Quy trình sai mã trạm (Y/Z so với E/G) sẽ không ghép được.
- Hàng đợi (Queue scope): lệnh chờ ở đầu hàng có thể chặn yêu cầu khác cùng scope (chưa kiểm chứng).
- Rollback: đặt chế độ về "bắt buộc/không ghép cặp" hoặc xuất bản lại PH2-01/03/09/11; cột mới có giá trị mặc định giữ hành vi cũ.

## 7. Câu hỏi mở (để trao đổi sau)
- Q-1: T bằng bao nhiêu giây (đề xuất 30)?
- Q-2: Áp dụng cho cặp nào: chỉ A↔B trước, hay cả A↔B, X↔E, X↔G? A3/A4↔D1/D2 giữ nguyên hay đổi sang ưu tiên?
- Q-3: Mã Location thật của nhóm E/G/X3/X4 (PQ-20)?
- Q-4: Chấp nhận khóa "một swap toàn hệ thống" (3 AMR), hay cần tách theo nhóm?
- Q-5: Có cần chế độ chỉ-cấu-hình tạm thời (ghép cặp bắt buộc như PH2-05/06, không buffer) làm bước thử không?
