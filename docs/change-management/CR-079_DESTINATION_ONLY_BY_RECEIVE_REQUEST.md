# CR-079 – Chỉ giao rack tới cổng PLC khi trạm yêu cầu nhận

| | |
|---|---|
| **Trạng thái** | `APPROVED, IMPLEMENTED – nhánh feature/cr-079-receive-request, CHƯA MERGE` |
| **Nguồn phê duyệt** | Chủ dự án, 2026-11-29 (yêu cầu và bốn quyết định) |
| **Migration** | `AddStationReceiveRequests` (một bảng mới) |

**Nguyên nhân:** engine chọn đích chỉ theo vị trí bật, còn chỗ theo tồn kho/giữ chỗ, cổng rảnh và PLC online.

**Quyết định:** (1) lệnh đẩy nhận thay yêu cầu của trạm; (2) chưa có đích thì chưa Pick; (3) trạm không có quy trình cấp hàng yêu cầu nhận bằng tín hiệu; (4) lệnh cấp hàng tạo tay cũng là yêu cầu nhận.

Quy tắc: `specification/agv-phase2/PHASE2_PROCESS_FLOWS.md` §0A.0. FIFO, reservation, tồn kho, trạng thái rack, đổi rack PH2-05/06, kết nối PLC/RCS và Write Guard: không đổi. Engine task Phase 1 không đổi.

**Giới hạn:** handshake PLC tại trạm đích chỉ áp dụng khi lệnh mang rack được tạo từ tín hiệu mô phỏng; yêu cầu nhận đã ghi chưa rút lại được; lệnh đầu hàng đợi đang chờ đích vẫn chặn lệnh sau cùng phạm vi; PLC thật chưa tạo yêu cầu (CR-029).

**Kiểm thử:** `Cr079ReceiveRequestTests` và nhóm liên quan (3 test cũ lỗi giống trên main); bản sao dữ liệu với mô phỏng: trạm có yêu cầu, không có yêu cầu, không yêu cầu và đích khác đầy. **Rollback:** `RequireReceiveRequest=false`, hoặc bản trước (bảng mới có thể giữ lại).
