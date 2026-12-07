# CR-142 – Cảm biến có/không rack tại Buffer P1–P4 để đối chiếu tồn kho

| | |
|---|---|
| **Trạng thái** | `APPROVED` ngày 2026-12-07 theo 8 quyết định của chủ dự án (mục 8); đã triển khai trong working tree, chưa commit |
| **Ngày** | 2026-12-07 |
| **Yêu cầu gốc** | Buffer P1–P4 có 4 bit trạng thái: M9323, M9322, M9321, M9320 (0 = không có rack, 1 = có rack), dùng để phát hiện OP tự di chuyển rack bằng tay. Ngoài tồn kho nội bộ của WCS còn có tín hiệu cảm biến để đối chiếu. Mỗi buffer chỉ chứa 1 rack (trống hoặc đầy); tồn kho phải lưu trạng thái trống/đầy; cảm biến chỉ bổ sung thông tin. |
| **Loại** | Chức năng mới (đọc PLC), bổ sung. Không đổi luồng vận chuyển hiện có |

## 1. Phát biểu mới / thay đổi (trích đúng)
1. 4 bit cảm biến: `M9323, M9322, M9321, M9320` = trạng thái buffer, 0 = không rack, 1 = có rack.
2. Mục đích: phòng việc OP di chuyển rack bằng tay đi chỗ khác.
3. Buffer có **đúng 1 vị trí**: trống hoặc đầy. Tồn kho (WCS) vẫn là nguồn chính; cảm biến chỉ hỗ trợ đối chiếu.

## 2. Xung đột / điểm chưa rõ (cần chủ dự án quyết định, KHÔNG tự chọn)
| # | Nội dung | Ghi chú |
|---|---|---|
| C-1 | Đặc tả hiện nay (`PHASE2_RACK_BUFFER_QUEUE_RULES.md` §3, QĐ D-07): Buffer P1–P4 là **WCS-managed, không handshake PLC**. Yêu cầu mới thêm **đọc** tín hiệu PLC cho buffer. | Cần xác nhận: chỉ ĐỌC, không handshake, không ghi PLC. Sửa D-07 qua CR này. |
| C-2 | **Ánh xạ bit → buffer chưa nói rõ.** Thứ tự đưa ra "P1,P2,P3,P4" và "M9323,M9322,M9321,M9320" có thể là P1=M9323 … P4=M9320 (theo thứ tự liệt kê) hoặc ngược lại. | Không suy đoán. Đề nghị: P1=M9323, P2=M9322, P3=M9321, P4=M9320, chờ xác nhận. |
| C-3 | **PLC nào chứa các bit này** (PLC-01…04)? "M" là bộ nhớ nội, không phải X/Y. Không nêu PLC, kiểu thiết bị (M bit đơn hay word) hay cách đọc. | Cần PLC ID, thiết bị đọc, và xác nhận của kỹ sư PLC (CLAUDE.md §7.5, §7.9). |
| C-4 | Địa chỉ không có trong `AGV_PLC Interface_List_22_11_2026.xlsx` (IO map duy nhất, §7.9). Thêm điểm IO mới là đổi tài liệu giao diện được kiểm soát. | Cần phiên bản workbook mới được duyệt, hoặc ngoại lệ ghi rõ trong CR. |
| C-5 | **Khi lệch thì làm gì?** Tồn kho nói "có rack" mà cảm biến = 0 (rack bị lấy đi), hoặc tồn kho "trống" mà cảm biến = 1 (rack lạ). | Đề xuất mặc định: **chỉ cảnh báo + chặn dùng buffer đó + chờ Admin**; không tự sửa tồn kho (WCS sở hữu tồn kho). Cần duyệt. |
| C-6 | Trong lúc AMR đang pick/drop tại buffer, cảm biến đổi trạng thái là bình thường. | Đề xuất: bỏ qua đối chiếu khi buffer có giao dịch/reservation đang chạy; có thời gian ổn định (debounce) lấy từ cấu hình. Giá trị cần quyết định. |
| C-7 | Giá trị khi PLC mất kết nối hoặc đọc lỗi. | Đề xuất: "không xác định", KHÔNG coi là 0 hoặc 1, không chặn buffer chỉ vì mất kết nối. |
| C-8 | Cảm biến có dùng để **quyết định** chọn buffer (ví dụ coi buffer có cảm biến=1 là đầy) hay chỉ để đối chiếu/cảnh báo? | Yêu cầu nói "hỗ trợ thêm thông tin" → đề xuất chỉ đối chiếu, không điều khiển. |

## 3. Hành vi đề xuất (sau khi duyệt, theo mặc định trên)
- Mỗi buffer P1–P4 có điểm đọc cảm biến (có/không/không xác định), cấu hình được, không hard-code địa chỉ.
- Giao diện tồn kho/sơ đồ: hiện trạng thái tồn kho (trống/đầy) và trạng thái cảm biến cạnh nhau; lệch thì gắn cờ "Lệch cảm biến".
- Khi lệch ổn định quá ngưỡng: ghi sự kiện (system log/audit), hiện cảnh báo trên trang Hỗ trợ vận hành (CR-139), buffer vào trạng thái "cần đối soát" để Admin xử lý (dùng cơ chế đối soát hiện có nếu phù hợp).
- Không sửa tồn kho tự động, không ghi PLC, không đổi luồng PH2-*.

## 4. Tác động (dự kiến)
| Hạng mục | Tác động |
|---|---|
| Database | Có thể cần migration nhỏ: điểm IO cho 4 cảm biến và/hoặc cột trạng thái cảm biến. Chưa chốt cho tới khi C-2/C-3 rõ. |
| API | Thêm trường trạng thái cảm biến vào dữ liệu tồn kho/vị trí (thêm, không phá API cũ). |
| PLC | Thêm 4 điểm **chỉ đọc**; theo §7.5 bắt đầu bằng đọc; không có ghi mới. Cần xác nhận kỹ sư PLC. |
| RCS | Không. |
| Backend | Bộ đọc cảm biến theo PLC hiện có; bộ so sánh tồn kho–cảm biến (thuần, có test). |
| Frontend | Cột/nhãn cảm biến ở trang Tồn kho; cảnh báo lệch; mục mới ở Hỗ trợ vận hành. |
| Đặc tả/tài liệu | Sửa D-07 và §3 của `PHASE2_RACK_BUFFER_QUEUE_RULES.md`; IO map; CHANGELOG, Impact Matrix, Traceability. |
| Kiểm thử | Đối chiếu khớp/lệch cả hai chiều; trạng thái không xác định; trong lúc có giao dịch; lệch có ổn định; hồi quy PH2-* và tồn kho. |

## 5. Quy tắc được bảo vệ
Không đổi: PER_AGV, BP-04, WCS sở hữu tồn kho (cảm biến chỉ đối chiếu), CR-073/121, FIFO tắt (CR-138), HeartBit. Không ghi PLC.

## 6. Rủi ro và rollback
- Ánh xạ bit sai → cảnh báo sai buffer (rủi ro chính; hạn chế bằng C-2/C-3 xác nhận và thử đọc-chỉ trước).
- Cảm biến nhiễu → cảnh báo giả (debounce, bỏ qua khi có giao dịch).
- Rollback: cờ cấu hình tắt tính năng; không có dữ liệu cần hoàn tác nếu chỉ thêm điểm đọc.

## 7. Điều cần chủ dự án quyết định
1. Ánh xạ P1..P4 ↔ M9323..M9320 (C-2) và PLC chứa chúng (C-3).
2. Cho phép thêm điểm IO ngoài workbook 22/11 (C-4) và sửa D-07 (C-1).
3. Hành vi khi lệch (C-5), thời gian ổn định (C-6), xử lý mất kết nối (C-7), chỉ đối chiếu hay điều khiển (C-8).

## 8. Quyết định của chủ dự án (2026-12-07) và kết quả

1. Ánh xạ mặc định P1=M9323, P2=M9322, P3=M9321, P4=M9320; cấu hình được.
2. PLC nào cũng có thể chứa các bit này; chọn PLC và bit ở mục "Buffer" của trang cấu hình IO PLC.
3. Khi lệch: thông báo và lưu **lịch sử yêu cầu đối soát** (không tự sửa tồn kho). Đề xuất kèm theo, đã triển khai: buffer chuyển sang "cần đối soát" (`BufferSensor:BlockOnMismatch`, mặc định bật) cho tới khi Admin đóng yêu cầu.
4. Bỏ qua đối chiếu khi buffer đang có lệnh/giữ chỗ chạy; thời gian ổn định 10 giây (`BufferSensor:StableSeconds`, giá trị kỹ thuật do tôi đề xuất).
5. PLC mất kết nối: cảm biến "không xác định", đọc lại sau khi nối lại; không xoá tồn kho.
6. Cảm biến chỉ đối chiếu; chọn buffer vẫn theo tồn kho (còn thông tin rack đầy/rỗng).
7. Sửa QĐ D-07: Buffer P1–P4 vẫn WCS-managed, không handshake PLC; thêm **đọc** bit cảm biến.
8. Workbook IO map 22/11 giữ nguyên; địa chỉ buffer là cấu hình ngoài workbook, chỉ đọc.

**Kết quả:** migration AddBufferSensors (2 bảng, cộng thêm); 13 test mới (Cr142) đạt; chạy cùng Cr086 đạt 64/64. Chưa thử với PLC thật: bit M9320–M9323 chỉ được thử bằng simulator. Khi bật REAL_READ_ONLY cần kỹ sư PLC xác nhận PLC chứa bit và cách đọc M-bit trước khi bật cảm biến.
