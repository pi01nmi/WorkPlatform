# Hướng dẫn sử dụng WorkPlatform

WorkPlatform chạy trên máy tính của anh. Nó đọc dữ liệu CRM (chỉ đọc) và nhắc việc qua Zalo Bot. Anh hỏi đáp tự do về công việc bằng Claude Desktop.

- Chỉ hoạt động khi máy bật và anh đã đăng nhập Windows.
- Không ghi, không duyệt gì trên CRM.

## 1. Chuẩn bị (một lần)

| Cần | Ghi chú |
|---|---|
| Windows 10 1809+ hoặc Windows 11 | |
| .NET SDK 10 | kiểm tra bằng `dotnet --version`, cần ra 10.0.x |
| Tài khoản CRM của anh | tên đăng nhập + mật khẩu đang dùng trên crm.nmi.vn. CRM không có API key, nên phần mềm đăng nhập bằng tài khoản này và chỉ đọc dữ liệu |
| Token Zalo Bot | tạo ở Zalo Bot Platform. Nên đổi token mới nếu token cũ từng bị dán vào chat |
| Claude Desktop (gói Pro) | để hỏi đáp tự do (mục 5) |

## 2. Cài đặt

Giải nén vào thư mục, ví dụ `D:\CODE\C#\CRM\WorkPlatform`, rồi lần lượt nhấp đúp các file sau:

1. **`setup-secrets.cmd`:** nhập tên đăng nhập CRM, mật khẩu CRM và token Zalo. Ô mật khẩu và token không hiện ký tự. Không gửi các giá trị này qua chat hay email.
   - Mật khẩu được mã hóa bằng Windows DPAPI theo tài khoản Windows hiện tại: chỉ tài khoản Windows đó trên máy này giải mã được. File secrets chỉ chứa chuỗi đã mã hóa.
   - Phần mềm tự đăng nhập (`auth/login`), giữ phiên trong bộ nhớ và tự làm mới (`auth/refresh`). Nếu sai mật khẩu, phần mềm dừng thử 15 phút để tài khoản không bị khóa.
   - Khi đổi mật khẩu CRM: chạy lại `setup-secrets.cmd` (Enter để giữ các ô khác), rồi khởi động lại dịch vụ (`uninstall-service.cmd` + `install-service.cmd`, hoặc đăng xuất/đăng nhập Windows).
2. **`check.cmd`:** build rồi kiểm tra. Đọc kết quả:
   - `[OK]`: đạt.
   - `[CHU Y]`: cần xem lại, nhưng vẫn cài được.
   - `[LOI]`: phải sửa trước khi cài. Thông báo có gợi ý:
     - *CRM: đăng nhập* lỗi: sai tên đăng nhập/mật khẩu, tài khoản bị khóa, hoặc CRM tạm chặn do thử nhiều lần. Đừng chạy check liên tục; sửa bằng `setup-secrets.cmd` rồi chạy lại một lần.
     - 401 ở các dòng sau: phiên bị từ chối (báo em).
     - 403: tài khoản thiếu quyền xem mục đó.
     - 404: API đã đổi.
3. **`install-service.cmd`:** cài để tự chạy ẩn mỗi lần đăng nhập Windows, rồi khởi động luôn.
4. **`link.cmd`:** in ra mã 6 số (hết hạn sau 10 phút). Mở Zalo, nhắn cho bot: `/lienket 123456`. Bot trả lời "Đã liên kết". Chỉ Zalo đã liên kết mới nhận được dữ liệu.
5. **`install-mcp.cmd`:** nối với Claude Desktop. Sau đó thoát hẳn Claude Desktop (biểu tượng khay hệ thống > Quit) rồi mở lại.

## 3. Lệnh trên Zalo

| Lệnh | Kết quả |
|---|---|
| `/homnay` | việc đang trong kỳ hôm nay và việc quá hạn |
| `/quahan` | việc quá hạn |
| `/sapden [n]` | việc đến hạn trong n ngày tới (mặc định 3) |
| `/choduyet` | yêu cầu đang chờ anh xử lý (đọc trực tiếp CRM) |
| `/duan [mã hoặc tên]` | dự án của anh, hoặc tình trạng một dự án |
| `/thongke` | thống kê việc tuần này |
| `/baocao [excel]` | báo cáo tuần; thêm `excel` để lưu file trên máy |
| `/thucdon [mai \| dd/MM]` | thực đơn suất ăn và đăng ký của anh |
| `/tudong` | lịch nhắc tự động và lần chạy gần nhất |
| `/trangthai` | lần đồng bộ CRM gần nhất |
| `/huylienket` | hủy liên kết Zalo này |
| `/trogiup` | danh sách lệnh |

Bot không duyệt, không từ chối, không cập nhật gì. Các thao tác đó anh vẫn làm trên CRM.

## 4. Nhắc tự động

| Khi nào | Nội dung |
|---|---|
| 07:45, T2–T7 | việc hôm nay và việc quá hạn |
| khoảng 15 phút một lần | thay đổi từ CRM: việc mới giao, việc vừa quá hạn, việc của đội trễ ≥ 3 ngày, đèn dự án đổi, yêu cầu duyệt mới |
| 08:00, T2–T7 | việc hạn trong 2 ngày tới |
| khoảng 08:00–09:15 ngày có suất ăn | thực đơn và nhắc đăng ký |
| 09:00 và 14:00, T2–T6 | yêu cầu đã chờ quá 24 giờ |
| 17:00 thứ Sáu | báo cáo tuần, kèm lưu file Excel |

- Nếu không có gì cần báo thì bot không gửi.
- Từ 21:00 đến 07:00 tin được giữ lại, sáng hôm sau mới gửi.
- Lần chạy đầu tiên, phần "thay đổi từ CRM" chỉ ghi nhận trạng thái ban đầu, không báo.
- **Đổi giờ hoặc tắt một loại nhắc:** sửa `%LOCALAPPDATA%\WorkPlatform\service\appsettings.json`, mục `Workflows` (giờ `HH:mm`, ngày `Mon`…`Sun`, `"Enabled": false` để tắt). Sau đó chạy `uninstall-service.cmd` rồi `install-service.cmd`, hoặc đăng xuất rồi đăng nhập lại.
  - Lưu ý: chạy `install-service.cmd` sẽ publish lại và ghi đè `appsettings.json`. Muốn thay đổi giữ được lâu dài thì sửa `src\WorkPlatform.Service\appsettings.json` trong thư mục mã nguồn.

## 5. Hỏi đáp bằng Claude Desktop

Mở Claude Desktop và hỏi tự nhiên, ví dụ:
- "Hôm nay tôi có việc gì?"
- "Dự án nào của tôi trễ nhất và việc gì đang kẹt?"
- "Xuất báo cáo tuần ra Excel."
- "Sáng nay bot đã nhắc chưa?"

Lần đầu Claude sẽ hỏi quyền dùng tool "workplatform", anh chọn cho phép. Cách này chỉ dùng được trên máy tính này, không dùng được trên điện thoại.

## 6. Dữ liệu và file nằm ở đâu

| Thứ | Vị trí |
|---|---|
| Chương trình | `%LOCALAPPDATA%\WorkPlatform\service`, `...\mcp` |
| Cơ sở dữ liệu (bản sao đệm từ CRM, lịch sử tin) | `%ProgramData%\WorkPlatform\workplatform.db` |
| Log | `%ProgramData%\WorkPlatform\logs\service-YYYYMMDD.log` (giữ 30 ngày) |
| Báo cáo Excel | `%ProgramData%\WorkPlatform\reports` |
| Ảnh thực đơn | `%ProgramData%\WorkPlatform\meals` |
| Secret | `%APPDATA%\Microsoft\UserSecrets\WorkPlatform-local\secrets.json` (không chép file này cho ai) |

## 7. Xử lý sự cố

| Hiện tượng | Cách xử lý |
|---|---|
| Bot không trả lời | chạy `status.cmd` xem tiến trình có chạy không và đọc log; chạy `check.cmd` |
| Bot trả lời "chưa liên kết" hoặc im lặng với người lạ | đúng thiết kế; chạy `link.cmd` để liên kết lại |
| `/choduyet` khác với web CRM | key không gắn với tài khoản của anh (xem mục 2.2) |
| Claude Desktop không thấy tool | chạy lại `install-mcp.cmd`, thoát hẳn rồi mở lại Claude Desktop |
| Đổi máy hoặc đổi key | chạy lại `setup-secrets.cmd` rồi `check.cmd` |
| Muốn dừng hẳn | `uninstall-service.cmd` (dữ liệu vẫn giữ); `install-mcp.cmd -Uninstall` để gỡ khỏi Claude Desktop |
