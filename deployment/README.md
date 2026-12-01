# ETEK WCS – Triển khai bằng Docker trên Windows 11

Tài liệu này hướng dẫn cài ETEK WCS trên **một máy Windows 11** bằng Docker Desktop + WSL2 + Docker Compose, lấy mã nguồn từ GitHub (nhánh `main`).

> **Trạng thái kiểm thử (CR-006):** Dockerfile, Compose và script đã được kiểm tra tĩnh và logic ứng dụng đã được kiểm thử, nhưng **chưa được chạy trên Docker thật** (máy lập trình không có Docker). Hãy chạy checklist `docs/DEPLOYMENT_TEST_CHECKLIST.md` trên máy triển khai trước khi dùng. **Chưa kiểm thử với PLC thật. RCS chỉ có adapter mô phỏng.**

## 1. Kiến trúc

```
Trình duyệt ──:80──► frontend (Nginx: giao diện + proxy /api, /hubs WebSocket)
                              │  edge_net
                              ▼
                         backend (ASP.NET Core .NET 10, 8080 – không publish) ──TCP──► 4 PLC trong LAN
                              │  db_net (internal, không có đường ra LAN)
                              ▼
   migrator (chạy 1 lần, áp migration)      postgres (PostgreSQL 16 – không publish)
```

| Container | Vai trò | Cổng ra ngoài |
|---|---|---|
| `frontend` | Nginx: phục vụ bản build React, reverse proxy API và SignalR | `WCS_HTTP_PORT` (mặc định 80) – **cổng duy nhất** |
| `backend` | API, SignalR, scheduler, PLC runtime | không |
| `postgres` | PostgreSQL 16, volume `etek_wcs_pgdata` | không |
| `migrator` | EF Core migration bundle, chạy một lần trước backend | không |

Volume (không bao giờ bị script xóa): `etek_wcs_pgdata` (database), `etek_wcs_keys` (khóa mã hóa mật khẩu/token PLC-RCS).
**Không có MQTT** (source không dùng). **Không có Redis/khác.** Chỉ chạy **một** backend (scheduler và PLC worker nằm trong process).

## 2. Chuẩn bị Windows 11

1. Bật ảo hóa trong BIOS (Intel VT-x / AMD-V).
2. Cài WSL2 (PowerShell **Administrator**): `wsl --install` rồi khởi động lại máy.
3. Cài **Docker Desktop** (https://www.docker.com/products/docker-desktop), chọn *Use WSL 2 based engine*. Bật *Start Docker Desktop when you sign in*.
4. Cài **Git for Windows**.
5. Khởi điểm tài nguyên (Docker Desktop → Settings → Resources, hoặc `%UserProfile%\.wslconfig`):
   ```
   [wsl2]
   processors=6
   memory=8GB
   swap=2GB
   ```
   Disk image của Docker dự kiến 100 GB (Settings → Resources → Disk image size). Có thể chỉnh sau; giới hạn từng container nằm trong `.env`.
6. Mở cổng trên Windows Firewall nếu máy khác trong LAN cần truy cập (ví dụ TCP 80).

## 3. Cài đặt lần đầu

```powershell
# 1) Lấy mã nguồn (nhánh main)
git clone https://github.com/HOANGANHVI/ETEK-WCS.git C:\ETEK-WCS\src
cd C:\ETEK-WCS\src
git checkout main

# 2) Tạo cấu hình riêng của máy (NGOÀI repository, không bị git pull ghi đè)
mkdir C:\ETEK-WCS\config
copy deployment\.env.example C:\ETEK-WCS\config\.env
notepad C:\ETEK-WCS\config\.env
```

Trong `.env` **bắt buộc** đặt: `POSTGRES_PASSWORD` (chuỗi ngẫu nhiên dài) và `WCS_ADMIN_BOOTSTRAP_PASSWORD` (mật khẩu admin đầu tiên, sẽ buộc đổi ở lần đăng nhập đầu). Giải thích các biến ở mục 4.

```powershell
# 3) Cài đặt và khởi động (lần đầu build image mất vài phút)
powershell -ExecutionPolicy Bypass -File deployment\scripts\deploy.ps1

# 4) Kiểm tra
powershell -ExecutionPolicy Bypass -File deployment\scripts\status.ps1
```
Mở `http://localhost` (hoặc `http://<IP máy>`), đăng nhập `admin` + mật khẩu bootstrap, đổi mật khẩu.

> **Khuyến nghị cho vận hành chính thức: HTTPS + `WCS_COOKIE_SECURE=Always`.** Bản này chưa tích hợp chứng chỉ TLS (cần CR riêng hoặc một bộ chấm dứt TLS phía trước Nginx).
> **HTTP + `WCS_COOKIE_SECURE=SameAsRequest` chỉ dành cho LAN thử nghiệm đáng tin cậy**: cookie phiên đi qua mạng không mã hóa, ai nghe được mạng có thể chiếm phiên. Nếu dùng HTTP thì phải đặt `SameAsRequest`, nếu không trình duyệt không gửi cookie đăng nhập. Không dùng `SameAsRequest` cho vận hành hoặc qua Internet. Backend ghi cảnh báo trong log khi Production chạy với `SameAsRequest`.

## 3a. Máy kiểm thử PLC (CR-045)

Làm theo thứ tự. **Chưa bước nào được kiểm chứng trên Docker thật hoặc PLC thật.**

**Bước A – Chạy thử với bộ mô phỏng** (không kết nối thiết bị). Ngoài các giá trị bắt buộc, đặt trong `.env`:

```
PLC_MODE=Simulator
PLC_ALLOW_LIVE_CONNECTION=false
PLC_WRITE_ENABLED=false
PLC_WRITE_ALLOWLIST=
WCS_COOKIE_SECURE=SameAsRequest
```

(`SameAsRequest` chỉ khi dùng HTTP trong LAN kiểm thử.) Danh sách AMR để trống và báo mất kết nối RCS là bình thường khi chưa khai báo RCS.

Chạy `deploy.ps1`, rồi `status.ps1`; đăng nhập, đổi mật khẩu; chạy `docs/DEPLOYMENT_TEST_CHECKLIST.md`.

**Bước B – Kết nối PLC chỉ đọc** (chỉ khi kỹ sư PLC đồng ý): `PLC_MODE=RealReadOnly`, `PLC_ALLOW_LIVE_CONNECTION=true`; giữ `PLC_WRITE_ENABLED=false` và danh sách rỗng. Xem mục 8.

**Bước C – Ghi thử:** chưa được phép. Cần đủ điều kiện ở báo cáo Phase 2 §8.

Bản này có các migration chỉ-tiến (gồm CR-041 và CR-042); `deploy.ps1` tự sao lưu rồi áp dụng. Không chạy trên database vận hành khi chưa được phê duyệt.

**Nâng cấp từ bản dùng catalog PLC cũ (CR-046):** địa chỉ đã nhập cho 23 tín hiệu cũ và trạm X6, G3, G7 được giữ trong database nhưng không còn được đọc/ghi. Đọc `docs/change-management/CR-046_IO_MAP_CATALOG_UI_F1_F2_DOCKER.md` mục 1 trước khi nâng cấp.

**Ở bước A:** trang *Giám sát PLC* hiện 96 điểm IO ở trạng thái "chưa thiết lập" cho tới khi Admin nhập địa chỉ; giá trị khi đó là dữ liệu mô phỏng. API bơm giá trị giả vào IO (`/api/plc/simulator/*`) bị khóa trong Production; mô phỏng yêu cầu dùng trang *Mô phỏng PLC*.

**Kiểm tra tự động** (máy kiểm thử có Docker và `jq`, không đụng bản cài đặt khác): `bash tests/deployment/compose-smoke.sh`.

## 4. Cấu hình `.env`

**CR-081:** `PLC_MODE`, `PLC_ALLOW_LIVE_CONNECTION`, `PLC_WRITE_ENABLED`, `RCS_FLEET_SOURCE`, `RCS_REAL_DISPATCH_CONFIG_FILE` và `WCS_ALLOW_NETWORK_PROBE` chỉ là **giá trị ban đầu**. Khi Admin lưu mục tương ứng tại trang **Cấu hình chạy thật**, giá trị đã lưu được dùng ngay, không cần khởi động lại. Chọn chế độ Simulator / AGV thật tại trang Vận hành. `PLC_WRITE_ALLOWLIST` vẫn chỉ đặt trong `.env`.

| Biến | Ý nghĩa | Mặc định |
|---|---|---|
| `POSTGRES_DB`, `POSTGRES_USER` | Tên database / user | `wcs_db`, `wcs` |
| `POSTGRES_PASSWORD` | **Bắt buộc.** Chỉ có hiệu lực khi tạo database lần đầu | – |
| `WCS_ADMIN_USERNAME`, `WCS_ADMIN_BOOTSTRAP_PASSWORD` | Admin đầu tiên (Production không tạo `admin/admin`) | `admin`, – |
| `WCS_HTTP_PORT` | Cổng Nginx | `80` |
| `WCS_COOKIE_SECURE` | `Always` (HTTPS, **khuyến nghị vận hành**) hoặc `SameAsRequest` (chỉ HTTP LAN thử nghiệm) | `Always` |
| `WCS_EDGE_SUBNET`, `WCS_NGINX_IP` | Mạng nội bộ Docker và địa chỉ cố định của Nginx; backend chỉ tin `X-Forwarded-*` từ đúng địa chỉ này | `172.30.0.0/24`, `172.30.0.10` |
| `PLC_MODE` | `RealReadWrite` (mặc định, chế độ hỗ trợ ghi) hoặc `RealReadOnly`. Thiếu `PLC_ALLOW_LIVE_CONNECTION` hoặc `PLC_WRITE_ENABLED` thì runtime **vẫn chỉ đọc** (hiển thị trên trang PLC) | `RealReadWrite` |
| `PLC_ALLOW_LIVE_CONNECTION` | `false`: **không mở socket tới PLC thật** | `false` |
| `PLC_WRITE_ENABLED` | Khóa ghi (CR-015/CR-019): `true` để cho phép ghi | `false` |
| `PLC_WRITE_ALLOWLIST` (CR-044, CR-045) | **Bắt buộc để ghi thật.** Danh sách điểm được ghi, một dòng, ngăn bằng `;`: `PlcId\|StationId\|Signal\|Address` (tín hiệu STRING thêm `\|Words`). Rỗng = không ghi gì. Một mục sai thì **cả danh sách không có hiệu lực**. Thanh ghi dành riêng của IO Map chưa xác nhận bị chặn dù đã khai báo | rỗng |
| *(đã bỏ, CR-019)* `PLC_WRITE_APPROVAL_REFERENCE`, `PLC_WRITE_HANDSHAKE_APPROVED` | Không còn được đọc. Dòng cũ trong `.env` được bỏ qua, không gây lỗi; có thể xóa. Phê duyệt duy nhất là **Duyệt ghi theo từng IO** của Admin | — |
| `WCS_ALLOW_NETWORK_PROBE` | Cho phép phép thử TCP của "Kiểm tra kết nối" (chỉ mở/đóng cổng) | `false` |
| `WCS_LOG_LEVEL`, `WCS_TIMEZONE`, `WCS_VERSION` | Log, múi giờ, nhãn image | `Information`, `Asia/Ho_Chi_Minh`, commit |
| `WCS_*_CPUS`, `WCS_*_MEMORY` | Giới hạn tài nguyên container | DB 2 CPU/2g, backend 3 CPU/3g |

Thư mục cấu hình và backup có thể đổi bằng biến môi trường của Windows `WCS_CONFIG_DIR` (mặc định `C:\ETEK-WCS\config`) và `WCS_BACKUP_DIR` (mặc định `C:\ETEK-WCS\backups`).

**Địa chỉ PLC, cổng, tham số MC và địa chỉ IO không nằm trong `.env`.** Chúng được Admin nhập trong giao diện (*Kết nối PLC*, *Cấu hình địa chỉ IO*) sau khi kỹ sư PLC xác nhận, và lưu trong database nên được giữ qua mọi lần cập nhật.

## 5. Vận hành hằng ngày

| Việc | Lệnh (thư mục repo) |
|---|---|
| Khởi động | `deployment\scripts\start.ps1` |
| Dừng an toàn (không mất dữ liệu) | `deployment\scripts\stop.ps1` (`-Remove` để xóa thêm container, vẫn giữ volume) |
| Trạng thái | `deployment\scripts\status.ps1` |
| Backup | `deployment\scripts\backup.ps1` |
| Cập nhật phiên bản | `deployment\scripts\deploy.ps1` |

Container có `restart: unless-stopped`: sau khi Windows/Docker khởi động lại, hệ thống tự chạy lại (Docker Desktop phải tự khởi động cùng Windows).
**Tuyệt đối không chạy `docker compose down -v` hoặc `docker volume rm etek_wcs_pgdata`**: đó là xóa database.

## 6. Cập nhật từ GitHub

Quy trình: phát triển trên `develop` → kiểm thử → merge vào `main` → trên máy triển khai chạy:

```powershell
cd C:\ETEK-WCS\src
powershell -ExecutionPolicy Bypass -File deployment\scripts\deploy.ps1
```
`deploy.ps1` lần lượt: kiểm tra Docker/Git/`.env` → yêu cầu đang ở nhánh `main` → **dừng nếu có thay đổi local hoặc lịch sử lệch** → `git pull --ff-only` → **backup tự động** → build image → áp migration → khởi động → kiểm tra health. Nó không bao giờ triển khai từ `develop`, không xóa volume, và không ghi đè `.env` (nằm ngoài repo). Mỗi lần triển khai được ghi vào `C:\ETEK-WCS\config\deployments.log` (commit trước/sau).

### Rollback
1. Xem commit trước: `type C:\ETEK-WCS\config\deployments.log`.
2. `git checkout <commit-trước>` rồi `deploy.ps1 -NoPull` (tự backup trước khi chạy).
3. Migration chỉ đi **tiến**. Nếu bản mới đã thêm migration và cần quay lại hoàn toàn: sau khi checkout commit cũ, khôi phục database từ backup trước đó (`restore.ps1 -BackupFile ...\wcs-db-...-pre-<commit>.dump`). Backup `pre-<commit>` được tạo tự động ngay trước mỗi lần update.
4. Sau rollback chạy lại `git checkout main` khi sẵn sàng đi tiếp.

## 7. Backup và Restore

`backup.ps1` tạo (ngoài repo, trong `C:\ETEK-WCS\backups`): `wcs-db-<thời gian>-<nhãn>.dump` (pg_dump định dạng custom, đã kiểm tra bằng `pg_restore --list`) và `wcs-keys-<thời gian>-<nhãn>.tgz` (khóa mã hóa). Giữ 14 bản gần nhất. **File `.env` không nằm trong backup** (chứa mật khẩu): hãy cất một bản riêng, an toàn. Nên chép thư mục backup sang ổ/ máy khác định kỳ.

```powershell
deployment\scripts\restore.ps1 -BackupFile C:\ETEK-WCS\backups\wcs-db-20261107-100000-manual.dump
# kèm khóa nếu khôi phục sang máy mới hoặc mật khẩu PLC/RCS không giải mã được:
deployment\scripts\restore.ps1 -BackupFile ...dump -KeysFile ...\wcs-keys-20261107-100000-manual.tgz
```
`restore.ps1` hiển thị cảnh báo, yêu cầu gõ `RESTORE`, tự tạo backup an toàn `pre-restore`, kiểm tra file, thay database, áp migration mới (nếu có) rồi khởi động lại. **Sau restore:** đăng nhập Admin; kiểm tra nhiệm vụ, tồn kho, *Kết nối PLC*, *Cấu hình địa chỉ IO*; chạy `status.ps1`.

## 8. Kết nối PLC (chỉ làm sau khi kỹ sư PLC xác nhận)

Địa chỉ PLC hiện được cấp: PLC-01 `192.168.10.101`, PLC-02 `.111`, PLC-03 `.121`, PLC-04 `.131`; IP đề xuất của máy triển khai `192.168.10.50` (**chưa được xác nhận**). Backend dùng IP LAN thật (không `localhost`); lưu lượng ra LAN đi qua NAT của Docker Desktop nên **PLC thấy địa chỉ IP của máy Windows**.

Trình tự an toàn (mỗi bước cần kỹ sư PLC):
1. Admin nhập tham số kết nối (cổng, giao thức, Network/PC/Module I/O/Station, timeout…) trong giao diện.
2. Kiểm tra đường mạng từ container (chỉ mở/đóng TCP, **không gửi byte nào**):
   `deployment\scripts\plc-route-test.ps1 -Port <cổng đã xác nhận>` — tham số `-Port` bắt buộc, dự án không giả định cổng.
3. Đặt `PLC_ALLOW_LIVE_CONNECTION=true`, chạy lại `deploy.ps1`/`start.ps1`; Admin bật kết nối từng PLC; **bắt đầu chỉ đọc** (`PLC_MODE=RealReadOnly`).
4. Việc đọc chỉ cần địa chỉ IO hợp lệ (CR-012). **Ghi** (CR-015) chỉ xảy ra khi đủ: `PLC_MODE=RealReadWrite`, `PLC_ALLOW_LIVE_CONNECTION=true`, `PLC_WRITE_ENABLED=true`; IO có **duyệt quyền ghi** của Admin (*Cấu hình địa chỉ IO → Duyệt ghi*); điểm được **khai báo trong `PLC_WRITE_ALLOWLIST`** và địa chỉ ngoài thanh ghi dành riêng (CR-044); người ghi là Admin; giá trị đúng kiểu; không phải tín hiệu Safety/Permit. Mỗi lần ghi có hộp thoại xác nhận và Audit Log. Chỉ bật các khóa này khi thực sự có ý định ghi.

Nếu không tới được PLC: kiểm tra PLC bật và cùng mạng 192.168.10.x, đúng cổng, Windows Firewall, và danh sách IP được phép trên PLC (dùng IP máy Windows).

## 9. An toàn Production

- Production chạy `Plc:Mode=Simulator` chỉ được cảnh báo trong log (CR-081, không còn từ chối khởi động); giao diện ghi rõ "Chưa kết nối PLC thật". Không dùng PLC mô phỏng cùng `Plc:Integration:Enabled=true`.
- API mô phỏng (`/api/plc/simulator/*`) bị chặn ở Production; giao diện bản build không hiển thị công cụ mô phỏng. **Ghi PLC (`test-write`) không còn bị chặn theo môi trường (CR-015)**: nó được bảo vệ bởi quyền Admin, duyệt quyền ghi từng IO, kiểm tra giá trị, WritePolicy (đủ khóa ghi) và Audit Log.
- Nhiệm vụ chỉ được gửi tới RCS thật khi Admin chọn chế độ **AGV thật** và đã nhập đủ cấu hình. Adapter RCS thật **chưa được kiểm chứng** với RCS-2000 thật.
- PostgreSQL không publish ra LAN; backend không publish; không dùng privileged hay host network; backend chạy bằng user không phải root.
- **Forwarded headers:** backend chỉ chấp nhận `X-Forwarded-For/Proto` từ địa chỉ Nginx được chỉ định (`Deployment:TrustedProxyNetworks`, mặc định `172.30.0.10/32`); từ nguồn khác header bị bỏ qua. Nginx ghi đè `X-Forwarded-For` bằng địa chỉ thật của client (không nối thêm giá trị client gửi). Bật tin cậy mà không có danh sách proxy, hoặc dùng `0.0.0.0/0`, thì backend từ chối khởi động. Backend không được publish ra LAN: **không bao giờ thêm `ports:` cho `backend`/`postgres` trong Compose.**
- **Khóa mã hóa (Data Protection key ring):** nằm trong volume `etek_wcs_keys` (`/keys`) và dùng để giải mã mật khẩu/token PLC–RCS đã lưu trong database. ASP.NET ghi cảnh báo "No XML encryptor configured": các file khóa **không được mã hóa thêm** khi lưu trên volume. Vì vậy: (1) bảo vệ máy triển khai (tài khoản Windows riêng, khóa màn hình, BitLocker cho ổ đĩa, giới hạn người có quyền Docker/Administrator); (2) coi `wcs-keys-*.tgz` và `.env` là **bí mật**: lưu ở nơi hạn chế quyền, không đưa vào Git/email; (3) luôn giữ backup khóa cùng bản backup database tương ứng, vì mất khóa = không giải mã được mật khẩu/token đã lưu (phải nhập lại). Cơ chế mã hóa hiện tại **chưa được thay đổi**; việc mã hóa key ring (chứng chỉ/DPAPI) cần đánh giá ảnh hưởng tới khả năng giải mã dữ liệu cũ trước khi làm.

## 10. Nhật ký và chẩn đoán (CR-007)

| Nơi | Nội dung | Cách xem |
|---|---|---|
| Màn hình **Logging & Diagnostics** (menu *Hệ thống*, chỉ Admin) | Lỗi khởi động/hệ thống, cơ sở dữ liệu, PLC (mất kết nối, timeout, MC End Code, lỗi đọc/ghi, WRITE_AMBIGUOUS), RCS/AGV, **sự kiện triển khai**, thao tác bảo mật/quản trị | Trình duyệt → `/logs`; lọc theo thời gian, nhóm, mức độ, thiết bị, nguồn, mã sự kiện, từ khóa; bấm một dòng để xem chi tiết (stack trace, IP/cổng PLC, trạng thái trước/sau) |
| stdout của container | Toàn bộ log ứng dụng (kể cả khi database lỗi) | `docker compose -p etek-wcs logs backend` (Docker giữ 5 × 10 MB mỗi container) |
| `C:\ETEK-WCS\logs\deploy-YYYYMMDD.log` | Mỗi lần chạy script: thời điểm, script, bước, kết quả, exit code, lỗi, output của `docker compose` | Mở bằng trình soạn thảo |
| `C:\ETEK-WCS\logs\deployment-events-YYYYMMDD.jsonl` | Cùng sự kiện ở dạng JSON, **backend tự nhập vào màn hình** (nhóm *Triển khai*) | Màn hình `/logs` |
| `C:\ETEK-WCS\logs\failure-<run>-*.log` | Khi một script thất bại: output lệnh cuối (kể cả migrator) và log container (`backend`, `postgres`, `frontend`, `migrator`) | Mở bằng trình soạn thảo |

- Thư mục log nằm **ngoài repository**, được gắn **chỉ-đọc** vào backend. Backend không mở endpoint nào để nhận log từ bên ngoài.
- **Không bao giờ ghi mật khẩu/token/giá trị `.env`**: giá trị bí mật trong `.env` và các mẫu password/token/cookie bị thay bằng `***`. Việc ghi log không bao giờ làm script thất bại.
- Log script **không tự xóa**. Dọn thủ công (mặc định chỉ liệt kê): `deployment\scripts\prune-logs.ps1 -OlderThanDays 90` rồi thêm `-Execute` để xóa (phải gõ `DELETE`).
- Bản ghi `system_log` trong database giữ 90 ngày (cấu hình `Logging:SystemLog:RetentionDays`, tối thiểu 7). Nhật ký PLC 30 ngày; nhật ký thao tác (audit) không tự xóa.
- Lỗi lặp lại (ví dụ database mất kết nối) chỉ được ghi 1 lần/phút kèm số lần bị bỏ qua; trạng thái mất/khôi phục database có sự kiện riêng (`DB_LOST`, `DB_RESTORED`).
- Kiểm tra nhanh các script ghi log mà không cần Docker: `powershell -ExecutionPolicy Bypass -File tests\deployment\Test-DeploymentLogging.ps1`.
- **Chưa kiểm chứng trên Docker thật:** việc gắn thư mục log chỉ-đọc vào container và nhập sự kiện trong container (checklist H1–H4 trong `docs/DEPLOYMENT_TEST_CHECKLIST.md`).

## 11. Xử lý sự cố

| Triệu chứng | Cách xử lý |
|---|---|
| `Docker engine is not running` | Mở Docker Desktop, chờ "Engine running". |
| `POSTGRES_PASSWORD is required` / `.env not found` | Tạo `C:\ETEK-WCS\config\.env` từ `.env.example`. |
| Đăng nhập được nhưng lập tức bị đăng xuất (HTTP) | Đặt `WCS_COOKIE_SECURE=SameAsRequest` (chỉ HTTP LAN thử nghiệm), `start.ps1`. |
| Backend `unhealthy` | `docker compose -p etek-wcs logs backend`; kiểm tra `PLC_MODE` và `/healthz` trong `status.ps1`. |
| `migrator` exit khác 0 | `docker compose -p etek-wcs logs migrator`; backend không chạy cho tới khi sửa xong. Không xóa volume. |
| Cổng 80 bị chiếm | Đổi `WCS_HTTP_PORT` (vd 8080), `start.ps1`. |
| Quá chậm/thiếu RAM | Tăng `memory` trong `.wslconfig`, giảm/tăng `WCS_*_MEMORY`. |
| Mất kết nối giữa chừng sau khi Windows ngủ | `status.ps1`; nếu cần `stop.ps1` rồi `start.ps1`. |

Đã chạy `docker compose -p etek-wcs ...` thủ công thì luôn kèm `--env-file C:\ETEK-WCS\config\.env`.

## Giám sát tài nguyên máy chủ (trang Overview, chỉ Admin)

Backend tự đọc cgroup của chính container (CPU, RAM theo giới hạn `WCS_BACKEND_CPUS` / `WCS_BACKEND_MEMORY`, uptime, ổ chứa volume dữ liệu) và hiển thị trên Overview. **Không cần đổi Compose, không cần `privileged`, Docker socket hay mount ổ đĩa host.** Trên Docker Desktop, số đo "Máy chủ" là của VM Linux chạy container (được gắn nhãn rõ), không phải máy Windows; số đo Windows thật cần Host Agent (chưa cài, xem `docs/archive/reviews/SERVER_RESOURCE_MONITORING_REPORT.md`). Cấu hình (tùy chọn, biến môi trường backend): `ResourceMonitoring__Enabled`, `ResourceMonitoring__SampleIntervalSeconds`, `ResourceMonitoring__CpuWarning/CpuCritical`, `...MemoryWarning/MemoryCritical`, `...DiskWarning/DiskCritical`, `ResourceMonitoring__DiskPath`.

## 10. Kiểm tra cấu hình ghi PLC thực sự vào backend (CR-017)

Trang *Cấu hình địa chỉ IO* hiển thị banner "Trạng thái ghi PLC" và liệt kê khóa còn thiếu theo **giá trị backend thực sự nhận được**. Nếu banner báo thiếu mà bạn tin là đã đặt:

1. Chạy `deployment\scripts\plc-write-config.ps1`. Script chỉ đọc: so sánh `.env` (đường dẫn được in ra) với biến môi trường **thực sự trong container backend**; hiển thị 3 khóa ghi (CR-019) và danh sách `PLC_WRITE_ALLOWLIST` (CR-045).
2. Nguyên nhân thường gặp: (a) `.env` được tạo từ `.env.example` cũ có `PLC_MODE=RealReadOnly` (ép chỉ đọc, khóa nào cũng vô hiệu); (b) thiếu `PLC_ALLOW_LIVE_CONNECTION` hoặc `PLC_WRITE_ENABLED`; (c) sửa `.env` nhưng chưa chạy lại `deploy.ps1`/`start.ps1` nên container backend chưa được tạo lại; (d) `.env` sai thư mục (`WCS_CONFIG_DIR`, mặc định `C:\ETEK-WCS\config\.env`); (e) giá trị boolean không phải `true`/`false`.
3. Log backend khi khởi động có dòng `RUNTIME_START` nêu chế độ yêu cầu, chế độ hiệu lực và tên các khóa còn thiếu (không có giá trị).

## Xuất / nhập cấu hình (CR-026)

Chức năng **bật sẵn** sau khi triển khai, **không cần** sửa `appsettings` hay `.env`: chỉ tài khoản **Admin** thấy trang *Hệ thống → Xuất / nhập cấu hình* và gọi được API (server kiểm tra quyền; Operator nhận 403). `WCS_CONFIG_TRANSFER_ENABLED=false` chỉ là công tắc khẩn cấp để tắt.

- Từ CR-091, dịch vụ một lần `volume-init` tự cấp quyền thư mục sao lưu cho người dùng ứng dụng trước khi backend chạy (trạng thái `exited (0)` là bình thường). Chỉ khi dùng bản cũ hơn: `$c = docker ps --filter volume=etek_wcs_config_backups --format "{{.Names}}"; docker exec -u 0 $c chown app:app /config-backups` (chỉ đổi quyền).
- **Thư mục lưu trữ bắt buộc:** compose gắn volume `etek_wcs_config_backups` vào `/config-backups` (`ConfigTransfer__BackupPath`). Gói tải lên và bản sao lưu trước mỗi lần áp dụng nằm ở đây, nên **không mất khi container được tạo lại**. Không đặt thư mục này ở nơi tạm (`/tmp`): hệ thống từ chối và không cho áp dụng.
- Chạy **trực tiếp** (không dùng Docker): nếu không khai báo `ConfigTransfer:BackupPath`, hệ thống tự dùng `%LOCALAPPDATA%\ETEK-WCS\config-backups` của tài khoản chạy WCS (CR-076); trang Xuất / nhập cấu hình hiển thị thư mục đang dùng.
- Volume này **không** bị các script xóa; hãy đưa nó vào kế hoạch sao lưu máy chủ như `etek_wcs_pgdata` và `etek_wcs_keys`.
- Gói cấu hình **không chứa** mật khẩu, token, secret RCS, trạng thái duyệt IO / quyền ghi PLC, tài khoản, tồn kho, nhiệm vụ hay nhật ký. Mật khẩu/token RCS luôn nhập lại thủ công trên máy nhận.
- Áp dụng cần **chế độ bảo trì bật** và **không còn Task/Order/giao dịch trạm đang chạy**; sau khi áp dụng chế độ bảo trì vẫn bật cho tới khi quản trị viên tắt.
- Khuyến nghị: thử trên môi trường kiểm thử trước; kiểm tra bản xem trước; sau khi áp dụng, kỹ sư PLC kiểm tra lại mapping IO (nếu có thay đổi) trước khi Publish quy trình.

## Chạy chu trình với PLC thật (CR-086)

WCS sẽ **ghi vào PLC thật** và cho AMR vào trạm theo tín hiệu của PLC. **Chưa được kiểm chứng tại hiện trường.** Kỹ sư PLC và người giám sát AMR (nút dừng khẩn) phải có mặt.

### Bước A – Chạy bóng (bắt buộc trước)

1. `deploy.ps1`. Giữ PLC ở chế độ chỉ đọc được; bật kết nối PLC-04.
2. Trang *Quy trình*: các quy trình dùng PLC thật đã Published, có phạm vi hàng đợi; trạm đã gắn vị trí (E1, E2, G1, G2).
3. Trang *Quy trình RCS theo PLC*:
   - **Cấu hình dùng chung** (một lần, CR-088): `taskTyp`; lấy `applyToAgv` / `release`, bước `2`; thả `applyFromAgv` / `release`, bước `4`; bảng AMR → AGV1-3. Vị trí tự suy: `A1` → mã `A1`, chờ tại `A1_1`; chỉ khai **vị trí ngoại lệ** khi khác quy ước.
   - Mỗi quy trình: chọn quy trình, giữ "dùng cấu hình chung", **PLC thật = Chạy bóng**, bật, lưu.
4. *Mô phỏng PLC* **tắt**; chuyển chế độ vận hành **Real**.
5. Cho PLC gửi yêu cầu. Xem bảng *Tín hiệu PLC thật* trên trang kế hoạch: tín hiệu đọc đúng trạm, đúng giá trị; các dòng "Chạy bóng" đúng giá trị WCS sẽ ghi. Trong chạy bóng WCS **tạo Task** (AMR chạy tới điểm chờ) nhưng không gửi `continueTask`; kết thúc bằng tay trên RCS rồi hủy lệnh.

### Bước B – Chạy thật

1. `.env`: `PLC_WRITE_ENABLED=true`; `PLC_WRITE_RELEASED_REGISTERS=D1600-D1601,D1610-D1611,D1620-D1621,D1630-D1631` (chỉ các trạm sẽ chạy); `PLC_WRITE_ALLOWLIST` mỗi tín hiệu một mục, ví dụ `PLC-04|E1|AGV_RequestTranfer|D1600;PLC-04|E1|AGV_TranferCompleted|D1600;PLC-04|E1|Mission_Feedback|D1601` (làm tương tự cho trạm khác). Chạy lại `deploy.ps1`.
2. *Cấu hình chạy thật*: chế độ PLC `RealReadWrite`, bật ghi, xác nhận.
3. Trang cấu hình IO: **duyệt ghi** ba tín hiệu AGV của từng trạm.
4. Trang kế hoạch: **PLC thật = Chạy thật**. Chạy một chuyến, theo dõi bảng ghi: phải là "Đã ghi". "Lỗi" hoặc "Chưa rõ": dừng và kiểm tra.

### Dừng

Đặt kế hoạch về *Không dùng* sau khi hết lệnh, hoặc đưa PLC về chỉ đọc. Khi nghi ngờ: nút dừng khẩn trước, phần mềm sau.

## Chạy quy trình PH2-15 (E1 → E2) với RCS thật (CR-083)

Tín hiệu PLC ở bản này là **mô phỏng** (người bấm trên WCS) còn **AMR chạy thật**: phải có người giám sát cạnh E1, E2 và giữ nút dừng khẩn. Trước mỗi tín hiệu "cho lấy / cho thả", kiểm tra thực tế cửa và kẹp. **Chưa được kiểm chứng với RCS thật.** Ứng dụng khác đang tự gửi `continueTask` cho cùng template phải được tắt.

### Chuẩn bị (một lần)

1. `deployment\scripts\deploy.ps1`.
2. Kết nối RCS (đúng cổng API) và callback: các bước 2–6 của mục *Chạy thử RCS trên máy deploy* bên dưới. WCS dùng `tokenCode` nếu kết nối RCS được khai báo dùng token.
3. Trang **Quy trình**: `PH2-15` đã *Published* (nếu còn Draft: kiểm tra vị trí E1, E2 rồi Publish), không bị tạm ngưng, và **khai báo phạm vi hàng đợi** (ví dụ `E1-E2`). Nếu một quy trình khác cũng lấy rack tại E1, tín hiệu yêu cầu bị từ chối `PROCESS_AMBIGUOUS`: tắt trigger E1 của quy trình đó hoặc tạo lệnh bằng cách chọn `PH2-15`.
4. Trang **Quy trình RCS theo PLC** → chọn `PH2-15`, điền rồi **Lưu**:

| Trường | Lấy (E1) | Thả (E2) |
|---|---|---|
| Mã vị trí RCS / loại | `E1` / `00` | `E2` / `00` |
| Callback "AMR tới" | `applyToAgv` tại `E1_1` | `applyFromAgv` tại `E2_1` |
| `taskSeq` | `2` | `4` |
| Callback "AMR đã ra" | `release` tại `E1_1` | `release` tại `E2_1` |

`taskTyp` = `Q1PICKcopy`. Bật kế hoạch; **bật** "không cần E2 yêu cầu nhận" và "cho PLC mô phỏng điều khiển AMR thật"; **tắt** "gửi mã AMR".

### Mỗi lần chạy

1. Tồn kho: một rack đầy tại E1, E2 trống.
2. Chế độ PLC **Simulator**. Chuyển chế độ vận hành sang **Real** (đọc và chấp nhận các cảnh báo).
3. Trang **Mô phỏng PLC**: bật mô phỏng, tích ô cho phép điều khiển AMR thật. Phải làm lại sau mỗi lần khởi động lại backend.
4. Tạo lệnh: chọn quy trình `PH2-15`, hoặc đặt `PLC_MissionRequest = 1` tại E1.
5. Theo dõi các bước trên **chi tiết lệnh**; đặt tín hiệu đúng lúc:

| Khi chi tiết lệnh báo | Tại | Tín hiệu |
|---|---|---|
| Chờ PLC cho lấy (sau callback tới `E1_1`) | E1 | `PLC_ReaddyTranfer = 1` → WCS gửi `continueTask` 2 |
| AMR đã ra E1, chờ hoàn tất | E1 | `PLC_MissionCompleted = 2` |
| Chờ PLC cho thả (sau callback tới `E2_1`) | E2 | `PLC_ReaddyTranfer = 2` → WCS gửi `continueTask` 4 |
| AMR đã ra E2, chờ hoàn tất | E2 | `PLC_MissionCompleted = 2` → lệnh hoàn tất |

### Khi không chạy đúng

- Không thấy callback: chỉ khi đã nhìn thấy AMR đứng đúng chỗ, Admin ghi tay "AMR đã tới" / "AMR đã ra" kèm lý do trên chi tiết lệnh.
- `continueTask` bị từ chối / chưa rõ: WCS không tự gửi lại. Kiểm tra trên RCS rồi chọn gửi lại hoặc xác nhận đã gửi.
- Gửi lại hai tệp log như mục dưới (trang *Chạy thử RCS* → **Xuất log** đã gồm cả quy trình này).

## Chạy thử RCS trên máy deploy (CR-082)

Chỉ máy deploy nối được tới RCS. **Chưa được kiểm chứng với RCS thật.**

1. Cập nhật: `deployment\scripts\deploy.ps1` (tự sao lưu và áp migration).
2. *Cấu hình hệ thống → Kết nối RCS*: đúng địa chỉ và **cổng API của RCS** (các lần thử API trước dùng `8182`). Công cụ chạy thử không gửi `tokenCode`.
3. Kiểm tra: *Nhật ký & chẩn đoán → Chẩn đoán RCS* → kiểm tra TCP và `queryAgvStatus`.
4. Callback (CR-084): không cần cấu hình trong WCS – luôn nhận, **không xác thực**, trả `{"code":"0","message":"Done","reqCode":""}`.
5. Trên RCS: đăng ký ứng dụng trỏ tới địa chỉ máy deploy, cổng web (`WCS_HTTP_PORT`), đường dẫn `/rcs/agv/agvCallbackService/agvCallback` (hoặc `/agvcallteam`); từng bước của template bật *Notify Third-Party* tới ứng dụng đó. Mở firewall cổng web cho địa chỉ của RCS.
6. **Bắt buộc giới hạn bằng mạng:** vì không có xác thực, firewall của máy deploy chỉ cho địa chỉ của RCS (và máy người dùng) vào cổng web. Máy khác gửi được callback giả, ví dụ `cancel` làm WCS hủy task Phase 1.
7. Trang **Chạy thử RCS**: tạo mẫu chuyến, chạy theo `docs/reports/TEST_E1_E2_CONTINUETASK.md`.

**Khi có lỗi, gửi lại hai tệp** (có địa chỉ nội bộ: chỉ gửi cho nhóm dự án, không đưa vào repository):

| Tệp | Cách lấy | Có gì |
|---|---|---|
| `wcs-rcs-trip-log-*.json` | Trang *Chạy thử RCS* → **Xuất log** (chọn đủ số giờ) | Chuyến, lệnh và phản hồi RCS, callback (cả callback lỗi), cảnh báo / lỗi, audit, cấu hình đã che mật khẩu |
| `trip-log-*.zip` | `powershell -ExecutionPolicy Bypass -File deployment\scripts\collect-trip-log.ps1 -Hours 4` | Log container backend và nginx (thấy cả lời gọi sai đường dẫn, địa chỉ nguồn) |

Nếu không vào được giao diện, gửi tệp `.zip`.
