# DNTU SkillBridge Backend

Backend modular monolith cho quy trình phối hợp dự án thực tế giữa sinh viên, doanh nghiệp, giảng viên và quản trị viên DNTU.

## Bắt đầu nhanh

**Yêu cầu:** .NET SDK 10, SQL Server 2022+ cho API/integration tests. Backend đọc cấu hình SQL Server từ các biến riêng trong `.env`; không cần Docker.

```powershell
# Restore và build
dotnet restore .\DNTU.SkillBridge.slnx
dotnet build .\DNTU.SkillBridge.slnx --configuration Debug --no-restore /warnaserror

# Chạy API với cấu hình Development
dotnet run --project .\src\DNTU.SkillBridge.Api
```

API đọc `.env` tại thư mục Backend khi chạy Development, hoặc tại thư mục ứng dụng khi deploy. Database được cấu hình qua `Database__Host`, `Database__Port`, `Database__Name`, `Database__Username`, `Database__Password` và các tùy chọn kết nối; API tự ghép thành connection string lúc khởi động. Biến môi trường hệ thống và tham số command line được ưu tiên hơn `.env`. Chỉ điền credential thật trong `.env`; `.env.example` dùng placeholder. Backup cho SQL Server 2022: `artifacts/database/backendskillbridge-sqlserver2022.bak`.

### Tài khoản kiểm thử

Khi API chạy với `ASPNETCORE_ENVIRONMENT=Development` và `Authentication:SeedTestAccounts=true`, backend tự seed các tài khoản dưới đây. **Mật khẩu chung cho tất cả: `SkillBridge.Test#2026`**

#### 🎓 Sinh viên (5 tài khoản)

| # | Email | Mã sinh viên | Tên hiển thị |
|---|---|---|---|
| 1 | `student1.test@skillbridge.local` | `TEST0001` | Nguyễn Văn An |
| 2 | `student2.test@skillbridge.local` | `TEST0002` | Trần Thị Bích |
| 3 | `student3.test@skillbridge.local` | `TEST0003` | Lê Văn Cường |
| 4 | `student4.test@skillbridge.local` | `TEST0004` | Phạm Thị Dung |
| 5 | `student5.test@skillbridge.local` | `TEST0005` | Hoàng Văn Em |

*Đăng nhập bằng email hoặc mã sinh viên. Sau đăng nhập vào `/student/dashboard`.*

#### 🏢 Doanh nghiệp (5 tài khoản — công ty đã VERIFIED, đăng bài toán được ngay)

| # | Email | Công ty |
|---|---|---|
| 1 | `company1.test@skillbridge.local` | FPT Software Biên Hòa |
| 2 | `company2.test@skillbridge.local` | Cảng Đồng Nai |
| 3 | `company3.test@skillbridge.local` | Viettel IDC Đồng Nai |
| 4 | `company4.test@skillbridge.local` | GreenTech Smart Agriculture |
| 5 | `company5.test@skillbridge.local` | Dong Nai Fintech Lab |

#### 👨‍🏫 Giảng viên & Quản trị

| Role | Email | Ghi chú |
|---|---|---|
| Giảng viên | `lecturer.test@skillbridge.local` | Hồ sơ APPROVED (Mã GV: GV001) |
| Quản trị viên | `admin.test@skillbridge.local` | Duyệt giảng viên/công ty/đề tài |
| Quản trị cấp cao | `superadmin.test@skillbridge.local` | Toàn quyền hệ thống |

Các tài khoản này chỉ dành cho Development. Khởi động lại API sau khi cấu hình database để seed hoặc đồng bộ lại mật khẩu. Xem thêm [hướng dẫn tài khoản kiểm thử](docs/auth-test-accounts.md) và [hướng dẫn phân quyền](docs/authorization-guide.md).

## Cấu trúc repository

```text
Backend/
├── src/                          # Production code
│   ├── DNTU.SkillBridge.Domain/   # Thuần domain: entity, enum, invariant
│   ├── DNTU.SkillBridge.Application/ # Cross-cutting abstractions/contracts
│   ├── DNTU.SkillBridge.Infrastructure/ # EF Core, migrations, provider adapters
│   └── DNTU.SkillBridge.Api/      # HTTP API, DI composition, feature services
├── tests/                         # Unit, integration, functional, E2E và manual smoke scripts
├── docs/                          # Tài liệu cấu trúc và báo cáo kỹ thuật
├── infra/
│   ├── docker/                    # Compose và template local environment
│   └── nginx/                     # Reverse-proxy baseline
├── Dockerfile
├── DNTU.SkillBridge.slnx
├── Directory.Build.props          # Cấu hình build/analyzer dùng chung
└── Directory.Packages.props       # Phiên bản NuGet tập trung
```

## Quy tắc tổ chức code

### Layers

| Layer | Trách nhiệm | Không được phụ thuộc vào |
|---|---|---|
| [`Domain`](src/DNTU.SkillBridge.Domain/DNTU.SkillBridge.Domain.csproj) | Quy tắc nghiệp vụ, entity, state machine, value object | ASP.NET Core, EF Core, HTTP, storage provider |
| [`Application`](src/DNTU.SkillBridge.Application/DNTU.SkillBridge.Application.csproj) | Interface/use-case contract dùng chung giữa layers | API/controller, adapter hạ tầng |
| [`Infrastructure`](src/DNTU.SkillBridge.Infrastructure/DNTU.SkillBridge.Infrastructure.csproj) | [`AppDbContext`](src/DNTU.SkillBridge.Infrastructure/Persistence/AppDbContext.cs), EF configurations/migrations, persistence/adapters | API/controller |
| [`Api`](src/DNTU.SkillBridge.Api/DNTU.SkillBridge.Api.csproj) | Controller, request/response contract, authentication, DI, service theo feature | Truy cập DB từ controller hoặc logic domain bị lặp |

### Feature-first trong API

Mỗi feature nằm trong một thư mục PascalCase tại [`src/DNTU.SkillBridge.Api`](src/DNTU.SkillBridge.Api):

```text
<Api>/<Feature>/
├── <Feature>Contracts.cs  # Request/response, query, DTO
├── <Feature>Service.cs    # Use-case orchestration và data scope
└── ...                    # Adapter/service phụ trợ riêng feature

<Api>/Controllers/
└── <Feature>Controller.cs # HTTP/authorization/response mapping, không business logic
```

Ví dụ: [`Submissions`](src/DNTU.SkillBridge.Api/Submissions), [`Payments`](src/DNTU.SkillBridge.Api/Payments), [`Workspaces`](src/DNTU.SkillBridge.Api/Workspaces).

### Quy ước đặt tên

- Namespace luôn khớp project root: `DNTU.SkillBridge.<Layer>.<Feature>`.
- Một file chỉ chứa một public type chính; tên file khớp tên type.
- DTO request kết thúc bằng `Request`, response kết thúc bằng `Response`, result state kết thúc bằng `Outcome`.
- Service ghi transaction và authorization scope; controller chỉ điều phối HTTP.
- Entity chỉ public method cho transition hợp lệ; không public setter cho state nghiệp vụ.
- `async` method có hậu tố `Async`, nhận [`CancellationToken`](src/DNTU.SkillBridge.Api/Program.cs:23) ở tham số cuối.

## Data và migration

- Mọi thay đổi entity/configuration EF Core phải đi kèm migration ở [`Persistence/Migrations`](src/DNTU.SkillBridge.Infrastructure/Persistence/Migrations).
- Sau mỗi thay đổi schema, chạy:

```powershell
dotnet ef migrations has-pending-model-changes `
  --project .\src\DNTU.SkillBridge.Infrastructure `
  --startup-project .\src\DNTU.SkillBridge.Api --no-build
```

- SQL Server dùng migration `SqlServerInitial` và snapshot hiện tại. Database host đã restore schema này.
- Query đọc ưu tiên [`AsNoTracking()`](src/DNTU.SkillBridge.Api/Workspaces/WorkspaceService.cs:18), DTO projection và pagination server-side.

## Trợ lý AI tự thao tác giao diện (Browser UI Agent)

- Các endpoint quản lý phiên chạy có thể tạm dừng / tiếp diễn:
  - `GET /api/v1/ai-assistant/runs/{runId}`: xem trạng thái lượt chạy `AiAgentRun`.
  - `POST /api/v1/ai-assistant/runs/{runId}/continue`: tiếp tục vòng lặp SSE với kết quả tool `ui_*` từ trình duyệt hoặc sau khi xác nhận `AiPendingAction` (rate limit `ai-agent-step`: 60 lượt/phút mỗi người dùng).
  - `POST /api/v1/ai-assistant/runs/{runId}/cancel`: dừng và đánh dấu lượt chạy `CANCELLED`.
- Các trường cấu hình mới trong `AiSystemConfig` (`GET/PUT /api/v1/admin/ai-assistant/config`):
  - `EnableAgentUiControl` (mặc định `false`): bật/tắt nhóm tool `ui_*`.
  - `MaxAgentSteps` (mặc định `15`, kẹp `4..30`): giới hạn số bước tối đa mỗi lượt chạy.
  - `AgentRunTokenBudget` (mặc định `120000`, kẹp `10000..500000`): ngân sách token tối đa mỗi lượt chạy.
- Middleware `AiAgentRequestGuardMiddleware`: kiểm tra header `X-Ai-Agent-Run`, từ chối `403` với các endpoint vùng cấm (`/payments`, `/sepay`, `/admin/ai-assistant`, `/admin/users`, `/admin/roles`, `/account`, `/auth` trừ refresh/me) và ghi `AuditLog` (`AI_AGENT_UI_MUTATION`) cho thao tác ghi hợp lệ.

## Test và kiểm chứng

```powershell
# Unit / integration / functional
dotnet test .\DNTU.SkillBridge.slnx --configuration Debug --no-build

# E2E Playwright (khôi phục dependencies sau cleanup)
cd .\tests\DNTU.SkillBridge.E2E
npm ci
npx playwright test
```

Các smoke/debug PowerShell dùng thủ công nằm tại [`tests/DNTU.SkillBridge.E2E/scripts/manual`](tests/DNTU.SkillBridge.E2E/scripts/manual). Artifact build/test như `bin/`, `obj/`, `node_modules/`, Playwright report không phải source và không commit.

## Local infrastructure và vận hành

- Docker Compose: [`infra/docker/docker-compose.yml`](infra/docker/docker-compose.yml).
- Template secrets local: [`infra/docker/.env.example`](infra/docker/.env.example). Copy thành `.env`, không commit file thật.

## Standards bắt buộc

- Nullable reference types, centralized package version, analyzer settings theo [`Directory.Build.props`](Directory.Build.props), [`Directory.Packages.props`](Directory.Packages.props), và [`.editorconfig`](.editorconfig).
- Không commit secrets, private key, real `.env`, build output hoặc test artifacts.
- Không đưa credentials, raw file content, full bank account hoặc payment secret vào log, audit, notification, response DTO.
- Mọi thay đổi phải đi kèm test hoặc tài liệu kỹ thuật phù hợp với phạm vi thay đổi.
