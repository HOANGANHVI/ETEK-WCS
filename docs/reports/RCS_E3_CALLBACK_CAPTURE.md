# E3 – Ghi callback thực tế của Task Template 5 bước

| | |
|---|---|
| **Mục đích** | Biết mỗi callback phát ra ở bước nào, lúc nào, trước hay sau `continueTask`. Không gán nghĩa theo tên method |
| **Người thực hiện** | Người vận hành RCS tại hiện trường |
| **WCS** | Không tham gia: không bật Real Mode, không dùng WCS gửi lệnh |
| **Điều kiện an toàn** | Khu vực chạy thử đã được cô lập; có người giám sát AMR và nút dừng; dùng template thử |

## 1. Chuẩn bị

1. Trên máy ghi: `node scripts/rcs-callback-capture.mjs --port 8080`. Dữ liệu lưu ở `%LOCALAPPDATA%\ETEK-WCS\rcs-capture\`, ngoài repository. Mở inbound TCP cho cổng này, đóng lại sau khi thử.
2. Trên RCS, *Application Registration*: một ứng dụng thử trỏ tới máy ghi (IP, cổng, base path `/`).
3. Sao chép template cần thử (không sửa template đang vận hành). Với **từng** Sub Task bật *Notify Third-Party*, chọn ứng dụng thử, đường dẫn `/agvcallback`, đặt method riêng:

| Sub Task | Tên bước đã quan sát | Method khi bắt đầu | Method khi hoàn thành | Trigger |
|---|---|---|---|---|
| 1 | Move AGV | `S1_BEGIN` | `S1_END` | ghi theo template |
| 2 | Not put down the rack | `S2_BEGIN` | `S2_END` | ghi theo template |
| 3 | Transfer rack | `S3_BEGIN` | `S3_END` | ghi theo template |
| 4 | Move back the storage rack | `S4_BEGIN` | `S4_END` | ghi theo template |
| 5 | Move AGV | `S5_BEGIN` | `S5_END` | ghi theo template |

Nếu màn hình không cho đặt đủ hai method cho một bước, hoặc đã có thông báo mặc định của RCS (như `Move`, `applyToAgv`), ghi lại đúng như vậy.

4. Ghi vào máy ghi (gõ rồi Enter): `taskSeq`, bật/tắt *Trigger* và *Loại Trigger* của từng bước. Chụp màn hình cấu hình, export XML template (lưu cùng thư mục capture).

## 2. Chạy

Tạo Task từ màn hình RCS (hoặc công cụ thử API), **không** từ WCS. Ở mỗi lần AMR dừng:

1. Gõ ghi chú: AMR đứng ở đâu, trạng thái bước trên *Sub Task Order*, trạng thái rack, cơ cấu trạm.
2. **Chờ ít nhất 3 phút, chưa gửi `continueTask`.** Ghi lại có callback nào tới trong lúc chờ.
3. Gõ `CONTINUE seq=<n> reqCode=<...>`, rồi gửi `continueTask`. Dán response vào ghi chú.
4. Ghi lúc AMR bắt đầu chạy, lúc nâng rack, lúc hạ rack, lúc rời trạm (quan sát bằng mắt).

Chạy ít nhất 2 lần để xem thứ tự có lặp lại không.

## 3. Bảng kết quả cần điền (mỗi lần chạy)

| Giờ (máy ghi) | Callback / ghi chú | Vị trí | `reqCode` | Bước đang chạy trên RCS | Quan sát thực tế |
|---|---|---|---|---|---|
| | | | | | |

Cần trả lời được:

1. Method "hoàn thành" của một bước tới **trước** hay **sau** hành động vật lý?
2. Bước có Trigger: callback nào tới **trước** khi gửi continue (ứng viên điều kiện trigger)?
3. Callback nào chỉ tới **sau** continue (ứng viên bằng chứng bước đã chạy)?
4. `seq`, `subTaskNum`, `tokenCode` có giá trị không; header nào được gửi; IP nguồn.
5. `taskSeq` dùng số nào cho từng điểm dừng.

## 4. Liên quan E4, E5 (làm riêng, sau E3)

- E4: gửi lại cùng `reqCode` sau khi bước đã chạy; gửi sớm; gửi `taskSeq` đã qua; có và không có `nextPositionCode`. Ghi đúng `code` và `message`.
- E5: `queryTaskStatus` khi đang chờ trigger và với Task ID không tồn tại.
- Trả lời `code` khác `0` hoặc tắt máy ghi một lúc: RCS có gửi lại không, `reqCode` có đổi không (*Sent Message(Other)* → *Reprocess*).

## 5. Sau khi thử

Gửi lại file capture và ảnh cấu hình. **Không đưa vào repository** (có IP nội bộ). Khôi phục đăng ký ứng dụng và firewall.
