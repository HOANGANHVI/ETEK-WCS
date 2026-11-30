# CR-084 – Nhận callback RCS không xác thực, phản hồi cố định

| | |
|---|---|
| **Trạng thái** | `APPROVED` theo đề xuất (2026-11-30). **Đã triển khai, đã merge vào `main`** (bab5dc0, merge 3bc89e2), áp dụng trên máy phát triển 2026-11-30 |
| **Yêu cầu** | Chủ dự án, 2026-11-30: bỏ xác thực callback; khi nhận callback phản hồi `{"code":"0","message":"Done","reqCode":""}` |
| **Nền** | `main` `d1b2ac0` |

## 1. Hiện tại và đề xuất

| Hạng mục | Hiện tại | Sau thay đổi |
|---|---|---|
| Xác thực | Header bí mật và / hoặc địa chỉ nguồn; thiếu cấu hình thì từ chối `401` | **Bỏ**: mọi máy gọi được đều được nhận |
| Công tắc bật callback | Tắt thì trả `404` | Bỏ: luôn nhận (Q3) |
| Phản hồi | `code` 0 / 1, `message` "successful"…, `reqCode` lặp lại của request | `{"code":"0","message":"Done","reqCode":""}` (Q1, Q2) |
| Lưu và xử lý | Lưu vào hộp thư đến, chống trùng, gắn với Task, chuyển bước | Không đổi |
| Giới hạn 64 KB, che token trong log | Có | Không đổi |

## 2. Ảnh hưởng

| Hạng mục | Thay đổi |
|---|---|
| Mã | `RcsCallbackService`, `RcsCallbackEndpoints`, `RealDispatchOptions`, `RuntimeSettingsService`, `ExecutionModeService` (bỏ kiểm tra callback khi chuyển Real), `RcsTripLogExport` |
| Giao diện | *Cấu hình chạy thật*: bỏ các ô bật callback, header, bí mật, địa chỉ nguồn |
| Triển khai | Bỏ `RCS_CALLBACK_SHARED_SECRET`, `RCS_CALLBACK_ALLOWED_SOURCE` khỏi `docker-compose.yml`, `.env.example`, hướng dẫn; `nginx.conf` nếu duyệt Q4 |
| Tài liệu | `integration-requirements.md`, ADR-0012 (ghi thay đổi), CHANGELOG, Impact Matrix, Traceability |
| Database | Không migration; giá trị cấu hình cũ bị bỏ qua |
| Test | Sửa test xác thực của CR-030 / 038 / 081 / 082; thêm test: không header vẫn nhận, phản hồi đúng bản tin; toàn bộ test backend |
| Không đổi | Nghiệp vụ Pick / Drop, tồn kho, PLC, các API đăng nhập của WCS |

## 3. Rủi ro (cần chủ dự án chấp nhận)

Bất kỳ máy nào tới được cổng web của WCS đều gửi được callback. Nếu biết mã Task, một callback giả có thể: chuyển bước quy trình `PH2-15` (tới / rời trạm), và với task Phase 1 gửi `cancel` làm WCS **hủy task và giải phóng AGV** dù AMR vẫn đang chạy. `continueTask` và ghi tồn kho của `PH2-15` vẫn cần tín hiệu PLC. Biện pháp giảm thiểu không đụng mã: firewall máy deploy chỉ cho địa chỉ RCS vào cổng web.

**Rollback:** triển khai lại bản trước CR-084 và cấu hình lại callback.

## 4. Câu hỏi cần quyết định

| Mã | Câu hỏi | Đề xuất |
|---|---|---|
| Q1 | `reqCode` trong phản hồi để **rỗng** đúng như bản mẫu, hay lặp lại `reqCode` của RCS? | Để rỗng đúng như bản mẫu |
| Q2 | Callback thiếu trường / sai định dạng, hoặc WCS không lưu được: trả gì? | Thiếu / sai: vẫn trả bản mẫu (lưu lại, không xử lý). **Không lưu được**: trả `code "1"` để RCS gửi lại |
| Q3 | Bỏ luôn công tắc bật / tắt callback? | Có, luôn nhận |
| Q4 | Nhận thêm đường dẫn `/agvcallteam` (RCS đang gửi theo đường này trong log của bạn)? Đường cũ giữ nguyên | Có |

## 5. Quyết định (2026-11-30)

Chủ dự án duyệt **theo đề xuất**: Q1 `reqCode` rỗng; Q2 thiếu / sai trường vẫn trả bản mẫu, chỉ khi không lưu được trả `code "1"`; Q3 bỏ công tắc; Q4 nhận thêm `/agvcallteam`.

## 6. Đã triển khai

- Nhận cả khi đường dẫn có `/` ở cuối (log máy deploy 2026-11-30 cho thấy RCS gọi như vậy).
- Bỏ xác thực và công tắc callback; `/agvcallteam` khai báo bằng `Rcs:RealDispatch:Callback:AliasPaths` (mặc định có sẵn), nginx chuyển tiếp đường dẫn này.
- Bỏ điều kiện `CALLBACK_CONFIG` khi chuyển chế độ; bỏ các ô cấu hình callback và biến `.env` tương ứng.
- Cột `runtime_settings.ProtectedSecret` giữ nguyên (không migration); lần lưu cấu hình RCS kế tiếp ghi giá trị rỗng vào cột này. Quay lại bản cũ thì phải nhập lại bí mật callback.
- Kèm sửa lỗi dịch có sẵn của mẫu log "đường dẫn callback không dùng được".

## 7. Kiểm thử

Ngày 2026-11-30, RCS giả lập:

| Kiểm tra | Kết quả |
|---|---|
| Toàn bộ test backend | 1524 / 1533 đạt; 9 lỗi đã có sẵn trên `main` |
| Chạy lại CR-030 / 081 / 082 / 083 sau khi sửa dấu `/` cuối đường dẫn | 63 / 63 đạt |
| Giao diện | build, `check-i18n`, i18n / ops / fleet / mode / dashboard đạt |
| Cấu hình nginx `/agvcallteam` | Chưa chạy trên máy này; CI `docker-smoke` chạy sau khi push |

## 8. Giới hạn còn lại

- **Không có xác thực:** phải giới hạn bằng firewall trên máy deploy.
- Callback thiếu `reqCode`, `method`, `taskCode` hoặc `robotCode` được trả `Done` nhưng **không xử lý**: xem ở danh sách callback chờ đối soát.
- Chưa kiểm chứng với RCS thật.
