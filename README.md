# WorkPlatform – Phase 6–7: CRM Connector, Zalo Bot & Notification

Nền tảng quản lý công việc cá nhân, đọc dữ liệu từ Q ONE CRM (`crm.nmi.vn`). Bản MVP một người dùng,
chạy trên máy Windows của người dùng (xem `CRM_Analysis/18_SINGLE_USER_MVP_REVISION.md`).

## Cấu trúc

| Project | Vai trò |
|---|---|
| `src/WorkPlatform.Domain` | Thực thể cache CRM (User, Department, Project, WbsNode), SyncRun/SyncError, AuditLog |
| `src/WorkPlatform.Application` | Hợp đồng `ICrmClient`, `CrmSyncService` (đồng bộ + phát hiện thay đổi), `SyncStatusQuery` |
| `src/WorkPlatform.Infrastructure` | `CrmApiClient` (HTTP, chỉ GET), xác thực, retry/timeout/circuit breaker, rate limit, SQLite + EF Core migrations |
| `src/WorkPlatform.Service` | Dịch vụ nền (Windows Service hoặc console): đồng bộ định kỳ, log Serilog |
| `src/WorkPlatform.Mcp` | MCP server (stdio) cho Claude Desktop: `get_sync_status`, `get_meal_menu` |
| `tools/WorkPlatform.FakeCrm` | CRM **giả lập** (dữ liệu hư cấu) để chạy khi chưa có tài khoản/CRM thật |
| `tools/WorkPlatform.FakeZalo` | Zalo Bot **giả lập** + trang chat thử ở http://localhost:5090 (không gửi tin Zalo thật) |
| `tests/WorkPlatform.Tests` | 52 test (xUnit): CRM client, sync, Zalo client, liên kết, lệnh, outbox, báo cáo, suất ăn |

## Nguyên tắc an toàn đã cài sẵn
- Connector **chỉ đọc**: `ReadOnlyGuardHandler` chặn mọi POST/PUT/PATCH/DELETE trước khi ra mạng.
- API key **không** nằm trong `appsettings.json`/Git; không bao giờ được ghi log.
- CRM trả danh sách rỗng bất thường ⇒ **không** xóa cache (ghi lỗi `SuspiciousEmptyResponse`).
- Dự án "đang chạy" dựa trên `summary1ProjectStatus`/`lifecycleBucket`, **không** dựa trên `status` (trạng thái hồ sơ đăng ký).
- Giới hạn 5 request/giây tới CRM, timeout 10 s/lần, tối đa 3 lần thử lại, circuit breaker.

## Yêu cầu
- .NET SDK 10 (LTS): https://dotnet.microsoft.com/download/dotnet/10.0
- Windows 10/11 (dịch vụ) – có thể chạy console trên Linux/macOS để thử.

## Chạy thử với CRM giả lập (không cần tài khoản CRM thật)

Cách nhanh nhất trên Windows: nhấp đúp `run-demo.cmd`. Script chạy CRM giả, Zalo Bot giả, mở trang chat thử
http://localhost:5090 trong trình duyệt và chạy dịch vụ. Trong log có dòng vàng chứa `/lienket <mã 6 số>`:
gõ đúng lệnh đó vào trang chat, sau đó thử `/thucdon`, `/thucdon mai`, `/homnay`, `/quahan`, `/sapden 7`, `/trangthai`, `/choduyet`, `/duan`, `/duan DA-0001`, `/thongke`, `/baocao`, `/baocao excel`. Hoặc làm thủ công:

```powershell
# Cửa sổ 1: CRM giả lập ở http://localhost:5080 (key giả: local-dev-key)
dotnet run --project tools/WorkPlatform.FakeCrm

# Cửa sổ 2: dịch vụ ở chế độ Development (đọc appsettings.Development.json, DB ở ./data)
cd src/WorkPlatform.Service
$env:DOTNET_ENVIRONMENT = "Development"
$env:WorkPlatform__Crm__ApiKey = "local-dev-key"
dotnet run
```
Log sẽ hiện `Kết thúc đồng bộ directory: Succeeded …` và `Kết thúc đồng bộ projects: Succeeded …`.

## Chạy với CRM thật

1. CRM **không có API key** (OBSERVED 12/12/2026 từ frontend): xác thực bằng `POST auth/login` → access token JWT (Bearer)
   + refresh token, làm mới bằng `POST auth/refresh`. Mặc định `Crm:AuthMode` = `Login`.
2. Chạy `setup-secrets.cmd`: nhập tên đăng nhập + mật khẩu CRM. Mật khẩu lưu dạng mã hóa DPAPI (`Crm:PasswordProtected`)
   trong User Secrets, chỉ tài khoản Windows đó giải mã được. Token chỉ giữ trong bộ nhớ, không ghi file/log.
   Client đăng nhập (`crm-auth`) là client riêng, chỉ gọi 2 endpoint POST trên; mọi lời gọi dữ liệu vẫn qua `ReadOnlyGuardHandler` (chỉ GET).
   Chế độ `ApiKey`/`Bearer` vẫn giữ cho trường hợp NMI cấp credential riêng sau này.
3. Chạy `dotnet run` (Production). DB mặc định: `%ProgramData%\WorkPlatform\workplatform.db`, log: `%ProgramData%\WorkPlatform\logs\`.

## Dùng Zalo Bot thật (Phase 7)

1. **Đổi token bot** nếu token cũ từng bị dán vào chat (tạo lại trong trang quản lý Zalo Bot).
2. Lưu token và tài khoản CRM của bạn (token là secret, không ghi vào appsettings.json):
   ```powershell
   cd src/WorkPlatform.Service
   dotnet user-secrets set "Zalo:BotToken" "<token dạng botId:secret>"
   ```
   Trong `appsettings.json` đặt `"Owner": { "CrmUserName": "<userName CRM của bạn>" }`.
3. Bot nhận tin bằng `getUpdates` (polling) nên **không cần** URL công khai. Nếu bot từng được đặt webhook,
   polling sẽ không nhận tin: hãy xóa webhook trong trang quản lý bot trước.
4. Chạy dịch vụ. Log in mã liên kết: nhắn cho bot trên Zalo `/lienket <mã>` trong 10 phút.
   Cần mã mới: `dotnet run --project src/WorkPlatform.Service -- link`.
5. Chỉ chat đã liên kết mới nhận dữ liệu; chat khác bị bỏ qua. `/huylienket` để hủy.

Lệnh: `/homnay`, `/quahan`, `/sapden [n]`, `/trangthai`, `/trogiup`, `/huylienket`.

Phase 8 bổ sung:

| Lệnh | Ý nghĩa | Nguồn dữ liệu |
|---|---|---|
| `/choduyet` | Yêu cầu đang chờ bạn xử lý (cũ nhất trước) | Đọc trực tiếp CRM (approval inbox) |
| `/duan [từ khóa]` | Không có từ khóa: dự án của tôi. Có từ khóa: tình trạng dự án (mã khớp chính xác trước) | Cache + portfolio CRM |
| `/thongke` | Thống kê công việc của tôi | Cache |
| `/baocao` | Báo cáo tuần dạng tin nhắn | Cache + CRM |
| `/baocao excel` | Xuất file Excel lên máy tính (không gửi file qua Zalo) | Cache + CRM |

File Excel lưu ở `Reports:OutputFolder` (mặc định `%ProgramData%\WorkPlatform\reports`, khi chạy demo là `./data/reports`).
Bot **không** duyệt/từ chối yêu cầu: thao tác duyệt vẫn làm trên CRM.
Thử không gửi thật: đặt `"Notifications": { "DryRun": true }` (tin chỉ ghi vào lịch sử).
Giờ yên lặng mặc định 21:00–07:00 cho thông báo chủ động (trả lời lệnh không bị chặn).

### Thực đơn suất ăn (bổ sung 11/12/2026)

CRM chỉ lưu thực đơn dạng **ảnh** (API trả `options` rỗng), nên:

| Kênh | Cách hoạt động |
|---|---|
| Zalo `/thucdon [mai \| dd/MM]` | Báo ngày đó đã có ảnh thực đơn chưa, bạn đã đăng ký thực đơn nào, giờ chốt; lưu ảnh lên máy; gửi link trang Đăng ký suất ăn trên CRM để mở xem ảnh. |
| Zalo nhắc buổi sáng | Ngày có suất ăn, từ `Meals:ReminderFrom` (08:00) đến `Meals:ReminderUntil` (09:15), khi CRM đã có ảnh: gửi **một** tin như trên (chống trùng theo ngày). `Meals:RemindOnlyWhenNotRegistered: true` để chỉ nhắc khi chưa đăng ký. |
| Claude Desktop, tool `get_meal_menu` | Trả **ảnh thực đơn** kèm tình trạng đăng ký, Claude đọc các món trong ảnh. Hỏi: "Hôm nay ăn gì?" |

Bot Zalo **không gửi ảnh**: `sendPhoto` của Zalo Bot chỉ nhận URL công khai, còn ảnh CRM cần đăng nhập và máy bạn không có URL công khai.
Ảnh lưu ở `Meals:ImageFolder` (mặc định `%ProgramData%\WorkPlatform\meals`, demo: `./data/meals`), tự xóa sau `Meals:KeepImagesDays` (60) ngày.
Chỉ đọc: không đăng ký/hủy suất ăn. Các endpoint suất ăn là API **OBSERVED** (gọi bằng phiên trình duyệt); **chưa kiểm tra** với phiên đăng nhập của phần mềm.

## Nhắc việc tự động (Phase 10)

Dịch vụ tự chạy 5 workflow và gửi tin cho Zalo đã liên kết. Tin đi qua hàng đợi: chống gửi trùng, thử lại khi lỗi, giờ yên lặng 21:00–07:00.

| Workflow (key) | Mặc định | Gửi khi |
|---|---|---|
| Nhắc việc buổi sáng (`morning-digest`) | 07:45, T2–T7 | có việc trong kỳ hôm nay hoặc việc quá hạn |
| Thay đổi từ CRM (`crm-changes`) | sau mỗi lần đồng bộ dự án (~15 phút) | việc mới giao, việc vừa quá hạn, việc của đội trễ ≥ 3 ngày (dự án bạn làm leader), đèn sức khỏe dự án đổi, yêu cầu duyệt mới |
| Cảnh báo sắp đến hạn (`due-soon`) | 08:00, T2–T7 | có việc hạn trong 2 ngày tới |
| Nhắc yêu cầu chờ duyệt (`approval-reminder`) | 09:00 và 14:00, T2–T6 | có yêu cầu chờ quá 24 giờ |
| Báo cáo tuần (`weekly-report`) | 17:00 thứ Sáu | luôn gửi, kèm lưu file Excel trên máy |

- **Máy mở muộn:** mốc lịch đã qua trong vòng 120 phút vẫn được chạy bù, quá thì bỏ qua. Workflow đọc cache chờ đồng bộ mới (≤ 60 phút) rồi mới chạy.
- **Lần đầu** `crm-changes` chạy chỉ ghi nhận trạng thái ban đầu, không báo, để tránh gửi hàng loạt.
- **Đổi giờ, ngày, tắt bật:** sửa mục `Workflows` trong `appsettings.json` (ngày: `Mon`…`Sun`, giờ: `HH:mm`), rồi khởi động lại dịch vụ.
- **Xem trạng thái:** gõ `/tudong` trên Zalo, hoặc hỏi Claude Desktop (tool `get_automation_status`).
- **Chạy tay:** dừng dịch vụ hoặc mở cửa sổ khác, rồi chạy
  ```powershell
  dotnet run --project src/WorkPlatform.Service -- workflow                 # liệt kê
  dotnet run --project src/WorkPlatform.Service -- workflow weekly-report   # chạy ngay một workflow
  ```

## Cài đặt trên máy (Phase 11)

Xem hướng dẫn đầy đủ: [docs/HUONG_DAN_SU_DUNG.md](docs/HUONG_DAN_SU_DUNG.md). Tóm tắt:

1. `setup-secrets.cmd`: nhập tên đăng nhập + mật khẩu CRM (mã hóa DPAPI), token Zalo Bot. Phần nhập được ẩn; secret lưu ở
   `%APPDATA%\Microsoft\UserSecrets\WorkPlatform-local\secrets.json`, ngoài thư mục mã nguồn.
2. `check.cmd`: kiểm tra cấu hình, CRM (chỉ đọc) và Zalo (getMe). Không gửi tin.
3. `install-service.cmd`: publish vào `%LOCALAPPDATA%\WorkPlatform\service` và tự chạy ẩn mỗi khi đăng nhập Windows.
   Cài bằng Task Scheduler, không cần quyền quản trị, không lưu mật khẩu.
4. `link.cmd`: lấy mã 6 số, rồi nhắn `/lienket <mã>` cho bot.
5. `status.cmd`: xem tình trạng và log. `uninstall-service.cmd`: gỡ, giữ nguyên dữ liệu.

Vì sao không dùng Windows Service: dịch vụ Windows phải chạy bằng tài khoản Windows của anh (kèm mật khẩu) mới đọc được
User Secrets. Task chạy lúc đăng nhập cũng chạy bằng tài khoản đó, không cần mật khẩu, và đúng yêu cầu chỉ chạy khi máy bật.
Nếu vẫn muốn dùng Windows Service: `sc.exe create WorkPlatform binPath= "<thư mục>\WorkPlatform.Service.exe" start= delayed-auto`,
sau đó vào services.msc, tab Log On, nhập tài khoản và mật khẩu Windows của anh.

## Hỏi đáp bằng Claude Desktop (Phase 9)

MCP server `WorkPlatform.Mcp` chạy cục bộ qua stdio: Claude Desktop tự khởi động nó khi cần, không mở cổng mạng.
Nó dùng **chung** cơ sở dữ liệu, User Secrets (`WorkPlatform-local`) và `Owner:CrmUserName` với dịch vụ.

**Cài đặt (một lần, chạy lại khi cập nhật mã):** nhấp đúp `install-mcp.cmd`. Script sẽ:
1. Dừng `WorkPlatform.Mcp` đang chạy, rồi publish vào `%LOCALAPPDATA%\WorkPlatform\mcp`.
2. Sao lưu rồi cập nhật `claude_desktop_config.json`, thêm mục `workplatform`. Script cập nhật cả bản cài thường
   (`%APPDATA%\Claude`) lẫn bản Microsoft Store (`%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude`) nếu có.
3. Sau đó **thoát hẳn** Claude Desktop (biểu tượng khay hệ thống > Quit) rồi mở lại.

Gỡ: `install-mcp.cmd -Uninstall` (chỉ xóa mục cấu hình).

Trước khi hỏi, cần: dịch vụ đã đồng bộ ít nhất một lần, và đã đặt `Owner:CrmUserName`:
```powershell
cd src/WorkPlatform.Service
dotnet user-secrets set "Owner:CrmUserName" "<tên đăng nhập CRM của bạn>"
```

| Tool | Dùng khi hỏi | Nguồn |
|---|---|---|
| `get_my_tasks` | việc hôm nay / quá hạn / sắp đến hạn / chưa bắt đầu / tất cả việc mở | cache |
| `get_pending_approvals` | yêu cầu đang chờ tôi xử lý | CRM trực tiếp |
| `get_my_projects` | dự án của tôi | cache |
| `find_projects` | tìm dự án theo mã/tên | cache |
| `get_project_status` | tình trạng một dự án | cache + portfolio CRM |
| `find_employees` | tìm nhân viên (không trả email/SĐT) | cache |
| `get_work_statistics` | thống kê tuần | cache |
| `generate_work_report` | báo cáo tuần (text hoặc lưu Excel trên máy) | cache + CRM |
| `get_meal_menu` | thực đơn suất ăn (ảnh) | CRM trực tiếp |
| `get_sync_status` | dữ liệu mới đến đâu | cache |

Tất cả tool **chỉ đọc** CRM: không duyệt/từ chối, không cập nhật tiến độ, không gửi tin. Mỗi lần gọi tool được ghi vào
bảng `audit_logs` (`Action = mcp.tool`). Danh sách 20 câu hỏi mẫu để thử: `CRM_Analysis/19_MCP_CLAUDE_DESKTOP.md`.

## Kiểm thử
```bash
dotnet test
```

## Cơ sở dữ liệu
SQLite, EF Core migrations ở `src/WorkPlatform.Infrastructure/Persistence/Migrations`. Dịch vụ tự áp dụng migration khi khởi động
(phù hợp bản một người dùng). Tạo migration mới:
```bash
dotnet tool restore
dotnet ef migrations add <Ten> -p src/WorkPlatform.Infrastructure -o Persistence/Migrations
```
