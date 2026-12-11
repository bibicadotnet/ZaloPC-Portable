![0EAYHWJE](https://img.bibica.net/0EAYHWJE.png)

# ZaloPC Portable v2.0

Phiên bản ZaloPC Portable v2.0 được viết lại gần như hoàn toàn, toàn bộ dự án chỉ còn 1 file `Zalo.exe` có dung lượng 22.5KB.

## Ưu điểm

- Chạy Zalo PC trực tiếp từ một thư mục riêng, không cần cài đặt, dễ dàng sao lưu hoặc chuyển sang máy khác.
- Khi cài lại Windows, không lo bị mất tin nhắn hay file cũ, không cần chờ đồng bộ từ điện thoại sang máy tính.
- Chạy không cần quyền Administrator.

## Hướng dẫn cài đặt nhanh

1. Tải file [ZaloPC.Portable.zip](https://zalo.bibica.net/setup/ZaloPC.Portable.zip) (hoặc từ [GitHub Releases](https://github.com/bibicadotnet/ZaloPC-Portable/releases/download/setup/ZaloPC.Portable.zip)).
2. Giải nén vào **ổ D hoặc ổ E** (tránh để ở ổ C vì khi cài lại Windows sẽ bị xóa).
3. Lần chạy đầu tiên: nếu chưa có thư mục `App\`, `Zalo.exe` sẽ tự tải bản ZaloPC mới nhất từ `zalo.bibica.net` (Cloudflare Pages, chuyển tiếp tới [GitHub Releases](https://github.com/bibicadotnet/ZaloPC-Portable/releases)), giải nén vào `App\` và khởi chạy.
4. Tự động cập nhật: mỗi lần mở `Zalo.exe`, launcher đọc `https://zalo.bibica.net/latest-versions.json` để biết phiên bản mới nhất (timeout 4 giây, không gọi GitHub API nên không bị giới hạn rate limit).
   - Nếu có bản mới hơn sẽ tự tải và cập nhật `App\`.
   - Nếu không có mạng sẽ bỏ qua và mở thẳng bản hiện có.
5. Khởi động cùng Windows:
   - Mỗi lần mở, `Zalo.exe` tự ghi đường dẫn của chính nó vào `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (giá trị `ZaloPortable`).
   - Nếu đổi thư mục, chỉ cần chạy `Zalo.exe` một lần ở vị trí mới là đường dẫn tự cập nhật.
   - Muốn tắt, vô hiệu hóa ZaloPC Portable Launcher trong Task Manager → Startup apps.

## Cách ZaloPC Portable v2.0 hoạt động

Toàn bộ vòng đời mở/tắt được điều phối trực tiếp bên trong `Zalo.exe` (`Registry\ZaloLauncher.cs`) qua Win32 API:

- Chuyển hướng thư mục qua NTFS Junction:
  - `%APPDATA%\ZaloData` → `Data\Roaming\ZaloData`
  - `%LOCALAPPDATA%\ZaloPC` → `Data\Local\ZaloPC`
  - `%USERPROFILE%\Documents\Zalo Received Files` → `Data\Documents\Zalo Received Files`
  - Junction được giữ lại sau khi thoát. Nếu junction trỏ sai chỗ (đổi ổ đĩa, đổi thư mục) hoặc trỏ vào ổ không còn tồn tại, lần chạy sau sẽ tự xóa và tạo lại.
  - Nếu thư mục gốc trên máy đang là thư mục thật, lần chạy đầu sẽ đổi tên thành `*_bak` và không khôi phục lại. Nếu `*_bak` đã tồn tại thì dùng tên `*_bak_yyyyMMdd_HHmmss`, không xóa bản sao lưu nào.
- Tắt ngang / mất điện / cập nhật: Zalo ghi dữ liệu trực tiếp vào `Data\` thông qua các junction nên không có bước đồng bộ hay khôi phục nào cần chạy. Lần mở sau chỉ kiểm tra junction và tạo lại nếu cần.
- Dọn các mục Zalo tự đăng ký: khi mở và khi thoát, launcher xóa `Start Menu\Programs\Zalo.lnk`, `HKCU\SOFTWARE\Classes\zalo`, `Run :: Zalo`. Chạy cả lúc mở để dọn nốt nếu phiên trước bị tắt ngang.
- Khi thoát: launcher chờ toàn bộ tiến trình trong `App\` và `Data\Local\ZaloPC\` đóng hẳn rồi mới dọn.
- Không dọn máy khi thoát: các junction và giá trị `ZaloPortable` trong `Run` vẫn còn trên máy. Zalo tự tạo lại `%APPDATA%\zmeta.json` và `%APPDATA%\z_u.txt` mỗi lần chạy, hai file này sau khi kiểm tra thì thấy không cần lưu lại.

## Lưu ý khi chuyển sang máy Windows khác

- Cùng máy & cùng tài khoản Windows: đổi ổ đĩa, tắt ngang hay cập nhật phiên bản đều giữ nguyên phiên đăng nhập và toàn bộ dữ liệu.
- Sang máy Windows hoặc user Windows khác: toàn bộ dữ liệu cũ trong `Data\` vẫn được giữ lại, nhưng tệp `ZaloData\Local State` dùng Windows DPAPI (`os_crypt.encrypted_key`) gắn với máy/user cũ để mã hoá `Network\Cookies`, nên ở máy mới bạn sẽ cần **quét mã QR đăng nhập lại 1 lần**.

## Cấu trúc dự án & Build

- `Zalo.exe`: launcher GUI biên dịch từ `Registry\ZaloLauncher.cs`, `Registry\zalo.ico` và `Registry\app.manifest`.
- `.github\workflows\setup.yml`: tự động build `Zalo.exe` trên `windows-latest`, đóng gói `ZaloPC.Portable.zip`, đưa lên release `setup` và quét VirusTotal (cần secret `VT_API_KEY`, link báo cáo được ghi vào release notes).
- `.github\workflows\main.yml`: mỗi 6 giờ kiểm tra phiên bản Zalo mới trên winget-pkgs, nếu chưa có release tương ứng thì tự đóng gói và tạo release `Zalo-x.y.z`, đồng thời upload `latest-versions.json` lên release `setup` để launcher biết bản mới nhất.
- `public\`: trang Cloudflare Pages tại `zalo.bibica.net` (Build command để trống, Build output directory là `public`).
  - `index.html`: trang giới thiệu và link tải.
  - `_worker.js`: chuyển tiếp các đường dẫn `.zip` tới GitHub Releases.
  - `latest-versions.json` và `launcher.json` không nằm trong repo: `main.yml` / `setup.yml` upload lên release `setup`, `_worker.js` chuyển tiếp `/latest-versions.json` và `/launcher.json` tới đó (không commit nên không bị lệch khi push từ máy).

Lệnh biên dịch thủ công trên Windows (.NET Framework 4.x):

```powershell
& "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ `
  /win32icon:"Registry\zalo.ico" `
  /win32manifest:"Registry\app.manifest" `
  /reference:System.IO.Compression.FileSystem.dll `
  /out:"Zalo.exe" `
  "Registry\ZaloLauncher.cs"
```

## Cảnh báo và từ chối trách nhiệm

Dù source code công khai, nhưng nếu bạn vẫn thấy lấn cấn, không an tâm, hãy [fork](https://github.com/bibicadotnet/ZaloPC-Portable/fork) dự án về tài khoản của bạn, chạy workflows, tạo một dự án Cloudflare Pages riêng trỏ tới thư mục `public`, sửa `BaseUrl` trong `Registry\ZaloLauncher.cs` và đường dẫn repo trong `public\_worker.js` tới tài khoản của bạn, rồi dùng cá nhân, tất cả mọi thứ đều do bạn tự quản trị.

Trên phiên bản ZaloPC Portable v2.0, Antivirus mặc định của Windows không đánh giá nhầm là virus, nhưng nó đang gửi mẫu lên cloud liên tục, hi vọng sau 3-5 ngày Windows sẽ kiểm tra xong.

## Kết luận

Ý tưởng ban đầu của bản ZaloPC Portable là để sau nhiều năm sử dụng, có cài mới lại Windows, đổi sang thiết bị khác, các hình ảnh, file, log chat vẫn còn đầy đủ... nhưng không chắc lắm về hiệu quả thực tế, vì cách Zalo quản lý dữ liệu rất phức tạp và chính sách thay đổi theo từng thời kì.

Cụ thể hiện tại như sau:

- Trên iOS, dữ liệu nếu được backup 100% sẽ lưu lại được toàn bộ.
- Trên WEB, chỉ lưu các tin nhắn trong 14 ngày (quá 14 ngày các tin nhắn cũ sẽ bị xóa).
- Trên Android theo một số comment, chỉ lưu trong 1 năm (kể cả bạn có dữ liệu đang chứa sẵn trong thiết bị, nhưng tin nhắn > 1 năm vẫn không hiện ra), vấn đề này thì không chắc lắm vì tác giả không dùng Android.

Trên bản Zalo PC, là sản phẩm của dự án này, không chắc Zalo cho phép lưu trong bao lâu? Hi vọng sẽ hiển thị đầy đủ như bản trên iOS.
