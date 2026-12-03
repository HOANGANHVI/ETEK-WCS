# CR-111 – Trang Tổng quan gọn, không giãn

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: sau CR-110 nhiều nội dung bị giãn, thông tin ít mà chiếm vùng lớn). **Đã triển khai, đã merge vào `main`** (97d76c4, merge 30751f3), áp dụng trên máy phát triển 2026-12-03 |
| **Phạm vi** | Chỉ giao diện trang Tổng quan (tiếp theo CR-110). Không đổi backend, API, database, PLC, RCS hay cách tính số liệu |

## Nguyên nhân

1. Biểu đồ vẽ theo khung cố định 640 × 230 rồi phóng theo chiều ngang: ô càng rộng biểu đồ càng cao (khoảng 380 px ở màn hình 1920), kéo ô bên cạnh cao theo.
2. Một biểu đồ còn lại một mình (ví dụ *Thời gian chu kỳ* khi *Mức sử dụng AGV* bị ẩn) chiếm cả hàng.
3. Tồn kho: 6 ô số liệu lớn chia 3 cột × 2 hàng và danh sách vị trí chỉ 2 cột với thanh rất dài.

## Thay đổi

- `components/charts.tsx`: biểu đồ cột và đường đo chiều rộng thật của khung (`ResizeObserver`) và vẽ theo đúng số pixel: cao cố định 210 px ở mọi độ rộng. Tham số `width` vẫn dùng được.
- `lib/adaptiveLayout.ts`: thêm `minSpan` (độ rộng tối thiểu còn đọc tốt). Ô bị lẻ một mình trong hàng được gộp vào hàng trước (hoặc sau) nếu tổng độ rộng tối thiểu vừa 12 cột; ô không khai báo `minSpan` giữ hành vi cũ.
- Trang Tổng quan: độ rộng tối thiểu Xu hướng 5, Tỷ lệ 3, Chu kỳ 4, Mức sử dụng AGV 3; bỏ cách vẽ biểu đồ rộng của CR-110. Tồn kho: 6 số liệu trên một hàng, danh sách vị trí nhiều cột theo chỗ trống (`.dash-stock`).
- Kết quả với dữ liệu hiện tại ở 1920 px: ba biểu đồ chung một hàng (cao khoảng 355 px), tồn kho khoảng 255 px (trước khoảng 550 px); phần nội dung chính ngắn đi khoảng 900 px.

## Kiểm thử (2026-12-03)

- `npm run adaptive:test` 22/22 (thêm: gộp ô lẻ vào hàng trước / sau, ô không có `minSpan` không bị ép, mọi tổ hợp vẫn đủ 12 cột).
- Trình duyệt trên bản sao dữ liệu (PLC/RCS mô phỏng, phản hồi API chỉ thay trong trình duyệt kiểm thử): đủ dữ liệu, thiếu biểu đồ, thiếu tồn kho, chỉ còn trạng thái và nhật ký, không có dữ liệu vận hành, đang tải, lỗi API, dữ liệu trở lại, rộng 1920 / 1440 / 1280 / 1024 / 390 px, tiếng Anh: tất cả đạt; không có lỗi JavaScript hay máy chủ.
- Các bộ test giao diện hiện có đều đạt; build đạt. Lint: còn 1 lỗi có sẵn trên `main` (`ExecutionTimeline.tsx`), không liên quan.

## Rủi ro / rollback

- Ở 1100–1440 px ô *Tỷ lệ* hẹp nên chú thích nằm dưới vòng tròn (ô cao hơn một chút).
- Rollback: triển khai lại bản giao diện trước (CR-110).
