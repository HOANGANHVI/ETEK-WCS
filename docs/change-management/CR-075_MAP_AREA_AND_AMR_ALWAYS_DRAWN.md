# CR-075 – Mở rộng vùng bản đồ, luôn vẽ AMR thuộc bản đồ

| | |
|---|---|
| **Trạng thái** | `APPROVED, IMPLEMENTED – nhánh feature/cr-075-map-area, CHƯA MERGE` |
| **Nguồn phê duyệt** | Chủ dự án, 2026-11-29: AMR nằm trong bản đồ phải được thể hiện, vùng bo bản đồ phải mở rộng |
| **Migration** | Không |

Thay quy tắc của CR-065 (không vẽ AMR ở xa vùng bản đồ):
1. Vùng bản đồ = điểm và đường cong của XML **và mọi tọa độ trong Map Data ID của file Excel** (mọi mã bản đồ).
2. mapCode của bản đồ = MapID, MapQRCode, mã Admin thêm **và mọi mã viết trong Map Data ID** (bản đồ hiện hành: CC, TT).
3. AMR có mapCode thuộc bản đồ và có tọa độ **luôn được vẽ**; nếu ngoài khung thì có danh sách, bấm mã để đưa vào giữa màn hình.
4. Điểm chỉ có trong Excel được vẽ bằng vòng tròn rỗng, không có đường, không chọn được.

mapCode khác hoặc thiếu tọa độ: vẫn liệt kê, không vẽ. **Giả định cần kiểm chứng:** các mã bản đồ trong cùng file Excel dùng chung một hệ tọa độ. Mô phỏng AMR vẫn chỉ chạy trên đường của XML. Chỉ frontend; không đổi dữ liệu hay truy vấn RCS.

Kiểm thử: build, `fleet:test`, `i18n:test`, trình duyệt trên bản sao dữ liệu với AMR thử (`reports/cr-075/`). Rollback: quay lại bản trước.
