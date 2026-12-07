/** CR-139: real screenshots of the screens the advice talks about (taken for the user guide; personal data and addresses are masked in the pictures). The numbers (1)(2)(3) in a picture are explained in its caption. */
export interface SupportImage { src: string; caption: string }

export const SUPPORT_IMAGES: Record<string, SupportImage> = {
  '01-login': { src: '/support-images/01-login.png', caption: "Màn hình đăng nhập. (1) Ô Tên đăng nhập; (2) ô Mật khẩu; (3) nút Hiện để xem mật khẩu đang gõ; (4) nút Đăng nhập (chỉ sáng lên khi đã nhập đủ hai ô); (5) nút VI / EN đổi ngôn ngữ." },
  '02-dashboard': { src: '/support-images/02-dashboard.png', caption: "Trang Tổng quan. (1) Bộ chọn khoảng thời gian Hôm nay / 7 ngày / 30 ngày; (2) khối ĐỘI AGV: tổng số AGV, đang hoạt động, đang chờ, nhiệm vụ đang thực hiện; (3) khối HIỆU SUẤT VẬN HÀNH: nhiệm vụ hoàn thành, tỷ lệ lỗi, chu kỳ trung bình, số rack trong kho; (4) khối Trạng thái vận hành trực tiếp: backend, cơ sở dữ liệu, PLC, RCS, kênh thời gian thực; (5) Nhật ký hoạt động gần nhất." },
  '04-agv-monitor': { src: '/support-images/04-agv-monitor.png', caption: "Bản đồ Monitor AMR. (1) Nút Tạo nhiệm vụ; (2) tiêu đề Monitor AMR – bản đồ (tên bản đồ đang dùng); (3) cảnh báo \"Quy đổi tọa độ chưa xác nhận\" – vị trí và hướng AMR trên bản đồ có thể lệch; (4) công tắc Hiện tên điểm; (5) nút Vừa khung đưa toàn bộ bản đồ vào khung nhìn; (6) Chọn điểm để ẩn để làm gọn bản đồ." },
  '05-agv-fleet-and-tasks': { src: '/support-images/05-agv-fleet-and-tasks.png', caption: "Đội AMR và nhiệm vụ gần đây. (1) Đội AMR do RCS báo (trong ảnh: chưa nhận được dữ liệu vì RCS không trả lời kịp); (2) Nhiệm vụ gần đây theo AMR: mỗi dòng gồm công việc WCS, quy trình, tuyến (ví dụ E1 → E2), AMR, mã nhiệm vụ trên RCS, trạng thái với RCS, trạng thái WCS, thời điểm gửi và cập nhật." },
  '06-tasks': { src: '/support-images/06-tasks.png', caption: "Quản lý nhiệm vụ. (1) Tab Quản lý nhiệm vụ; (2) nút Tạo nhiệm vụ; (3) Nhiệm vụ theo trạng thái (biểu đồ thống kê); (4) Danh sách nhiệm vụ; (5) Tất cả yêu cầu vận chuyển (các yêu cầu từ trạm, kể cả chưa thành nhiệm vụ)." },
  '06b-tasks-history': { src: '/support-images/06b-tasks-history.png', caption: "Tab Lịch sử với bộ lọc. (1) Lịch sử; (2) Cần đối soát; (3) lọc theo AGV; (4) lọc theo loại; (5) lọc theo trạng thái." },
  '07-task-create-dialog': { src: '/support-images/07-task-create-dialog.png', caption: "Hộp thoại \"Tạo nhiệm vụ mới\". (1) Tiêu đề; (2) Quy trình – chỉ liệt kê quy trình đã được phê duyệt triển khai; (3) Trạm yêu cầu – chỉ chọn được sau khi chọn quy trình; hệ thống tự chọn AGV, rack nguồn và vị trí đích theo quy trình; (4) Bỏ qua; (5) Tạo nhiệm vụ (mờ cho tới khi chọn đủ)." },
  '08-routing': { src: '/support-images/08-routing.png', caption: "Điều phối đa chặng. (1) Tiêu đề; (2) nút Khởi tạo Transport Task; (3) tab Giao dịch tại cổng: nơi xem các giao dịch đang giữ trạm." },
  '09-operations': { src: '/support-images/09-operations.png', caption: "Bảng vận hành. (1) Chế độ vận hành (trong ảnh: AGV thật (Real), kèm người đổi và thời điểm); (2) Kết nối và điều kiện vận hành: chế độ tích hợp, nguồn danh sách xe, kết nối RCS, server cho phép gửi nhiệm vụ, lần truy vấn gần nhất, số lần lỗi liên tiếp, lỗi gần nhất và danh sách điều kiện đang chặn việc tạo yêu cầu; (3) Bảng trạm PLC: từng trạm với PLC phụ trách, trạng thái (ví dụ Rảnh) và các tín hiệu yêu cầu/sẵn sàng/hoàn tất." },
  '10-inventory': { src: '/support-images/10-inventory.png', caption: "Vị trí và tồn kho. (1) Rack theo trạng thái: số rack WCS đang quản lý và biểu đồ; (2) Sơ đồ vị trí: các ô theo nhóm (máy cấp CNC, máy QC, buffer, QC thủ công…); (3) chú giải Rack đầy / Rack rỗng / Đang được giữ chỗ / Vị trí trống / Chưa xác định." },
  '27-plc-overview': { src: '/support-images/27-plc-overview.png', caption: "Tổng quan giám sát PLC. (1) Tab Tổng quan giám sát; (2) tab Giám sát I/O; (3) tab Nhật ký giao tiếp; (4) khối Kết nối PLC (số PLC theo trạng thái); (5) khối Cấu hình Station (số trạm đủ/thiếu địa chỉ IO)." },
  '29-plc-comm-log': { src: '/support-images/29-plc-comm-log.png', caption: "Nhật ký giao tiếp PLC. (1) Tab Nhật ký giao tiếp; bên phải là hai bộ lọc Tất cả PLC và mức độ (Mọi mức)." },
  '12-rcs-plans': { src: '/support-images/12-rcs-plans.png', caption: "Quy trình RCS theo PLC. (1) Cần xử lý: các bước cần người vận hành can thiệp (trong ảnh: 0); (2) Cấu hình dùng chung: chế độ Trigger thủ công và mẫu Task trên RCS; (3) bảng Quy trình với các cột Chạy RCS, PLC thật, Cố định AMR, Mã AMR cố định." },
  '13-plc-connections': { src: '/support-images/13-plc-connections.png', caption: "Cấu hình PLC → Kết nối PLC. (1) Tab Kết nối PLC; (2) tab Cấu hình địa chỉ IO; (3) tab Mô phỏng PLC; (4) mục HEARTBEAT (HEARTBIT) với công tắc \"WCS gửi HeartBit cho PLC này\"; (5) Sửa cấu hình; (6) Kiểm tra kết nối." },
  '14-plc-io-mapping': { src: '/support-images/14-plc-io-mapping.png', caption: "Cấu hình địa chỉ IO. (1) Bộ lọc (PLC, Trạm); (2) Trạng thái cấu hình (Cần thiết lập / Đã nhập địa chỉ / Đã xác nhận bởi kỹ sư PLC); (3) ô Tìm tên tín hiệu; (4) Kiểm tra xung đột địa chỉ (chọn một PLC)." },
  '16c-config-map': { src: '/support-images/16c-config-map.png', caption: "Bản đồ RCS. (1) Nạp bản đồ RCS (tệp bản đồ và tệp Excel định danh, nút Đối chiếu hai file); (2) Bản đồ đang dùng (mã, tên, số điểm/đường nối, tệp, thời điểm nạp); (3) Dữ liệu định danh đang dùng (số điểm ghép được/không ghép); (4) Quy đổi tọa độ và mã bản đồ; (5) Lưu cấu hình bản đồ." },
  '22-system-log': { src: '/support-images/22-system-log.png', caption: "Nhật ký hệ thống. (1) Tiêu đề; (2) Làm mới; (3) tổng số log và phân loại theo mức Thông tin / Cảnh báo / Lỗi / Nghiêm trọng; (4) Theo nhóm: Hệ thống, PLC, Cơ sở dữ liệu, Triển khai, RCS / AGV, Bảo mật / Thao tác. Ảnh được cắt phần dưới để không lộ nội dung lỗi kỹ thuật chi tiết." },
  '25-trace': { src: '/support-images/25-trace.png', caption: "Truy vết. (1) Ô Tìm lịch sử; (2) nút Tìm." },
}

/** Which pictures illustrate which advice (by advice id): where on the screen to look. */
export const ADVICE_IMAGES: Record<string, string[]> = {
  'rcs-disconnected': ['09-operations', '05-agv-fleet-and-tasks'],
  'rcs-no-amr': ['04-agv-monitor', '09-operations'],
  'plc-link': ['27-plc-overview', '29-plc-comm-log'],
  'plc-config': ['13-plc-connections'],
  'plc-heartbeat': ['13-plc-connections', '14-plc-io-mapping'],
  'amr-battery': ['05-agv-fleet-and-tasks', '04-agv-monitor'],
  'amr-map': ['04-agv-monitor', '16c-config-map'],
  'task-cannot-create': ['07-task-create-dialog', '09-operations'],
  'task-stuck': ['06-tasks', '05-agv-fleet-and-tasks'],
  'task-failed': ['06b-tasks-history', '25-trace'],
  'station-held': ['08-routing', '27-plc-overview'],
  'order-orphan': ['08-routing', '06-tasks'],
  'request-confirm': ['12-rcs-plans'],
  'reconcile': ['06b-tasks-history', '10-inventory'],
  'inventory-mismatch': ['10-inventory'],
  'system-core': ['02-dashboard', '22-system-log'],
  'login': ['01-login'],
  'ui-stale': ['02-dashboard'],
}
