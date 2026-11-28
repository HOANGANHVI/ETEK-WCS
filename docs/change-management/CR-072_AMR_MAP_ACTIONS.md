# CR-072 – Thao tác trên Giám sát AGV

| | |
|---|---|
| **Trạng thái** | `APPROVED, IMPLEMENTED – nhánh feature/cr-072-map-actions, CHƯA MERGE` |
| **Nguồn phê duyệt** | Chủ dự án, 2026-11-28 (bốn nội dung cần sửa) |
| **Migration** | Không |

1. Điểm được chọn: đĩa nhỏ trong suốt; bỏ viền focus đen mặc định của trình duyệt.
2. Bấm AMR mô phỏng hiện bảng thông tin (trước đây không hiện).
3. Bảng điểm có danh sách rack của vị trí WCS ứng với điểm; Admin thêm / sửa / xóa bằng hộp thoại rack sẵn có (CR-040), máy chủ giữ nguyên quy tắc.
4. Nút **Tạo nhiệm vụ** trên Giám sát AGV, dùng hộp thoại của Quản lý nhiệm vụ.

Chỉ frontend; API, database, nghiệp vụ không đổi. Kiểm thử: build, kiểm tra frontend, trình duyệt trên bản sao dữ liệu. Rollback: quay lại bản trước.
