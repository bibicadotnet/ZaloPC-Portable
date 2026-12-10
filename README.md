# ZaloPC Portable

Phiên bản Zalo PC chạy dạng Portable trên Windows, toàn bộ dữ liệu tài khoản, tin nhắn, tệp nhận và cấu hình được lưu tập trung trong thư mục `Data\` và `Registry\`.

## Tải về

- **Tải bản Portable mới nhất:** [ZaloPC.Portable.zip](https://github.com/bibicadotnet/ZaloPC-Portable/releases/download/setup/ZaloPC.Portable.zip)
- **Trang Releases (gồm các bản Zalo đóng gói sẵn cho launcher tự tải):** [GitHub Releases](https://github.com/bibicadotnet/ZaloPC-Portable/releases)

## Cách sử dụng

1. Giải nén và chạy **`Zalo.exe`** ở thư mục gốc *(không chạy trực tiếp `App\Zalo.exe`)*.
2. **Lần chạy đầu tiên:** Nếu chưa có thư mục `App\`, `Zalo.exe` sẽ tự tải bản ZaloPC mới nhất từ GitHub Releases, giải nén vào `App\` và khởi chạy.
3. **Tự động cập nhật:** Mỗi lần mở `Zalo.exe`, launcher kiểm tra phiên bản mới trên GitHub (timeout 4 giây). Nếu có bản mới hơn sẽ tự tải và cập nhật `App\`; nếu không có mạng sẽ bỏ qua và mở thẳng bản hiện có.
4. **Khởi động cùng Windows:** Chạy `add_to_startup.bat` để tạo shortcut trong thư mục `Startup` trỏ tới `Zalo.exe`.

## Cơ chế hoạt động

Toàn bộ vòng đời mở/tắt được điều phối tuần tự bởi `Zalo.exe` (`Registry\ZaloLauncher.cs`) và `Registry\zalo_env.ps1`:

- **Chuyển hướng thư mục qua NTFS Junction:**
  - `%APPDATA%\ZaloData` → `Data\Roaming\ZaloData`
  - `%LOCALAPPDATA%\ZaloPC` → `Data\Local\ZaloPC`
  - `%USERPROFILE%\Documents\Zalo Received Files` → `Data\Documents\Zalo Received Files`
- **Đồng bộ cấu hình & Registry:**
  - Đồng bộ `%APPDATA%\zmeta.json`, `%APPDATA%\z_u.txt` ↔ `Data\Roaming\`
  - Đồng bộ `HKCU\Software\vng.zalo.pc` ↔ `Registry\a.reg`
- **An toàn khi tắt ngang / cập nhật:**
  - Nếu phiên trước bị tắt ngang hoặc crash (`Data\.session_active` còn tồn tại trên cùng máy), lần chạy sau sẽ tự lưu ngược trạng thái mới hơn trên máy vào `Data\`/`Registry\` thay vì ghi đè bằng bản cũ.
  - Khi thoát, launcher chờ toàn bộ tiến trình trong `App\` và `Data\Local\ZaloPC\` đóng hẳn mới tháo junction, khôi phục thư mục gốc trên máy (nếu có) và dọn `Start Menu\Programs\Zalo.lnk`, `HKCU\SOFTWARE\Classes\zalo`, `Run :: Zalo`.

## Lưu ý khi chuyển sang máy Windows khác

- **Cùng máy & cùng tài khoản Windows:** Đổi ổ đĩa, tắt ngang hay cập nhật phiên bản đều giữ nguyên phiên đăng nhập và toàn bộ dữ liệu.
- **Sang máy Windows hoặc user Windows khác:** Toàn bộ dữ liệu cũ trong `Data\` vẫn được giữ lại, nhưng tệp `ZaloData\Local State` dùng Windows DPAPI (`os_crypt.encrypted_key`) gắn với máy/user cũ để mã hoá `Network\Cookies`, nên ở máy mới bạn sẽ cần **quét mã QR đăng nhập lại 1 lần**.

## Cấu trúc dự án & Build

- `Zalo.exe` — Launcher GUI biên dịch từ `Registry\ZaloLauncher.cs` và `Registry\zalo.ico`
- `add_to_startup.bat` — Thêm `Zalo.exe` vào Startup của Windows
- `Registry\zalo_env.ps1` — Script xử lý `Setup`, `Verify`, `Cleanup`
- `Registry\a.reg` — Lưu khóa `HKCU\Software\vng.zalo.pc`
- `.github\workflows\setup.yml` — Tự động build `Zalo.exe` trên `windows-latest` và đóng gói `ZaloPC.Portable.zip`

Lệnh biên dịch thủ công trên Windows (.NET Framework 4.x):

```powershell
& "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ `
  /win32icon:"Registry\zalo.ico" `
  /reference:System.IO.Compression.FileSystem.dll `
  /reference:System.Web.Extensions.dll `
  /out:"Zalo.exe" `
  "Registry\ZaloLauncher.cs"
```
