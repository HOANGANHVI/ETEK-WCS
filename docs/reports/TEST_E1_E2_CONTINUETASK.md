# Kiểm thử một chuyến: lấy rack tại E1 → thả tại E2 (RCS thật, continueTask thủ công)

| | |
|---|---|
| **Mục đích** | Chạy đúng một chuyến E1 → E2, gửi `continueTask` ở hai điểm dừng, ghi lại thứ tự callback thực tế |
| **Cách gửi** | WCS → *Nhật ký & chẩn đoán* → *Chẩn đoán RCS* → *Thử API* (gửi thẳng tới RCS đã lưu, **không** qua điều phối, không đổi tồn kho) |
| **WCS** | Giữ chế độ **Simulator**. Không tạo lệnh trong WCS cho chuyến này. WCS **không ghi PLC** |
| **Căn cứ** | Một lần thử ngày 29/11 của template `Q1PICKcopy` (E1 → E2, `Completed`, continue `taskSeq` 2 và 4). Ý nghĩa từng callback **chưa được xác nhận** |
| **Chưa kiểm chứng** | Quy trình này chưa được chạy bằng công cụ của WCS |

Trong tài liệu, `<...>` là giá trị tại hiện trường. Không ghi địa chỉ IP, token vào tệp này.

> **Chạy bằng quy trình thật của WCS:** từ CR-083, chuyến E1 → E2 là quy trình `PH2-15` (continueTask theo tín hiệu PLC) – xem `deployment/README.md`, mục *Chạy quy trình PH2-15*. Phần dưới đây dùng cho việc thử thủ công, không qua điều phối.

## Cách nhanh: trang *Chạy thử RCS* (CR-082)

Trang này (menu *Hệ thống*, quyền Admin) làm thay các bước gửi tay ở mục 4 và nhận callback ngay trong WCS, nên **không cần máy ghi callback** (mục 3.3). Cấu hình callback theo `deployment/README.md`, mục *Chạy thử RCS trên máy deploy*. Mục 2, 5, 6, 7 vẫn áp dụng.

Tạo một mẫu chuyến:

| Trường | Giá trị |
|---|---|
| Tên | `E1 → E2` |
| `taskTyp` | `Q1PICKcopy` |
| Đường đi | `<E1>` type `00`, rồi `<E2>` type `00` (xác nhận theo C1) |
| Bước 1 | "Cho vào lấy rack", `taskSeq` `2`, vị trí chờ `E1_1`; việc phải xác nhận: các dòng của **Cổng 1** |
| Bước 2 | "Cho vào thả rack", `taskSeq` `4`, vị trí chờ `E2_1`; việc phải xác nhận: các dòng của **Cổng 2** |

Chạy: chọn mẫu → ghi lý do, tích xác nhận → **Tạo Task trên RCS** → chờ AMR dừng → tích đủ → **Duyệt và gửi continueTask** (hai lần) → **Đọc trạng thái** → đóng chuyến Đạt / Không đạt.

## 1. Người tham gia

| Vai trò | Việc |
|---|---|
| Người gửi lệnh | Gửi API từ WCS, ghi biên bản |
| Người giám sát AMR | Đứng cạnh khu vực, giữ nút dừng khẩn; có quyền dừng bất cứ lúc nào |
| Người phụ trách RCS | Theo dõi *Task Order*, *Sub Task Order*, *Sent Message(Other)* |
| Kỹ sư PLC | Xác nhận cửa / kẹp tại E1, E2 **trước mỗi** `continueTask` |

## 2. Điểm bắt buộc xác nhận trước lần chạy đầu

| # | Cần xác nhận | Cách xác nhận | Giá trị |
|---|---|---|---|
| C1 | `positionCode` và `type` dùng trong `positionCodePath` cho E1, E2 | Xem request mà ứng dụng thử trước đã gửi, hoặc cấu hình template. Bản xuất RCS ghi *Passing Point* `["E1","E2"]`; `type` = `00` **là giả định** | |
| C2 | Template vẫn là 5 Sub Task, bật *Trigger* đúng tại bước 2 và 4 | Mở template trên RCS | |
| C3 | Địa chỉ PLC thật của E1, E2 | IO map 22/11 ghi E1 `D1500`–`D1502`, `D1600`–`D1601`; E2 `D1510`–`D1512`, `D1610`–`D1611`. Log thử trước dùng `D1496`–`D1499`: **mâu thuẫn, kỹ sư PLC quyết định** | |
| C4 | Ứng dụng nào đang nhận callback và **có tự gửi** `continueTask` / ghi PLC không | Nếu có ứng dụng khác tự gửi, **tắt** trước khi thử | |

Thiếu C1, C2 hoặc C4 thì không chạy.

## 3. Chuẩn bị

1. **Khu vực:** cô lập đường đi E1 – E2, không có AMR khác làm việc tại đó.
2. **Rack:** có đúng một rack tại E1; **E2 trống** (kiểm tra bằng mắt và trên RCS).
3. **Máy ghi callback** (máy mà RCS gọi tới được):
   - Chạy `node scripts/rcs-callback-capture.mjs --port 8080` trong thư mục dự án.
   - Mở inbound TCP cổng 8080.
   - Trên RCS, *Application Registration*: ứng dụng thử trỏ tới máy ghi.
   - Trên bản sao template, *Notify Third-Party* của từng bước trỏ tới ứng dụng thử. Nếu đổi được tên method thì đặt riêng từng bước (xem [kịch bản E3](RCS_E3_CALLBACK_CAPTURE.md)).
4. **WCS:** *Cấu hình hệ thống → Kết nối RCS* đúng địa chỉ và cổng RCS; trong *Chẩn đoán RCS* bấm kiểm tra TCP.
5. **Kiểm tra đọc** (không làm AMR di chuyển):

| API | Nội dung | Đạt khi |
|---|---|---|
| `queryAgvStatus` | `{ "mapCode": "<mã map>" }` | `code 0`; AMR dự định dùng đang rảnh, đủ pin |
| `queryPodBerthAndMat` | `{ "positionCode": "<E1>" }` | Rack hiện tại đúng với thực tế |
| `queryPodBerthAndMat` | `{ "positionCode": "<E2>" }` | Không có rack |

## 4. Trình tự

Trong *Thử API*, chọn API, dán nội dung vào ô JSON, xem phần xem trước rồi mới bấm **Gửi tới RCS**. Lệnh được gửi ngay, không hỏi lại. `<NN>` là số lần chạy (01, 02…), dùng chung cho cả chuyến.

### Bước 1 – Tạo Task

`genAgvSchedulingTask`

```json
{
  "reqCode": "E1E2-<NN>-CREATE",
  "taskTyp": "Q1PICKcopy",
  "positionCodePath": [
    { "positionCode": "<E1>", "type": "00" },
    { "positionCode": "<E2>", "type": "00" }
  ]
}
```

Có thể thêm `"agvCode": "<mã AMR>"` để chỉ định AMR.

**Đạt:** `code 0`; trường `data` có Task ID → ghi lại là `<TASK>`. AMR bắt đầu đi tới E1.

### Bước 2 – Chờ AMR dừng trước E1

**Chờ:** callback tại `E1_1` (lần trước: `Move`, `applyToAgv`) và *Sub Task Order* báo đang chờ.

**Chưa gửi gì** cho tới khi đủ cả bốn điều kiện ở **Cổng 1**:

- [ ] AMR đứng yên đúng vị trí chờ trước E1.
- [ ] Rack đúng rack cần lấy đang ở E1.
- [ ] Kỹ sư PLC xác nhận E1 sẵn sàng cho **lấy** (theo IO map: yêu cầu `1` tại `D1600`, PLC trả `1` tại `D1501`; địa chỉ theo C3). Cửa / kẹp đã mở, kiểm tra bằng mắt.
- [ ] Người giám sát đồng ý.

### Bước 3 – continueTask lần 1 (cho AMR vào lấy rack)

`continueTask`

```json
{ "reqCode": "E1E2-<NN>-SEQ2", "taskCode": "<TASK>", "taskSeq": "2" }
```

**Đạt:** `code 0`; AMR vào E1, nâng rack, đi ra. Lần trước có `release` tại `E1_1` sau khoảng 1 phút 16 giây.

Sau khi AMR **đã ra khỏi** E1: kỹ sư PLC thực hiện xác nhận hoàn tất lấy (IO map: `3` tại `D1600`, chờ `2` tại `D1502`).

### Bước 4 – Chờ AMR dừng trước E2

**Chờ:** callback tại `E2_1` (lần trước: `tranfer`, `applyFromAgv`).

**Cổng 2:**

- [ ] AMR mang đúng rack, đứng yên trước E2.
- [ ] E2 **trống**.
- [ ] Kỹ sư PLC xác nhận E2 sẵn sàng cho **thả** (IO map: yêu cầu `4` tại `D1610`, PLC trả `2` tại `D1511`). Cửa / kẹp đã mở.
- [ ] Người giám sát đồng ý.

### Bước 5 – continueTask lần 2 (cho AMR vào thả rack)

```json
{ "reqCode": "E1E2-<NN>-SEQ4", "taskCode": "<TASK>", "taskSeq": "4" }
```

**Đạt:** `code 0`; AMR vào E2, hạ rack, đi ra; có `release` tại `E2_1`.

Sau khi AMR **đã ra khỏi** E2: kỹ sư PLC xác nhận hoàn tất thả (IO map: `6` tại `D1610`, chờ `2` tại `D1512`; giá trị `6` còn chờ kỹ sư PLC xác nhận).

### Bước 6 – Đóng chuyến

`queryTaskStatus`

```json
{ "taskCodes": ["<TASK>"] }
```

**Chuyến đạt khi đủ tất cả:**

- [ ] `taskStatus` = `9` (Completed).
- [ ] Rack đứng đúng tại E2; E1 trống (nhìn bằng mắt).
- [ ] PLC E1 và E2 báo hoàn tất thành công, tín hiệu trở về trạng thái nghỉ.
- [ ] Người giám sát xác nhận không có va chạm, cảnh báo.

Chỉ một mình callback `release`, `taskStatus 9` hoặc tín hiệu PLC **không** đủ để kết luận đạt.

## 5. Khi có sự cố

| Tình huống | Làm gì |
|---|---|
| Nguy hiểm | **Nút dừng khẩn trước.** Sau đó `stopRobot` `{ "robots": ["<mã AMR>"] }` |
| Gửi bị timeout / không rõ kết quả | Xem *Task Order* / *Sub Task Order* trên RCS. Nếu bước chưa chạy, gửi lại **đúng nội dung, cùng `reqCode`**. Không đổi `reqCode` |
| Tạo Task timeout | Không có Task ID để truy vấn: tìm trên *Task Order* trước, không tạo lại ngay |
| `code` = `1` hoặc `99` | Dừng quy trình, chép nguyên `message`, không gửi tiếp |
| `code` = `6` | RCS báo không cần gửi lại: kiểm tra trạng thái trên RCS |
| AMR không dừng chờ ở E1 / E2 | Dừng AMR. Kiểm tra *Trigger* của template (C2) |
| Không có callback | Kiểm tra máy ghi, firewall, *Sent Message(Other)*; chưa gửi continue chỉ dựa vào thời gian |
| Muốn bỏ chuyến | `cancelTask` `{ "reqCode": "E1E2-<NN>-CANCEL", "forceCancel": "0", "taskCode": "<TASK>" }`. AMR **đặt rack xuống tại chỗ đang đứng**: đảm bảo vị trí đó an toàn |

## 6. Biên bản (mỗi lần chạy)

Lần chạy `<NN>`: ____  Ngày: ____  AMR: ____  Rack: ____  Task ID: ____

| Mốc | Giờ | Response `code` / callback (method, vị trí, `reqCode`) | Quan sát thực tế | PLC (giá trị đọc được) |
|---|---|---|---|---|
| Tạo Task | | | | |
| AMR dừng trước E1 | | | | |
| Gửi SEQ2 | | | | |
| AMR nâng rack | | | | |
| AMR ra khỏi E1 | | | | |
| AMR dừng trước E2 | | | | |
| Gửi SEQ4 | | | | |
| AMR hạ rack | | | | |
| AMR ra khỏi E2 | | | | |
| `queryTaskStatus` | | | | |

Chạy ít nhất **2 lần đạt liên tiếp** (đưa rack về E1 giữa hai lần) trước khi coi trình tự là ổn định.

## 7. Sau khi thử

1. Khôi phục đăng ký ứng dụng, template, firewall; tắt máy ghi.
2. **Sửa tồn kho WCS** theo thực tế: chuyến này không đi qua WCS nên WCS vẫn ghi rack ở vị trí cũ (*Vị trí và tồn kho*). Hiện database đang ghi cả E1 và E2 đều có rack; đối chiếu trước khi thử.
3. Gửi lại biên bản, tệp capture và ảnh cấu hình template (không đưa vào repository).
4. Xuất lịch sử gọi API tại *Chẩn đoán RCS → Lịch sử gọi*.

## 8. Bước tiếp theo

Để WCS **tự** tạo Task và gửi `continueTask` theo callback và điều kiện PLC cần một thay đổi riêng (S3 của [CR-080](../change-management/CR-080_RCS_INTEGRATION_LAYER.md), chưa duyệt). Kết quả của quy trình này là dữ liệu đầu vào cho thay đổi đó.
