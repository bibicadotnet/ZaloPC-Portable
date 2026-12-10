# ZaloPC Portable

Phiên bản Zalo PC chạy dạng Portable trên Windows, toàn bộ dữ liệu tài khoản, tin nhắn, tệp nhận và cấu hình được lưu tập trung trong thư mục `Data\`.

## Tải về

- **Tải bản Portable mới nhất:** [ZaloPC.Portable.zip](https://github.com/bibicadotnet/ZaloPC-Portable/releases/download/setup/ZaloPC.Portable.zip)
- **Trang Releases (gồm các bản Zalo đóng gói sẵn cho launcher tự tải):** [GitHub Releases](https://github.com/bibicadotnet/ZaloPC-Portable/releases)

## Cách sử dụng

1. Giải nén và chạy **`Zalo.exe`** ở thư mục gốc *(không chạy trực tiếp `App\Zalo.exe`)*.
2. **Lần chạy đầu tiên:** Nếu chưa có thư mục `App\`, `Zalo.exe` sẽ tự tải bản ZaloPC mới nhất từ GitHub Releases, giải nén vào `App\` và khởi chạy.
3. **Tự động cập nhật:** Mỗi lần mở `Zalo.exe`, launcher kiểm tra phiên bản mới trên GitHub (timeout 4 giây). Nếu có bản mới hơn sẽ tự tải và cập nhật `App\`; nếu không có mạng sẽ bỏ qua và mở thẳng bản hiện có.
4. **Khởi động cùng Windows:** Mỗi lần mở, `Zalo.exe` tự ghi đường dẫn của chính nó vào `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (giá trị `ZaloPortable`). Nếu đổi thư mục, chỉ cần chạy `Zalo.exe` một lần ở vị trí mới là đường dẫn tự cập nhật. Muốn tắt, vô hiệu hóa `ZaloPortable` trong Task Manager → Startup apps.

## Cơ chế hoạt động

Toàn bộ vòng đời mở/tắt được điều phối trực tiếp bên trong `Zalo.exe` (`Registry\ZaloLauncher.cs`) qua Win32 API:

- **Chuyển hướng thư mục qua NTFS Junction:**
  - `%APPDATA%\ZaloData` → `Data\Roaming\ZaloData`
  - `%LOCALAPPDATA%\ZaloPC` → `Data\Local\ZaloPC`
  - `%USERPROFILE%\Documents\Zalo Received Files` → `Data\Documents\Zalo Received Files`
  - Junction được giữ lại sau khi thoát. Nếu junction trỏ sai chỗ (đổi ổ đĩa, đổi thư mục) hoặc trỏ vào ổ không còn tồn tại, lần chạy sau sẽ tự xóa và tạo lại.
  - Nếu thư mục gốc trên máy đang là thư mục thật, lần chạy đầu sẽ đổi tên thành `*_bak` và không khôi phục lại.
- **Tắt ngang / mất điện / cập nhật:** Zalo ghi dữ liệu trực tiếp vào `Data\` thông qua các junction nên không có bước đồng bộ hay khôi phục nào cần chạy. Lần mở sau chỉ kiểm tra junction và tạo lại nếu cần.
- **Tự khởi động cùng Windows:** mỗi lần mở, launcher đảm bảo giá trị `ZaloPortable` trong `HKCU\...\Run` trỏ đúng tới `Zalo.exe` hiện tại.
- **Dọn các mục Zalo tự đăng ký:** khi mở và khi thoát, launcher xóa `Start Menu\Programs\Zalo.lnk`, `HKCU\SOFTWARE\Classes\zalo`, `Run :: Zalo`. Chạy cả lúc mở để dọn nốt nếu phiên trước bị tắt ngang.
- **Khi thoát:** launcher chờ toàn bộ tiến trình trong `App\` và `Data\Local\ZaloPC\` đóng hẳn rồi mới dọn.
- **Không dọn máy khi thoát:** các junction và giá trị `ZaloPortable` trong `Run` vẫn còn trên máy. Zalo tự tạo lại `%APPDATA%\zmeta.json` và `%APPDATA%\z_u.txt` mỗi lần chạy, hai file này không cần lưu theo bản portable.

## Lưu ý khi chuyển sang máy Windows khác

- **Cùng máy & cùng tài khoản Windows:** Đổi ổ đĩa, tắt ngang hay cập nhật phiên bản đều giữ nguyên phiên đăng nhập và toàn bộ dữ liệu.
- **Sang máy Windows hoặc user Windows khác:** Toàn bộ dữ liệu cũ trong `Data\` vẫn được giữ lại, nhưng tệp `ZaloData\Local State` dùng Windows DPAPI (`os_crypt.encrypted_key`) gắn với máy/user cũ để mã hoá `Network\Cookies`, nên ở máy mới bạn sẽ cần **quét mã QR đăng nhập lại 1 lần**.

## Cấu trúc dự án & Build

- `Zalo.exe` — Launcher GUI biên dịch từ `Registry\ZaloLauncher.cs`, `Registry\zalo.ico` và `Registry\app.manifest`
- `.github\workflows\setup.yml` — Tự động build `Zalo.exe` trên `windows-latest`, đóng gói `ZaloPC.Portable.zip`, đưa lên release `setup` và quét VirusTotal (cần secret `VT_API_KEY`, link báo cáo được ghi vào release notes)

Lệnh biên dịch thủ công trên Windows (.NET Framework 4.x):

```powershell
& "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ `
  /win32icon:"Registry\zalo.ico" `
  /win32manifest:"Registry\app.manifest" `
  /reference:System.IO.Compression.FileSystem.dll `
  /reference:System.Web.Extensions.dll `
  /out:"Zalo.exe" `
  "Registry\ZaloLauncher.cs"
```
