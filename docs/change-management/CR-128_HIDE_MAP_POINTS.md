# CR-128 – Chọn và ẩn điểm trên bản đồ Monitor AMR

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-04: "Monitor AMR – bản đồ nên có tính năng chọn các điểm và xóa đi, nó đang có các điểm tôi cần xóa"; chọn: cả hai loại điểm, ẩn và khôi phục được, chỉ Admin; "Duyệt CR-128"). **Đã triển khai, merge vào main (373d2ac)** |

## Thay đổi

- Monitor AMR – bản đồ (Admin): nút **Chọn điểm để ẩn** bật chế độ chọn. Bấm vào điểm để chọn / bỏ chọn, hoặc kéo khung để chọn nhiều điểm (trong chế độ chọn, kéo chuột vẽ khung thay vì kéo bản đồ). Nút **Ẩn N điểm** có hộp xác nhận.
- Áp dụng cho cả hai loại: điểm đường của file XML (khóa: id điểm + tọa độ) và điểm chỉ có trong file Excel (khóa: Map Data ID).
- "Xóa" = **ẩn trên bản đồ WCS**: điểm ẩn không được vẽ, kèm đường nối và dòng Excel của nó. File bản đồ đã nhập, RCS, AMR, bộ mô phỏng, lệnh, PLC và tồn kho không bị thay đổi.
- **Quy tắc an toàn:** điểm đang liên kết với một vị trí WCS thì bị từ chối (bỏ liên kết trước rồi ẩn). Hộp kết quả liệt kê điểm bị từ chối và lý do (LINKED / NOT_FOUND / HAS_ROAD).
- Danh sách **Điểm đã ẩn (N)** dưới bản đồ, có **Hiện lại** từng điểm và **Hiện lại tất cả**. Người không phải Admin chỉ thấy số điểm đã ẩn.
- Nhập lại cùng bản đồ (cùng MapID) thì danh sách vẫn giữ. Điểm đường đã đổi tọa độ thì không còn bị ẩn, và được đánh dấu "không còn trên bản đồ" cho tới khi Admin hiện lại.
- Nút "Vừa khung" chỉ tính các điểm đang hiện. Tọa độ vẽ vẫn là tọa độ của cả bản đồ, nên khi ẩn điểm thì các điểm khác không bị dời chỗ.
- API mới (Admin): `POST /api/config/rcs-map/hidden` (audit `RCS_MAP_POINTS_HIDE`), `POST /api/config/rcs-map/hidden/show` (audit `RCS_MAP_POINTS_SHOW`). `GET /api/rcs-map` trả thêm `hidden`. Lỗi `RCS_MAP_HIDE_EMPTY`, `RCS_MAP_HIDE_TOO_MANY` (tối đa 5000 điểm mỗi lần); dùng lại `RCS_MAP_CHANGED`.
- **Migration** `AddRcsMapHiddenPoints`: thêm một bảng mới `rcs_map_hidden_points` (khóa MapId + Kind + Key). Không đổi hay xóa dữ liệu cũ.

## Sửa sau khi dùng thử (2026-12-04)

- Chủ dự án báo: "trên giao diện chưa xóa được các passing point". Nguyên nhân: các passing point nằm sát nhau, vùng bấm của chúng phủ kín đường đi, nên kéo chuột bắt đầu trên một điểm không vẽ được khung chọn. Ngoài ra, vùng bấm của điểm đường còn che điểm chỉ có trong Excel.
- Đã sửa:
  - Trong chế độ chọn, kéo chuột từ bất kỳ chỗ nào (kể cả trên một điểm) đều vẽ khung; bấm mà không kéo là chọn / bỏ chọn điểm dưới con trỏ.
  - Trong chế độ chọn, điểm chỉ có trong Excel được vẽ trên điểm đường.
  - Có thêm nút "Chọn tất cả theo loại" (ví dụ Passing Point (N)), gồm cả điểm đường và điểm Excel của loại đó.
- Không đổi backend, API hay database.

## Kiểm thử

- Mới: `Cr128HideMapPointsTests`. Bao gồm: ẩn điểm đường và điểm Excel; từ chối điểm có liên kết, điểm không tồn tại và Map Data ID của điểm có đường; ẩn lại một điểm đã ẩn không đổi gì; bản đồ đã đổi thì báo RCS_MAP_CHANGED; nhập lại bản đồ vẫn giữ danh sách, điểm dời chỗ được đánh dấu "không còn"; hiện lại từng điểm và tất cả; Operator bị 403.
- Hồi quy bản đồ: Cr066 / RcsMap: 12/12.
- Frontend: `fleet:test` có thêm 5 kiểm tra CR-128 (lọc điểm, đường, dòng Excel, khung vừa màn hình). i18n:check, tsc, smoke và vite build đạt; eslint = baseline.

## Rủi ro / rollback

- Chỉ ảnh hưởng phần vẽ của WCS: điểm ẩn vẫn có trong file bản đồ và RCS / bộ mô phỏng vẫn dùng như cũ.
- Rollback: revert commit. Bảng mới có thể để nguyên, hoặc xóa bằng migration Down.
