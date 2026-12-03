# CR-117 – Bản demo không còn các luồng BP (chỉ để xem)

| | |
|---|---|
| **Trạng thái** | `APPROVED` (chủ dự án 2026-12-03: bỏ BP khỏi bản demo, demo chỉ để xem). **Đã triển khai và merge vào `main` 2026-12-03 (merge 5d417f1, commit a57a7f8)** |
| **Phạm vi** | Chỉ bản demo (`VITE_DEMO_MODE=true`, `npm run build:demo`): thư mục `src/demo/` và bản dịch của demo. Không đụng bản chạy thật, backend, file PH2 |

## Thay đổi

- `demo/engine.ts`: xóa định nghĩa 5 luồng BP (`DEMO_FLOWS` rỗng), 4 tác vụ BP tạo sẵn khi khởi động và hàm chạy kịch bản. Tạo / sửa tác vụ trong demo trả `LEGACY_FLOWS_RETIRED`. Tồn kho, AGV và vị trí mẫu giữ nguyên.
- `demo/DemoDock.tsx`: xóa 6 nút kịch bản BP-01…BP-06. Các nút Bắt đầu / Chạy từng bước / Khởi tạo lại, tồn kho và sự cố giữ nguyên.
- `i18n/messages/demo.ts`: xóa 14 khóa dịch của các kịch bản; lời giới thiệu và ghi chú nói rõ demo chỉ để xem.

## Kiểm thử (2026-12-03)

- tsc, i18n:check, i18n-smoke 76, bộ test dashboard / ops / mode, build và build:demo đạt. Lint: 1 lỗi có sẵn trên `main`.
- Trình duyệt (bản build demo, đăng nhập qua backend trên bản sao dữ liệu), 7/7 đạt: thanh demo không còn kịch bản BP; trang Nhiệm vụ, hộp thoại Tạo nhiệm vụ và trang Cấu hình không còn BP; trang Tồn kho vẫn có rack mẫu; không có lỗi JavaScript.

## Rủi ro / rollback

- Bản demo không còn chạy được tác vụ nào (demo không mô phỏng quy trình PH2). Rollback: revert commit.
