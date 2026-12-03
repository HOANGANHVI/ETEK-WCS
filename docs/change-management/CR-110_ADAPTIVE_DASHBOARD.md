# CR-110 – Trang Tổng quan thích ứng theo dữ liệu

| | |
|---|---|
| **Trạng thái** | `APPROVED` (yêu cầu chủ dự án 2026-12-03: thiết kế lại Dashboard với bố cục thích ứng theo dữ liệu). **Đã triển khai, đã merge vào `main`** (2789527, merge bafb7d6), áp dụng trên máy phát triển 2026-12-03 |
| **Phạm vi** | Chỉ giao diện trang Tổng quan. Không đổi backend, API, database, PLC, RCS, quy tắc nghiệp vụ hay cách tính số liệu |

## Vấn đề

- Lưới cố định 8/4 và 7/5 với `align-items: start`: ô thấp hơn trong cùng hàng để lại khoảng trắng lớn (dưới *Tỷ lệ thành công*, *Mức sử dụng AGV*, *Trạng thái vận hành trực tiếp*).
- Ô không có dữ liệu vẫn giữ nguyên chỗ và hiện khung biểu đồ trống; đang tải, trống và lỗi không được phân biệt rõ cho cả khu vực.

## Cơ chế dùng lại được

- `lib/adaptiveLayout.ts` (hàm thuần): mỗi widget khai báo độ rộng mong muốn (cột / 12), trạng thái dữ liệu (`loading`, `error`, `empty`, `ready`) và cách xử lý khi trống (`hide` / `keep`). `planLayout` xếp các widget hiển thị thành hàng; cột còn trống của một hàng được chia cho các widget trong hàng; widget một mình chiếm cả hàng. Widget ẩn vì trống được trả về để nêu tên.
- `components/AdaptiveGrid.tsx`: dựng lưới theo kế hoạch trên, các panel trong một hàng cao bằng nhau; một dòng gọn nêu các widget đang ẩn; `WidgetState` hiển thị đang tải / lỗi gọn. `styles/adaptive.css`: không có chiều cao cố định; danh sách (`ag-fit`) lấy chiều cao của hàng và cuộn bên trong; dưới 1100 px mỗi widget một dòng.
- Biểu đồ (`charts.tsx`): thêm tham số `width` tùy chọn (mặc định 640 như cũ) để biểu đồ chiếm cả hàng được vẽ rộng hơn mà giữ chiều cao.
- Mọi thứ tính lại ở mỗi lần hiển thị: khi dữ liệu trở lại (sự kiện thời gian thực hoặc tải lại dữ liệu trong trang), widget tự hiện lại, không cần tải lại trang.

## Quy tắc từng widget

| Widget | Có dữ liệu | Không có dữ liệu |
|---|---|---|
| Xu hướng hoàn thành, Tỷ lệ thành công / thất bại | Hiển thị | Ẩn, được nêu tên trong dòng "Chưa có dữ liệu trong …" |
| Thời gian chu kỳ trung bình | Hiển thị | Ẩn, được nêu tên |
| Mức sử dụng AGV | Hiển thị khi có nhiệm vụ kết thúc gán cho AMR / AGV | Ẩn, được nêu tên |
| Cả bốn biểu đồ cùng trống | — | Một ô gọn "Chưa có hoạt động vận hành trong …" |
| Không có dữ liệu vận hành (không nhiệm vụ kết thúc, không việc đang chạy, nhật ký trống) | — | Khung **Bắt đầu vận hành**: trạng thái thật của PLC, RCS, vị trí/tồn kho và lối vào tạo nhiệm vụ |
| Trạng thái vận hành trực tiếp | Luôn hiển thị | Luôn hiển thị |
| Nhật ký hoạt động | Luôn hiển thị, cao bằng ô trạng thái bên cạnh, cuộn bên trong | Trạng thái trống gọn |
| Tổng quan tồn kho | Hiển thị | Trạng thái trống gọn |
| Ô số AGV | Số AMR theo RCS (CR-109) | Phân biệt *chưa nhận dữ liệu RCS* (—), *mất kết nối RCS – số liệu lần cuối*, *không đọc được dữ liệu đội xe* |

Đang tải: một ô tải gọn cho khu vực phân tích (bốn biểu đồ dùng chung một nguồn), không bao giờ hiện "không có dữ liệu". Lỗi API: hộp lỗi kèm nút *Thử lại*; lỗi khi làm mới vẫn giữ dữ liệu cũ kèm cảnh báo.

## Kiểm thử (2026-12-03)

- `npm run adaptive:test`: 19/19 (thuật toán xếp ô: đủ dữ liệu, thiếu từng phần, chỉ còn một widget, không có dữ liệu, đang tải, lỗi, dữ liệu trở lại, chữ VI/EN).
- Trình duyệt trên bản sao dữ liệu (PLC/RCS mô phỏng; phản hồi API chỉ được thay trong trình duyệt kiểm thử): đủ dữ liệu, thiếu biểu đồ, thiếu tồn kho, chỉ còn trạng thái và nhật ký, không có dữ liệu vận hành, đang tải, lỗi API, dữ liệu trở lại không tải lại trang, rộng 1700 / 1280 / 1024 / 390 px, tiếng Anh: tất cả đạt; không có lỗi JavaScript hay lỗi máy chủ.
- Các bộ test giao diện hiện có đều đạt (i18n, dashboard, monitor, fleet, ops, mode, …); build đạt.

## Rủi ro / còn mở

- Trong dữ liệu hiện tại, nhiệm vụ đã kết thúc chưa được gán cho AMR nên *Mức sử dụng AGV* đang ẩn; ô sẽ tự hiện khi có dữ liệu gán xe.
- Khi dữ liệu trở lại, trang cập nhật theo sự kiện thời gian thực (TaskStateChanged / OrderChanged / thay đổi tồn kho); nếu kết nối thời gian thực mất, trang cập nhật ở lần tải dữ liệu kế tiếp.
- Rollback: triển khai lại bản giao diện trước.
