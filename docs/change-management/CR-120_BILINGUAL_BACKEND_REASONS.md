# CR-120 – Song ngữ cho các câu lý do / diễn giải do backend tạo

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: "Lý do hiện tại trong chi tiết tác vụ: No usable destination - B1: … cho dù chọn ngôn ngữ tiếng việt vẫn ra tiếng anh, hãy rà soát và xử lý các lỗi liên quan tới song ngữ"; "Duyệt CR-120"). **Đã triển khai trên nhánh `feature/cr-120-bilingual-reasons`, chưa merge** |
| **Phạm vi** | Chỉ frontend. Không đổi backend, database, API, PLC, RCS |

## Vấn đề

- Backend lưu lý do của lệnh / chặng, chi tiết sự kiện điều phối, kết quả tín hiệu PLC, ghi chú bước, lỗi kiểm tra quy trình, lỗi cấu hình gửi RCS thật dưới dạng câu tiếng Anh. Giao diện hiện nguyên văn nên khi chọn tiếng Việt vẫn thấy tiếng Anh (ví dụ `No usable destination - B1: the station has not asked to receive a Full rack; …`).
- Nhật ký hệ thống: giá trị null hiện nguyên ô giữ chỗ (`{Endpoint}`, `HTTP {HttpStatus}`, `mã RCS {RcsCode}`); mẫu tiếng Anh còn hậu tố định dạng (`{Endpoint:l}`).
- Lỗi đội AMR (trang AGV, Vận hành, Nhật ký) ghép câu tiếng Anh sau mã đã dịch (`RCS_NOT_CONFIGURED: The RCS connection is not saved…`).

## Giải pháp

- `src/i18n/reasonTemplates.ts`: danh mục mẫu câu tiếng Anh (giá trị = `{}`) → tiếng Việt (`{0}…{n}`). `src/i18n/reasons.ts` `describeReason`: tiếng Anh trả nguyên văn; tiếng Việt đọc từ ngoài vào trong (cả câu đã biết → khóa bước `s1:` → mã lý do / mã vị trí `PORT_HELD:`, `B1:` → danh sách ` - ` → các phần `; `), giá trị trong câu cũng được dịch (Full/Empty, `D1 or D2`). Câu không biết hiện nguyên văn. Mã lý do, mã trạm, mã lệnh giữ nguyên.
- Áp dụng tại: chi tiết lệnh điều phối (lý do, sự kiện, kết quả lệnh RCS), mô phỏng PLC (kết quả tín hiệu, lý do lệnh), bảng điều khiển, kế hoạch RCS (ghi chú, lý do, tín hiệu, ghi PLC), bảng chặng, bảng công việc RCS, cảnh báo hàng đợi, chế độ vận hành, cài đặt chạy thật (danh sách vấn đề); lịch sử tác vụ không có mã (`describeHistory`) cũng đi qua `describeReason`. Câu gốc vẫn xem được ở tooltip.
- Lỗi đội AMR: `describeFleetError` – mã đã biết hiện bằng chữ kèm mã, câu tiếng Anh chỉ ở tooltip; mã chưa biết hiện mã, câu ở tooltip.
- Nhật ký: giá trị null / rỗng hiện `—`; bỏ hậu tố định dạng; `ErrorMessage`, `Reason` được dịch khi biết.
- Kiểm soát: `scripts/reason-templates.mjs` trích các câu hiển thị từ các file backend liên quan (Routing, RealDispatchOptions, RuntimeSettingsService); `npm run i18n:check` (mục 3h) báo lỗi khi một câu backend mới chưa có mẫu tiếng Việt hoặc số ô giữ chỗ không khớp.
- Văn bản trích nguyên từ tài liệu nguồn (mô tả tín hiệu IO map, mô tả API Hikrobot) giữ tiếng Anh như tài liệu.

## Kiểm thử

- `scripts/reasons-smoke.ts` (18): câu lý do PH2-01 đã báo, EXCHANGE_NO_PARTNER, PORT_HELD, SCOPE_UNDETERMINED, giá trị lồng, câu không biết, lỗi cấu hình RCS thật, lỗi đội AMR, ô giữ chỗ null (vi/en), tiếng Anh giữ nguyên.
- `tsc -b`, `npm run i18n:check` (268+ mẫu), toàn bộ smoke i18n/dashboard/preferences/monitor/plc-write/plc-monitor/fleet/adaptive/transfer/model-admin/ops/mode đạt; eslint chỉ còn lỗi nền ở `ExecutionTimeline.tsx`; `vite build` đạt.

## Rủi ro / rollback

- Câu backend mới không có mẫu sẽ hiện tiếng Anh cho tới khi thêm mẫu (i18n:check chặn trong CI).
- Rollback: revert commit (chỉ frontend).
