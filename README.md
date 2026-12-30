# Hệ thống gửi thông báo hàng loạt (Đề tài 11)

**DTC245200770_Nguyễn Đình Tiến_CNTTK23A**

| | |
|---|---|
| Sinh viên thực hiện | Nguyễn Đình Tiến |
| Mã sinh viên | DTC245200770 |
| Lớp | CNTTK23A |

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
| `notification-web` | Blazor Server | Giao diện quản trị |
| `postgres` | PostgreSQL 17 | Dữ liệu |
| `rabbitmq` | RabbitMQ 4 | Hàng đợi job |

## Cơ chế phân tán

- **Transactional Outbox**: start chiến dịch ghi `Running` + các bản ghi outbox trong *một* transaction.
  `NotificationDispatchService` phát lên RabbitMQ (publisher confirms, retry backoff). Broker hoặc API sập
  giữa chừng không làm mất job.
- **Competing consumers**: nhiều Worker cùng đọc một queue, `prefetch=10`, ack thủ công.
- **Idempotent consumer**: Worker "giành" delivery bằng `UPDATE ... WHERE Status IN (Pending, Processing)`;
  job trùng (at-least-once) bị bỏ qua, không gửi hai lần.
- **Retry**: lỗi tạm thời → trả về `Pending` và requeue, tối đa 3 lần, sau đó `Failed`.
- **Chạy lại job lỗi**: `POST /campaigns/{id}/retry-failed` đưa các delivery `Failed` vào hàng đợi lại.
- **Phục hồi**: Worker tự kết nối lại RabbitMQ; job chưa ack được broker giao lại khi Worker chết.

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
| Web quản trị | http://localhost:5080 |
| Campaign API | http://localhost:5050 |
| RabbitMQ UI | http://localhost:15672 |

Đăng nhập: `admin@company.example` / giá trị `SEED_ADMIN_PASSWORD` trong `.env`.
DB được migrate và seed (100 nhân viên mẫu) tự động khi API khởi động (`Database__InitializeOnStartup`).

Cổng bị trùng? Đổi `API_PORT`, `WEB_PORT`, `RABBITMQ_AMQP_PORT`, `RABBITMQ_UI_PORT`, `POSTGRES_PORT` trong `.env`.

Mọi cấu hình môi trường (connection string, RabbitMQ, JWT, URL API) đều đi qua biến môi trường, xem `docker-compose.yml`.

## API (cần JWT role Admin)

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

## Chạy khi phát triển (không Docker cho .NET)

```bash
docker compose up -d postgres rabbitmq
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=127.0.0.1;Port=5432;Database=notification_db;Username=...;Password=..." --project src/Campaign.Api
# ... RabbitMQ:*, Jwt:*, Seed:* tương tự (Worker dùng chung UserSecretsId với API)
dotnet run --project src/Campaign.Api
dotnet run --project src/Notification.Worker
dotnet run --project src/Notification.Web
```

## Lưu ý

Việc gửi thông báo hiện được giả lập (`DeliveryProcessor.SendAsync`, ~5% lỗi ngẫu nhiên) để minh họa retry.
