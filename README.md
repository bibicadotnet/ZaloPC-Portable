![sgODaA5K](https://img.bibica.net/sgODaA5K.png)

# ZaloPC Portable

Phiên bản viết lại dựa theo bản của thành viên [chín hai](https://voz.vn/u/chin-hai.1704367/) trên [VOZ](https://voz.vn/t/zalopc-portable.1064415/).

* ZaloPC Portable giúp chạy Zalo trực tiếp từ một thư mục riêng, không cần cài đặt
* Dữ liệu Zalo được lưu trong thư mục `Data\`, nên dễ dàng sao lưu hoặc chuyển sang máy khác
* **Chạy không cần quyền Administrator**

## Tải và sử dụng

1. Tải [ZaloPC.Portable.zip](https://github.com/bibicadotnet/ZaloPC-Portable/releases/download/setup/ZaloPC.Portable.zip)
2. Giải nén file vừa tải vào ổ D hoặc ổ E (tránh để ở ổ C vì khi cài lại Windows sẽ bị xóa)
3. Ở lần chạy đầu tiên, chạy file `update.bat` để tải bản Zalo PC mới nhất về
![2MCb8d1Y](https://img.bibica.net/2MCb8d1Y.png)
4. Chạy file `Zalo.exe` để đăng nhập và dùng bình thường

> Lần đầu chạy `update.bat`, Windows có thể hỏi xác nhận vì file tải từ Internet, chọn Run. Sau đó `update.bat` tự gỡ dấu này cho các file còn lại. Muốn không bị hỏi ngay từ đầu: trước khi giải nén, nhấp phải file zip → Properties → tích **Unblock** (chỉ hiện khi file có dấu, và chỉ hiệu quả khi giải nén bằng Explorer của Windows).

> Bắt buộc sử dụng ổ đĩa định dạng NTFS. FAT32 và exFAT không hỗ trợ liên kết thư mục (Junction Point).

Muốn Zalo tự khởi động cùng Windows, chạy `add_to_startup.bat`.

* Khi chuyển sang thiết bị khác (hoặc cài mới Windows), cần đăng nhập (quét mã QR) lại theo chính sách bảo mật của Zalo

## Cập nhật

Khi muốn cập nhật Zalo lên phiên bản mới nhất, chỉ cần chạy lại:

```
update.bat
```

Mỗi lần chạy, `update.bat` còn tự làm thêm các việc sau:

* Tự tải bản `update.bat` mới nhất từ repo (nếu khác bản đang dùng thì thay thế rồi chạy lại). Mọi chỉnh sửa tự làm trong `update.bat` sẽ bị ghi đè
* Gỡ dấu "tải từ Internet" của các file trong thư mục gốc và `Registry\`, để Windows không hỏi xác nhận khi `Zalo.exe` gọi các file `.bat`
* Kiểm tra `Zalo.exe` (launcher) còn đúng bản gốc (~127 KB) hay không. Nếu bị thay đổi, tự tải lại bản gốc, giữ file bị thay dưới tên `Zalo.exe.replaced`, và đặt `Zalo.exe` ở chế độ chỉ đọc

> Bản `update.bat` cũ (trước ngày 30/11/2026) chưa có các tính năng trên. Nếu đang dùng bản cũ, hãy tải lại `ZaloPC.Portable.zip` và chép đè `update.bat` một lần, những lần sau sẽ tự cập nhật.

## Cấu trúc thư mục

```text
ZaloPC Portable/
├── Zalo.exe               ← Launcher (~127 KB), không phải Zalo gốc
├── Zalo.ini               ← Cấu hình cho launcher
├── update.bat             ← Cập nhật Zalo, tự cập nhật chính nó, kiểm tra Zalo.exe
├── add_to_startup.bat     ← Thêm Zalo vào danh sách tự khởi động
├── App/                   ← Toàn bộ file Zalo gốc
├── Data/                  ← Toàn bộ dữ liệu Zalo
│   ├── Roaming/ZaloData/              ← Tin nhắn, tài khoản, cài đặt
│   ├── Local/ZaloPC/                  ← Cache, dữ liệu tạm
│   └── Documents/Zalo Received Files/ ← File nhận qua Zalo
└── Registry/
    └── a.reg              ← Bản sao lưu Registry của Zalo
```

**Dữ liệu cá nhân nằm trong `Data\`**, vì vậy có thể sao lưu hoặc copy thư mục Portable sang máy khác.

## Nguồn Zalo

ZaloPC trong repo được đóng gói tự động từ package **`VNGCorp.Zalo` trên [winget-pkgs](https://github.com/microsoft/winget-pkgs)**, không chỉnh sửa file Zalo.

GitHub Actions kiểm tra phiên bản mới mỗi **6 giờ**, vì vậy bản trên repo có thể chậm hơn bản chính thức tối đa khoảng 6 giờ.

## Cảnh báo và từ chối trách nhiệm

Dù source code đều công khai, nhưng nếu bạn vẫn thấy lấn cấn, không an tâm, hãy [fork](https://github.com/bibicadotnet/ZaloPC-Portable/fork) dự án về tài khoản của bạn, chạy workflows, sửa lại đường dẫn trong `update.bat` tới dự án của bạn, rồi dùng cá nhân, tất cả mọi thứ đều do bạn tự quản trị
