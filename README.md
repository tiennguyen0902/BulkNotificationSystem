# Hệ thống gửi thông báo hàng loạt (Đề tài 11)

Hệ thống phân tán gửi thông báo hàng loạt: API chỉ tạo chiến dịch và sinh job,
các Worker xử lý bất đồng bộ qua RabbitMQ.

```text
Admin Web (Blazor) ──REST──> Campaign API ──(1 transaction)──> PostgreSQL
                                  │                              ▲   (campaign + outbox)
                                  │ Outbox dispatcher            │
                                  ▼                              │
                              RabbitMQ  ──> Notification Worker ×N
                         (notification.jobs)   (cập nhật Delivery/Campaign)
```

| Service | Công nghệ | Vai trò |
|---|---|---|
| `campaign-api` | ASP.NET Core Minimal API, JWT | Tạo/start/retry chiến dịch, tra cứu kết quả; chạy outbox dispatcher |
| `notification-worker` | .NET Worker Service | Nhận job, gửi thông báo, ghi kết quả. Chạy được nhiều bản |
| `notification-web` | Blazor Server | Giao diện quản trị và hộp thông báo của nhân viên |
| `postgres` | PostgreSQL 17 | Dữ liệu |
| `rabbitmq` | RabbitMQ 4 | Hàng đợi job |

## Cơ chế phân tán

- **Transactional Outbox**: start chiến dịch ghi `Running` + các bản ghi outbox trong *một* transaction.
  `NotificationDispatchService` phát lên RabbitMQ (publisher confirms, retry backoff) qua một kết nối dùng lại,
  mỗi lô 200 bản ghi và chạy tiếp ngay khi còn việc. Broker hoặc API sập giữa chừng không làm mất job.
  Các bản ghi đang phát được khóa bằng `FOR UPDATE SKIP LOCKED`, nên chạy nhiều bản API không phát trùng.
- **Competing consumers**: nhiều Worker cùng đọc một queue, ack thủ công. Mỗi Worker xử lý song song
  `WORKER_CONCURRENCY` job (mặc định 10, cũng là prefetch).
- **Idempotent consumer + lease**: Worker "giành" delivery bằng một câu `UPDATE` có điều kiện và ghi
  `LockedUntil` (thời hạn khóa). Job trùng (at-least-once) tới khi delivery đã xong *hoặc đang được Worker khác
  xử lý* đều bị bỏ qua, không gửi hai lần. Chỉ khi thời hạn khóa đã hết (Worker giữ nó đã chết) delivery mới
  được giành lại.
- **Retry có độ trễ**: lỗi tạm thời → delivery về `Pending` và bản ghi outbox được hẹn giờ phát lại
  (5s, 15s), tối đa 3 lần, sau đó `Failed`. Không requeue message nên không có vòng lặp nóng.
- **Chạy lại job lỗi**: `POST /campaigns/{id}/retry-failed` đưa các delivery `Failed` vào hàng đợi lại.
- **Phục hồi**: `DeliveryRecoveryService` (trong API) định kỳ tìm và xử lý
  - delivery bị Worker chết giữ (hết thời hạn khóa) → phát lại job, hoặc `Failed` nếu đã hết số lần thử;
  - job đã phát nhưng quá `RECOVERY_PENDING_TIMEOUT_SECONDS` chưa ai nhận (mất trên broker) → phát lại;
  - chiến dịch `Running` không còn delivery nào dang dở → đóng chiến dịch.

  Nhờ vậy chiến dịch không bị kẹt `Running` mãi. Worker tự kết nối lại khi mất connection hoặc channel.
- **Message hỏng** (không đọc được) được chuyển sang queue `notification.jobs.dead` để kiểm tra, không bị bỏ.
- **Khởi động nhiều bản API**: migrate + seed được bảo vệ bằng advisory lock của PostgreSQL.

Giới hạn cần biết: hệ thống là *at-least-once*. Nếu một lần gửi kéo dài hơn `WORKER_LEASE_SECONDS`, hoặc
Worker chết ngay sau khi gửi xong nhưng chưa kịp ghi kết quả, thông báo đó có thể được gửi lại.

## Chạy hệ thống

Yêu cầu: Docker.

```bash
cp .env.example .env        # sửa mật khẩu / cổng nếu cần
docker compose up -d --build
# nhiều worker:
docker compose up -d --scale notification-worker=3
```

| | URL |
|---|---|
| Web (quản trị + nhân viên) | http://localhost:5080 |
| Campaign API | http://localhost:5050 |
| RabbitMQ UI | http://localhost:15672 |

Đăng nhập trên cùng một trang web, hệ thống tự chuyển theo vai trò:

| Vai trò | Email | Mật khẩu (trong `.env`) | Thấy gì |
|---|---|---|---|
| Quản trị | `admin@company.example` | `SEED_ADMIN_PASSWORD` | Tạo, gửi chiến dịch; theo dõi ai đã nhận, đã đọc, đã xác nhận |
| Nhân viên | `nv001@company.example` … `nv100@company.example` | `SEED_EMPLOYEE_PASSWORD` | Hộp thông báo: đọc và xác nhận |

Phiên đăng nhập được giữ theo từng tab trình duyệt, nên có thể mở hai tab (một quản trị, một nhân viên) để thử cùng lúc.

DB được migrate và seed (100 nhân viên mẫu) tự động khi API khởi động (`Database__InitializeOnStartup`).

Cổng bị trùng? Đổi `API_PORT`, `WEB_PORT`, `RABBITMQ_AMQP_PORT`, `RABBITMQ_UI_PORT`, `POSTGRES_PORT` trong `.env`.

Tinh chỉnh (không bắt buộc): `WORKER_CONCURRENCY`, `WORKER_LEASE_SECONDS`, `WORKER_RETRY_BASE_DELAY_SECONDS`,
`OUTBOX_BATCH_SIZE`, `RECOVERY_INTERVAL_SECONDS`, `RECOVERY_PENDING_TIMEOUT_SECONDS` — xem chú thích trong `.env.example`.

Mọi cấu hình môi trường (connection string, RabbitMQ, JWT, URL API) đều đi qua biến môi trường, xem `docker-compose.yml`.

## API

Quản trị (JWT role `Admin`):

```text
POST /auth/login
POST /campaigns                      { title, content, recipientType: All|Department|Employee, departmentIds?, employeeIds? }
GET  /campaigns
GET  /campaigns/{id}
GET  /campaigns/{id}/statistics
POST /campaigns/{id}/start
GET  /campaigns/{id}/deliveries
POST /campaigns/{id}/retry-failed
```

Nhân viên (JWT role `Employee`; nhân viên luôn được lấy từ token, không lấy từ request):

```text
GET  /me/notifications?page=1&pageSize=20&unreadOnly=false   hộp thông báo; lần đầu lấy về sẽ ghi "đã nhận"
POST /me/notifications/{id}/read                              ghi "đã đọc" (chỉ ghi lần đầu)
POST /me/notifications/{id}/acknowledge                       ghi "đã xác nhận" (cũng tính là đã đọc)
```

Theo dõi trạng thái của từng người nhận: `SentAt` (Worker đã gửi) → `DeliveredAt` (đã về hộp thông báo của nhân viên)
→ `ReadAt` (nhân viên mở xem) → `AcknowledgedAt` (nhân viên bấm xác nhận).

## Chạy khi phát triển (không Docker cho .NET)

```bash
docker compose up -d postgres rabbitmq
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=127.0.0.1;Port=5432;Database=notification_db;Username=...;Password=..." --project src/Campaign.Api
# ... RabbitMQ:*, Jwt:*, Seed:* tương tự (Worker dùng chung UserSecretsId với API)
dotnet run --project src/Campaign.Api
dotnet run --project src/Notification.Worker
dotnet run --project src/Notification.Web
```

## Kiểm thử tự động

`.github/workflows/ci.yml` build solution, dựng cả hệ thống bằng Docker Compose với 3 Worker rồi chạy
`scripts/smoke-test.sh`: gửi chiến dịch bình thường, giả lập mất job trên broker và Worker chết giữa chừng,
job trùng, message hỏng, và phần nhân viên (hộp thông báo, đã đọc, xác nhận, phân quyền).
Sau đó `scripts/ui-test.cjs` mở trình duyệt thật (Playwright) và bấm qua giao diện: quản trị đăng nhập, tạo và gửi
chiến dịch; nhân viên đăng nhập, mở và xác nhận thông báo; quản trị thấy số liệu đã đọc. Ảnh chụp màn hình được lưu
thành artifact `ui-screenshots` của lần chạy.

## Lưu ý

Việc gửi thông báo hiện được giả lập (`DeliveryProcessor.SendAsync`, ~5% lỗi ngẫu nhiên) để minh họa retry.
