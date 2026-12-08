# CR-148 – Nút "Dừng nhận yêu cầu" ở Nhiệm vụ & lệnh

| | |
|---|---|
| **Trạng thái** | `APPROVED` (phương án A) và `IMPLEMENTED` 2026-12-08; chưa deploy. Xem mục 8 |
| **Ngày** | 2026-12-08 |
| **Loại** | Vận hành. **Chạm vào điểm vào của việc tạo task** nên cần duyệt rõ ràng |

## 1. Yêu cầu (chủ dự án, 2026-12-08)
Thêm nút **dừng nhận yêu cầu** ở trang **Nhiệm vụ & lệnh**: các yêu cầu đang chạy dở được xử lý tiếp cho xong, còn các **yêu cầu vận chuyển mới** thì không được tạo nữa.

## 2. Hiện trạng (đã đọc mã)
Đã có sẵn cơ chế **Maintenance** (CR-026, bảng `system_maintenance`, cờ một dòng) làm đúng ý này ở tầng mã:
| Điểm vào | Hành vi khi Maintenance bật |
|---|---|
| `PlcRequestService.HandleRequestAsync` | Yêu cầu PLC **mới** bị từ chối `SYSTEM_MAINTENANCE` trước khi ghi nhận (không tạo Station Transaction); Request_ID lặp vẫn trả lời idempotent |
| `RouteEngine.StartAsync` (RouteEngine.cs:86) | Không tạo Order mới |
| `RouteEngine` (265, 741) | Chặng đầu (Sequence 1) của đơn chưa bắt đầu không gửi AGV; **các chặng sau của đơn đang chạy vẫn chạy** |
| `TaskOrchestrator` (100, 138, 221, 259, 342), `StationRequestProcessor` | Không tạo / không gửi task Phase 1 mới; yêu cầu trạm ở lại Pending |
| Không bị chặn | Chặng sau của đơn đang chạy, tín hiệu, huỷ, đối soát |

Hạn chế của hiện trạng:
1. Công tắc chỉ nằm ở trang **Chuyển cấu hình** (`ConfigTransferPage`), dành cho nhập/xuất cấu hình; banner hiện cho mọi người.
2. Cờ này còn **gắn với nhập cấu hình** (Apply yêu cầu Maintenance bật và không còn việc đang chạy). Nếu dùng chung một cờ cho cả hai mục đích thì người này tắt có thể làm hỏng việc của người kia.
3. Tác dụng phụ PLC (đã ghi ở CR-026): trạm gửi yêu cầu mới sẽ **không được xác nhận**, nên bắt tay PLC có timeout có thể quá hạn phía PLC. Không đổi giao thức PLC.

## 3. Đề xuất (nhãn đề xuất, chưa phải quy tắc nghiệp vụ)
**Phương án A (khuyến nghị): dùng lại cờ Maintenance, chỉ thêm nút + nhãn ở Nhiệm vụ & lệnh.**
- Nút Admin "Dừng nhận yêu cầu / Nhận yêu cầu lại" gọi API `/api/system/maintenance` có sẵn (có xác nhận, ghi lý do, kiểm toán như hiện tại).
- Banner và trạng thái hiển thị ngay trên trang; hiện số việc đang chạy dở còn lại để người vận hành biết khi nào đã "cạn".
- **Không sửa backend** (không đổi tạo task, PLC, RCS); không migration. Chỉ UI + i18n + test giao diện.
- Nhược điểm: dùng chung cờ với nhập cấu hình (hạn chế 2); trên trang hiện rõ "Đang dừng nhận yêu cầu (Bảo trì)".

**Phương án B: cờ riêng "dừng nhận yêu cầu" tách khỏi Maintenance.**
- Thêm cột/bảng cờ mới (migration), cổng mới ở **toàn bộ các điểm vào ở mục 2** (khoảng 9 chỗ trong luồng tạo task). Tách bạch với nhập cấu hình, nhưng chạm sâu vào đường tạo task, rủi ro cao hơn và cần hồi quy rộng.

## 4. Không đổi
Các yêu cầu đã nhận và đơn đang chạy (chạy tiếp tới khi xong), tín hiệu PLC, huỷ, đối soát, tồn kho, quy trình, giao thức RCS. Phương án A: toàn bộ backend.

## 5. Tác động (dự kiến)
| Hạng mục | A | B |
|---|---|---|
| Quy tắc được bảo vệ | Không đổi | Không đổi |
| Database | Không | Migration (cờ mới) |
| Backend | Không | Cổng mới ở ~9 điểm vào tạo task |
| API | Dùng `/api/system/maintenance` có sẵn | API mới |
| UI | Nút + trạng thái ở Nhiệm vụ & lệnh, i18n vi/en | như A |
| PLC / RCS | Không đổi (lưu ý mục 2.3) | Không đổi (cùng lưu ý) |
| Kiểm thử | Smoke giao diện; hồi quy Cr026 (cổng Maintenance) giữ nguyên | Cr026 mới cho cờ riêng + hồi quy Cr086/PlcSignalHandshake |

## 6. Rủi ro và rollback
- Quên bật lại: banner hiển thị cho mọi người, chỉ Admin bật lại; kiểm toán.
- Yêu cầu trạm bị treo Pending khi dừng (mục 2.3): cần báo trước cho bên PLC/vận hành.
- Rollback: bỏ nút (phương án A không để lại dữ liệu); phương án B cần migration ngược.

## 7. Câu hỏi mở cho chủ dự án
- Q-1: Chọn **phương án A** (dùng lại Maintenance, chỉ thêm nút, không sửa backend) hay **B** (cờ riêng)?
- Q-2: Đơn đã được ghi nhận nhưng **chưa gửi AGV** (chặng đầu chưa chạy) có coi là "đang chạy dở"? Hiện Maintenance **giữ lại** đơn này (không gửi) cho tới khi bật lại. Giữ như vậy, hay cho chạy nốt?
- Q-3: Có chấp nhận tác dụng phụ PLC ở mục 2.3 (trạm yêu cầu mới không được xác nhận trong lúc dừng)?

## 8. Triển khai (2026-12-08)
- Chủ dự án chọn **phương án A**. Q-2 và Q-3 chưa được trả lời riêng: áp dụng như hành vi Maintenance hiện có (giữ đơn chưa gửi AGV; chấp nhận tác dụng phụ PLC, đã ghi trên giao diện).
- Thêm [IntakeSwitch.tsx](../../src/frontend/wcs-web/src/pages/ops/IntakeSwitch.tsx) (khung Admin ở Nhiệm vụ & lệnh, có xác nhận và lý do) và chuỗi i18n `ops.intake*` vi/en. Gọi API Maintenance có sẵn (Admin, kiểm toán). Không sửa backend, không migration.
- Lệch so với mục 3: chưa hiện số việc đang chạy dở (chưa có nguồn đếm gộp Phase 1 + Phase 2).
