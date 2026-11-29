# CR-078 – Chẩn đoán RCS: không khóa nút gửi

| | |
|---|---|
| **Trạng thái** | `APPROVED, IMPLEMENTED – nhánh feature/cr-078-rcs-diag-send, CHƯA MERGE` |
| **Nguồn phê duyệt** | Chủ dự án, 2026-11-29 ("mở khóa hết đi") |
| **Migration** | Không |

Thay quy tắc CR-032 "request không khớp tài liệu thì không bao giờ gửi".

- Nút **Gửi** chỉ bị giữ khi nội dung không phải JSON hợp lệ hoặc đang gửi.
- Nội dung khác tài liệu (thiếu trường, sai định dạng/giá trị, trường `host`/`url`…) vẫn được gửi đúng như nhập; khác biệt hiện trên màn hình, trong kết quả và trong audit.
- Kết nối RCS chưa cấu hình: bấm gửi trả về `NOT_CONFIGURED` kèm lý do.
- Đặt `Rcs:Diagnostics:EnforceDocumentRules=true` để khôi phục hành vi cũ.

**Giữ nguyên:** chỉ Admin; đích gửi luôn là kết nối RCS đã lưu cộng đường dẫn trong danh mục (nội dung không đổi được đích); giới hạn số request đồng thời; che mật khẩu/token; lịch sử và audit mọi lần gửi.

**Rủi ro:** API loại thay đổi/nguy hiểm (tạo, hủy nhiệm vụ, dừng AMR…) gửi ngay tới RCS thật, không bước xác nhận.

Rollback: bật cấu hình trên hoặc quay lại bản trước.
