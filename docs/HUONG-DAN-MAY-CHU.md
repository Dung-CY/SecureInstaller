# Hướng dẫn cài và vận hành máy chủ SecureInstaller

Tài liệu này dành cho cán bộ CNTT của trung tâm: cài máy chủ trong mạng LAN, chuyển kho phần mềm và dữ liệu cũ (thư mục USB) lên máy chủ, cấp thư mục cài cho máy trạm, phát hành bản mới, sao lưu và xử lý sự cố.

Quy ước trong tài liệu (thay bằng giá trị của đơn vị mình):

| Ký hiệu | Ý nghĩa | Ví dụ |
|---|---|---|
| `may-chu.local` | Tên hoặc địa chỉ IP mà máy trạm dùng để gọi máy chủ | `192.168.1.10` |
| `C:\SecureInstallerServer` | Thư mục chương trình máy chủ (chép từ máy đóng gói sang) | |
| `D:\SecureInstallerData` | Thư mục dữ liệu máy chủ, nằm trên ổ dữ liệu riêng | |
| `E:\SecureInstaller` | Thư mục kho cũ (bản USB đang dùng, có thư mục `vault` bên trong) | |
| `D:\Claude Code\SecureInstaller` | Mã nguồn trên máy đóng gói (máy có .NET SDK 8) | |
| `<mã ghim>` | Mã ghim chứng chỉ do `install-server.ps1` in ra | |

Mọi lệnh PowerShell dưới đây giữ nguyên dấu ngoặc kép quanh đường dẫn (đường dẫn có dấu cách hoặc tiếng Việt vẫn chạy đúng).

---

## 0. Làm nhanh bằng các tệp bấm chạy

Không cần gõ lệnh: các mục sau chỉ để tra khi cần hiểu kỹ hoặc khi có lỗi.

| Tệp (bấm đúp) | Nằm ở | Chạy trên | Làm gì |
|---|---|---|---|
| `MAY-CHU.cmd` | thư mục máy chủ đã đóng gói | máy chủ | Bảng chọn: 1 cài hoặc cập nhật, 2 kiểm tra máy chủ và mạng, 3 tạo `server.json`, 4 sao lưu. Tự xin quyền quản trị |
| `DUA-KHO-LEN.cmd` | `SecureInstaller-BoQuanTri` | máy quản trị | Đưa kho cũ lên máy chủ (mục 3.1 và 3.2 trong một lần) |
| `KIEM-TRA-MANG.cmd` | cả hai thư mục trên | máy bất kỳ | Kiểm tra tên miền, mất gói, cổng, chứng chỉ, tốc độ tải; có cách xử lý cho từng lỗi. Chỉ đọc |
| `CAI-PROXY.sh` | thư mục máy chủ đã đóng gói | máy proxy nginx (Linux) | Chuyển tiếp cổng 8443 tới máy chủ (mục 2.2) |

Thứ tự khi cài mới:
1. Chép thư mục máy chủ sang máy chủ, bấm `MAY-CHU.cmd`, chọn **1**. Nhấn Enter để lấy giá trị gợi ý; nhập mật khẩu quản trị hai lần.
2. Chép `C:\SecureInstallerServer\server.json` vào `SecureInstaller-BoQuanTri` trên máy quản trị, bấm `DUA-KHO-LEN.cmd`.
3. Trên máy chủ, `MAY-CHU.cmd` › **3**. Tệp `server.json` lúc này mới dùng được cho máy trạm (mục 4).
4. Trên một máy trạm, để `server.json` cạnh `KIEM-TRA-MANG.cmd` và `Kiem-tra-mang.ps1` rồi bấm chạy.

Cập nhật máy chủ: chép thư mục bản mới vào **chỗ khác** (ví dụ `C:\Temp\si-server-moi`), bấm `MAY-CHU.cmd` trong đó, chọn **1**. Dữ liệu, chứng chỉ và địa chỉ được giữ nguyên.

## 1. Chuẩn bị máy chủ

1. Tạo máy ảo Windows Server trên Proxmox: 4 vCPU, 8 GB RAM, một ổ hệ thống và **một ổ dữ liệu riêng** (dùng cho `D:\SecureInstallerData`).
2. Đặt **IP tĩnh** cho máy chủ, bật **Remote Desktop** để quản trị từ xa.
3. Chạy **Windows Update** đến khi không còn bản cập nhật nào.
4. Chọn tên hoặc địa chỉ mà máy trạm sẽ dùng (`may-chu.local` hoặc IP tĩnh). Tên này được ghi vào chứng chỉ và vào `server.json` của máy trạm, nên chọn một lần cho ổn định.
5. Tắt máy ảo và chụp **snapshot sạch** trên Proxmox (để quay lại khi cài thử bị lỗi).

> **Không bao giờ** đặt thư mục dữ liệu máy chủ (`-DataDir`) bên trong `%ProgramData%\SecureInstaller`: thư mục đó là của chương trình máy trạm (cài tạm, cập nhật, nhật ký). Thư mục dữ liệu mặc định của máy chủ khi `appsettings.json` không ghi `DataDir` lại chính là `%ProgramData%\SecureInstaller\server`, nên luôn để `appsettings.json` do `install-server.ps1` ghi (mục 2.1).

## 2. Đóng gói và cài máy chủ

**Trên máy đóng gói** (máy có mã nguồn và .NET SDK 8):

1. Đóng gói chương trình máy chủ:

   ```powershell
   powershell -ExecutionPolicy Bypass -File "D:\Claude Code\SecureInstaller\build\build-server.ps1" -Out "D:\temp\si-server"
   ```

   Thư mục `D:\temp\si-server` chứa `Installer.Server.exe`, `appsettings.json` và `install-server.ps1`.
2. Chép **cả thư mục** sang máy chủ, ví dụ thành `C:\SecureInstallerServer`. Đây là chỗ chương trình chạy lâu dài (dịch vụ chạy thẳng từ đây), không để trên USB.

**Trên máy chủ**, mở PowerShell bằng **Run as administrator**:

3. Chạy script cài:

   ```powershell
   cd "C:\SecureInstallerServer"
   powershell -ExecutionPolicy Bypass -File ".\install-server.ps1" -DataDir "D:\SecureInstallerData" -Port 8443 -Admin admin -Address "may-chu.local"
   ```

   Script làm lần lượt:
   - tạo `D:\SecureInstallerData`, chỉ cho SYSTEM và Administrators truy cập;
   - tạo chứng chỉ HTTPS tự ký (10 năm) cho `may-chu.local` và ghi `appsettings.json`;
   - **hỏi mật khẩu** cho tài khoản quản trị `admin` (nhập hai lần; chỉ hỏi ở lần cài đầu, khi thư mục dữ liệu chưa có cơ sở dữ liệu);
   - tạo dịch vụ Windows **SecureInstallerServer** (tự chạy khi khởi động) và chạy nó;
   - mở tường lửa: quy tắc **SecureInstaller Server**, TCP cổng 8443, chiều vào;
   - in ra dòng `Mã ghim chứng chỉ: ...` — **chép lại mã ghim này**, các lệnh `push-server` / `push-data` cần nó;
   - ghi `C:\SecureInstallerServer\server.json` (chưa dùng được cho máy trạm cho tới bước 3.3).
4. Kiểm tra dịch vụ đang chạy:

   ```powershell
   Get-Service SecureInstallerServer
   ```

   Cột Status phải là `Running`.
5. Từ một máy trạm, kiểm tra thông cổng:

   ```powershell
   Test-NetConnection may-chu.local -Port 8443
   ```

   Dòng `TcpTestSucceeded` phải là `True`.

Lưu ý:
- **Máy chủ không có cách lấy lại mật khẩu quản trị.** Mật khẩu này còn mở khóa ký của kho: mất mật khẩu là không ký được kho nữa. Hãy cất mật khẩu ở nơi an toàn.
- Máy chủ chỉ có **một** tài khoản quản trị.
- Chạy lại `install-server.ps1` được: script dừng dịch vụ, cập nhật rồi chạy lại, không bao giờ xóa thư mục dữ liệu, giữ chứng chỉ cũ (chứng chỉ được tìm qua `CertThumbprint` trong `appsettings.json` hiện có). Mỗi lần chạy lại **luôn ghi đè** `appsettings.json` và `server.json`, nên:
  - luôn truyền **đúng** `-DataDir`, `-Port`, `-Address` như lần đầu (bỏ trống thì script dùng giá trị mặc định `D:\SecureInstallerData`, `8443`, tên máy);
  - sau đó chạy lại lệnh `client-config` ở bước 3.3 trước khi chép `server.json` cho máy trạm.

### 2.1. Cập nhật chương trình máy chủ (bản máy chủ mới)

Luôn cập nhật chương trình máy chủ **trước** khi phát hành bản SecureInstaller mới hơn cho máy trạm (mục 6).

**Không** chép đè cả thư mục đóng gói mới lên `C:\SecureInstallerServer`: `appsettings.json` đi kèm bản mới không có `CertThumbprint` và `DataDir`, script sẽ tạo **chứng chỉ mới** (mọi máy trạm mất kết nối, phải chép tay `server.json` như mục 7.2) và máy chủ có thể dùng thư mục dữ liệu mặc định. Hơn nữa `Installer.Server.exe` bị khóa khi dịch vụ đang chạy.

Trên máy chủ, PowerShell **Run as administrator** (bản mới đã chép sang, ví dụ `C:\Temp\si-server-moi`):

1. Ghi lại mã ghim hiện tại:

   ```powershell
   cd "C:\SecureInstallerServer"
   .\Installer.Server.exe pin --thumbprint ((Get-Content .\appsettings.json -Raw | ConvertFrom-Json).SecureInstaller.CertThumbprint)
   ```

2. Dừng dịch vụ và chép tệp mới, **trừ** `appsettings.json` và `server.json`:

   ```powershell
   Stop-Service SecureInstallerServer
   robocopy "C:\Temp\si-server-moi" "C:\SecureInstallerServer" /E /XF appsettings.json server.json
   ```

3. Chạy lại script với **đúng** các tham số cũ (không có `-NewCert`):

   ```powershell
   powershell -ExecutionPolicy Bypass -File ".\install-server.ps1" -DataDir "D:\SecureInstallerData" -Port 8443 -Admin admin -Address "may-chu.local"
   ```

4. So dòng `Mã ghim chứng chỉ: ...` in ra với mã ở bước 1: **phải giống hệt**. Khác thì chứng chỉ đã đổi — làm tiếp mục 7.2.
5. Chạy lại `client-config` (bước 3.3).

### 2.2. Máy chủ đứng sau proxy (nginx), và vì sao vẫn dùng HTTPS

**Vẫn dùng HTTPS; bỏ HTTPS không nhanh hơn.** Đo trên máy ảo: tải gói cập nhật qua HTTPS đạt khoảng 300 MB/giây, trong khi mạng LAN 1 Gbps chỉ chở được khoảng 120 MB/giây. Mật khẩu đăng nhập, khóa mở gói phần mềm và thông tin máy đi qua đường này, nên máy trạm chỉ nói chuyện HTTPS và không có tùy chọn tắt.

**Proxy phải chuyển tiếp nguyên kết nối** (khối `stream`), không dùng trang kiểu `proxy_pass http://...` trong `sites-available`. Máy trạm chỉ nhận đúng chứng chỉ của máy chủ; proxy tự mở HTTPS bằng chứng chỉ khác thì máy trạm báo `Máy chủ không đúng chứng thư đã cấu hình — không kết nối.`

1. Chép `CAI-PROXY.sh` sang máy proxy, chạy bằng root (thay bằng IP của máy chủ SecureInstaller):

   ```bash
   bash CAI-PROXY.sh 192.168.1.10
   ```

   Script thêm tệp `/etc/nginx/secureinstaller-stream.conf` và một dòng ở cuối `nginx.conf`. Các trang đang chạy không đổi; cấu hình sai thì tự trả lại như cũ. Gỡ: `bash CAI-PROXY.sh --go`.
2. Khi cài máy chủ, nhập cả hai địa chỉ, cách nhau dấu phẩy; máy trạm thử lần lượt từ trái sang. Máy trạm gọi thẳng được máy chủ: **IP trước, tên miền sau** (`192.168.1.10, may-chu.local`). Máy trạm chỉ ra được proxy: **tên miền trước, IP sau**. Máy chủ đã cài rồi thì thêm ở **Quản trị › Máy chủ** (mục 7.1).
3. Kiểm tra từ một máy trạm bằng `KIEM-TRA-MANG.cmd`.

Máy trạm nào gọi thẳng được IP của máy chủ thì không cần đi qua proxy: thêm một chặng là thêm một chỗ có thể hỏng.

## 3. Đưa kho lên máy chủ

Làm trên **máy quản trị** (máy Windows nối được tới máy chủ, có thư mục kho cũ `E:\SecureInstaller`). Dùng `SecureInstaller.Packager.exe` của **bản mới** (trong `tools` của thư mục máy trạm đóng gói ở mục 4, ví dụ `D:\temp\si-client\SecureInstaller\tools`); bản Packager cũ trong USB chưa có các lệnh này. Kho cũ chỉ được **đọc**, không bị sửa.

### 3.1. Đẩy kho phần mềm và tài khoản: `push-server`

```powershell
& "D:\temp\si-client\SecureInstaller\tools\SecureInstaller.Packager.exe" push-server "E:\SecureInstaller" --server may-chu.local --port 8443 --pin "<mã ghim>" --user admin --server-user admin --out-passwords "D:\mat-khau-tam.csv"
```

- `--user`: tài khoản **quản trị kho cũ**; `--server-user`: tài khoản quản trị máy chủ (tạo ở mục 2). Lệnh hỏi `Mật khẩu: ` (kho cũ) rồi `Mật khẩu quản trị máy chủ: `.
- Lệnh chuyển phần mềm, gói cài, tài liệu, thư mục `DuLieu` và tài khoản. Tài khoản quản trị kho cũ (`--user`) không được chuyển (máy chủ đã có quản trị riêng); **mọi tài khoản khác** của kho cũ thành **Cán bộ trung tâm** với một mật khẩu tạm.
- Mật khẩu tạm được ghi vào tệp `--out-passwords` (CSV: Tên đăng nhập, Vai trò, Mật khẩu tạm). Mỗi người đổi mật khẩu ở lần đăng nhập đầu. **Phát mật khẩu cho từng người xong thì xóa tệp này.**
- Chạy lại (ví dụ lần trước bị dừng giữa chừng) phải dùng **tên tệp mới** cho `--out-passwords` — lệnh không ghi đè tệp có sẵn (`Tệp ... đã có — chọn tên tệp khác (không ghi đè).`). Khi đó dùng mật khẩu trong tệp mới nhất và xóa tệp cũ.
- Các thông báo có thể gặp:
  - `Máy chủ đã có kho — chỉ nhập vào máy chủ còn trống.` — máy chủ đã nhận kho rồi, không đẩy lại.
  - `Tên admin trùng tài khoản quản trị của máy chủ — đổi tên tài khoản trong kho cũ rồi nhập lại.` — kho cũ có một tài khoản (không phải `--user`) trùng tên quản trị máy chủ.
- Sau khi lệnh xong, tài khoản quản trị máy chủ còn bị giữ phiên tới 3 phút: nếu đăng nhập chương trình bằng `admin` từ máy khác ngay lúc đó bị từ chối, chờ 3 phút rồi thử lại.

### 3.2. Đẩy dữ liệu còn lại: `push-data`

Chạy ngay sau `push-server`, cùng kho cũ:

```powershell
& "D:\temp\si-client\SecureInstaller\tools\SecureInstaller.Packager.exe" push-data "E:\SecureInstaller" --server may-chu.local --port 8443 --pin "<mã ghim>" --user admin --server-user admin
```

- Chuyển: Dữ liệu tổng (cả bản sao lưu), danh sách chờ duyệt, danh sách bỏ qua, danh sách máy đã xóa, Sổ sửa chữa, sổ máy quét và nhật ký (giữ nguyên tên người dùng gốc).
- **Không** chuyển: bộ nhớ quét của từng máy trong `%ProgramData%`, và nhật ký mà máy trạm còn giữ ở thư mục dự phòng riêng của nó (`%ProgramData%\SecureInstaller\logs` trên từng máy).
- Xong lệnh in một dòng `Đã nhập: Dữ liệu tổng ... máy (bản sao lưu ...), chờ duyệt ..., bỏ qua ..., đã xóa ..., sổ sửa chữa ..., sổ máy quét ..., nhật ký ....` Dòng nào trong CSV cũ không đọc được thì bị bỏ qua và được đếm (`Bỏ qua ... dòng không đọc được hoặc máy chủ không nhận ...`), lệnh vẫn chạy tiếp.
- Thông báo có thể gặp:
  - `Máy chủ chưa có kho này. Chạy push-server với cùng kho cũ trước rồi mới chạy push-data.`
  - `Dữ liệu tổng trong kho cũ không đọc được (sai chữ ký). Hãy khôi phục bản sao lưu trong Danh sách máy của kho cũ rồi nhập lại.` — không có gì được gửi lên.
  - `Máy chủ đã có Dữ liệu tổng hoặc Sổ sửa chữa. Chỉ nhập vào máy chủ còn trống; nếu lần nhập trước bị dừng giữa chừng, chạy lại với --continue.`
  - `Dữ liệu tổng trên máy chủ đã thay đổi sau lần nhập trước (máy chủ đã được dùng). Không nhập lại kho cũ để khỏi ghi đè dữ liệu mới.` — không có gì được gửi lên.
- **Chạy `push-data` ngay sau `push-server`, trên mạng LAN, trước khi phát thư mục máy trạm** (mục 4): máy trạm đăng nhập giữa hai lệnh có thể bị dòng chờ duyệt cũ của kho thay dòng của nó; qua đường mạng chậm, mỗi lô nhật ký có thể quá thời gian chờ.
- **Lần nhập bị dừng giữa chừng** (mất mạng, tắt máy): chạy lại đúng lệnh trên, thêm `--continue` ở cuối. Không có dòng nào bị nhân đôi. **Chỉ dùng `--continue` ngay sau lần nhập bị dừng, trước khi mọi người bắt đầu dùng máy chủ**: nó gửi lại toàn bộ kho cũ, đè lên Sổ sửa chữa và danh sách chờ duyệt đã sửa trên máy chủ. Khi Dữ liệu tổng trên máy chủ đã đổi (đã duyệt máy), lệnh từ chối. Phải dùng **cùng tệp SecureInstaller.Packager.exe** (cùng phiên bản) như lần đầu: nhật ký được nhận diện theo phiên bản Packager, Packager khác bản sẽ gửi lại nhật ký thành bản trùng.
- Ngày của danh sách máy đã xóa được đọc theo **múi giờ của máy chạy lệnh**: chạy trên máy đặt múi giờ Việt Nam (UTC+07:00) như máy đã dùng kho cũ.
- Sau khi nhập xong, thôi ghi vào kho cũ: thay đổi làm sau đó trên kho cũ không lên máy chủ.

### 3.3. Tạo `server.json` cho máy trạm: `client-config`

Trên **máy chủ**, PowerShell **Run as administrator**:

```powershell
cd "C:\SecureInstallerServer"
.\Installer.Server.exe client-config --out "C:\SecureInstallerServer\server.json"
```

- Lệnh điền mã kho và khóa công khai vào `server.json` (giữ địa chỉ, cổng, mã ghim) và in `Đã ghi ...`.
- Nếu báo `Máy chủ chưa có kho — hãy đẩy kho lên trước (push-server).` thì làm lại bước 3.1.
- Chép tệp `C:\SecureInstallerServer\server.json` này về máy đóng gói (dùng ở mục 4).

## 4. Thư mục cho máy trạm (USB)

1. Trên máy đóng gói, đóng gói chương trình máy trạm **không có kho** (không dùng `-InitVault`), vào một thư mục mới:

   ```powershell
   powershell -ExecutionPolicy Bypass -File "D:\Claude Code\SecureInstaller\build\build-portable.ps1" -Out "D:\temp\si-client" -Version 1.0
   ```

2. Chép `server.json` (bước 3.3) vào `D:\temp\si-client\SecureInstaller\`, cạnh `SecureInstaller.exe`.
3. Chép cả thư mục `SecureInstaller` vào USB. Thư mục `SecureInstaller-BoQuanTri` bên cạnh (file Excel mẫu, `Script-mau`) chỉ dành cho quản trị viên, không chép cho máy trạm.
4. Trên mỗi máy trạm: chạy `SecureInstaller.exe` từ USB, chấp nhận UAC (cần quyền quản trị). Chương trình hiện `Đang cài SecureInstaller vào máy…`, tự cài vào `C:\Program Files\SecureInstaller`, tạo lối tắt **SecureInstaller** trên Desktop và Start menu cho mọi người dùng, rồi tự mở lại từ đó. Lần sau mở bằng lối tắt.

Lưu ý:
- Thư mục cũ hơn bản đã cài **không bao giờ hạ cấp** máy: chạy USB bản cũ chỉ mở bản đã cài.
- `server.json` đã cài **không bị thay** bởi một `server.json` cùng khóa ký trên USB (USB cũ không làm mất danh sách địa chỉ mới hơn). Chỉ khi máy chưa có `server.json` dùng được, hoặc `server.json` trên USB thuộc khóa ký khác (máy chủ dựng lại với kho khác), tệp trên USB mới được chép vào.
- Nếu cài không được, chương trình báo `Không cài được SecureInstaller vào máy: .... Hãy thử lại, hoặc dùng bản hiện tại để chạy ngay từ thư mục này.`

### 4.1. Bộ cài .msi (nên dùng khi có nhiều máy)

Một tệp `SecureInstaller-may-tram.msi` đã có sẵn `server.json` bên trong; máy trạm chỉ cần tệp này.

1. Trên máy đóng gói, sau bước 1 ở trên, tạo bộ cài gốc (lần đầu cần Internet để tải WiX 5.0.2):

   ```powershell
   powershell -ExecutionPolicy Bypass -File "D:\Claude Code\SecureInstaller\build\build-msi.ps1" -Source "D:\temp\si-client\SecureInstaller" -Out "D:\temp\si-msi" -Version 1.0
   ```

2. Chép `server.json` (bước 3.3) vào `D:\temp\si-msi`, cạnh `SecureInstaller-goc.msi`.
3. Bấm đúp `Dong-goi.cmd`. Vài giây sau có `SecureInstaller-may-tram.msi` trong cùng thư mục; màn hình in ra địa chỉ máy chủ để đối chiếu. Bước này chạy được trên máy Windows bất kỳ, không cần Internet hay quyền quản trị.
4. Cài trên máy trạm, một trong ba cách:
   - bấm đúp tệp .msi;
   - cài im lặng (PowerShell quyền quản trị): `msiexec /i SecureInstaller-may-tram.msi /qn /norestart`;
   - đẩy qua Group Policy nếu đơn vị có domain (chưa thử nghiệm).

Lưu ý:
- **Đổi `server.json`** (ví dụ sau khi đổi chứng chỉ): chép tệp mới vào thư mục, chạy lại `Dong-goi.cmd`, rồi cài tệp .msi mới đè lên. Khác với USB, .msi **luôn thay** `server.json` trên máy.
- Không phát `SecureInstaller-goc.msi`: bên trong chưa có thông tin máy chủ.
- Phần mềm vẫn tự cập nhật như mục 6. Trong danh sách chương trình của Windows, số phiên bản vẫn là của tệp .msi đã cài. Cài đè một tệp .msi cũ lên máy đã tự cập nhật thì lần mở sau máy tự lên lại bản mới.
- Gỡ bằng **Settings › Apps** hoặc `msiexec /x SecureInstaller-may-tram.msi`.

## 5. Tài khoản

Quản lý trong **Quản trị › Người dùng** (đăng nhập bằng tài khoản quản trị).

1. **Quản trị**: chỉ một tài khoản (tạo khi cài máy chủ). Màn hình báo `Máy chủ chỉ có một tài khoản quản trị — không tạo, đổi quyền hay đặt lại mật khẩu quản trị ở đây.` nếu thử tạo thêm.
2. **Cán bộ trung tâm**: các tài khoản chuyển từ kho cũ, hoặc tạo mới trong form.
3. **Cán bộ đơn vị**: gắn với một đơn vị trong danh sách **Đơn vị**; chỉ cài được phần mềm được tích cột **Cán bộ đơn vị** (nút **Cho cán bộ đơn vị thấy** ở tab Phần mềm).
4. **Khách**: khi công tắc **Chế độ khách** trong tab Người dùng bật, chương trình mở lên là vào luôn chế độ khách, không hỏi mật khẩu; ai cần quyền cao hơn bấm **Đăng nhập** ở cuối thanh bên. **Đăng xuất** quay về chế độ khách. Tắt công tắc thì chương trình mở ra màn hình đăng nhập như cũ. Khách chỉ thấy phần mềm được tích cột **Khách** (nút **Cho khách thấy**).
5. **Tạo tài khoản cho các đơn vị**: một tài khoản Cán bộ đơn vị cho mỗi đơn vị chưa có tài khoản, tất cả cùng **một mật khẩu đầu** (nhập hai lần). Mỗi người phải đổi mật khẩu ở lần đăng nhập đầu. Tên đăng nhập là tên đơn vị viết liền, không hoa, không dấu (`LamThao` → `lamthao`). Máy chủ nhớ mật khẩu đầu này (chỉ lưu dạng băm): đơn vị thêm sau đó **tự có tài khoản** với mật khẩu này. Muốn đổi mật khẩu đầu cho các đơn vị sau này thì bấm lại nút và nhập mật khẩu mới; tài khoản đã tạo không đổi. Xóa đơn vị khỏi danh sách thì tài khoản của đơn vị đó bị khóa ở lần đăng nhập sau, thêm lại đơn vị là mở lại.
6. Một tài khoản chỉ mở trên một máy một lúc. Máy treo hoặc mất điện thì sau 3 phút khóa tự hết hạn; muốn gỡ ngay, bấm **Gỡ khóa** ở dòng tài khoản đó.

## 6. Phát hành bản SecureInstaller mới

Máy trạm hỏi bản mới ngay khi mở chương trình, trong lúc màn hình đăng nhập đã hiện. Có bản mới thì sau khi người dùng bấm **Đăng nhập**, chương trình cập nhật, tự mở lại và người dùng đăng nhập lần nữa; mật khẩu chưa được gửi đi trước bước này. Máy chủ phải được cập nhật chương trình **trước** (mục 2.1), rồi mới phát hành bản mới hơn cho máy trạm.

1. **Tăng số phiên bản mỗi lần phát hành** (mặc định `1.0`; tối đa 4 phần, chỉ số và dấu chấm). Phiên bản **chỉ đi lên**: bản đã phát hành không rút lại được, chỉ thay bằng một bản cao hơn.
2. Đóng gói vào một thư mục **mới, không có kho**:

   ```powershell
   powershell -ExecutionPolicy Bypass -File "D:\Claude Code\SecureInstaller\build\build-portable.ps1" -Out "D:\temp\si-1.1" -Version 1.1
   ```

3. (Tùy chọn, cho gói nhẹ hơn) xóa `D:\temp\si-1.1\SecureInstaller\tools\BCU`: gói cập nhật không cần nó, máy trạm giữ bản BCU đang có.
4. Nén thành `.zip` (thư mục gốc `SecureInstaller\` trong zip, hoặc các tệp nằm ngay ở gốc zip đều được):

   ```powershell
   Compress-Archive -Path "D:\temp\si-1.1\SecureInstaller" -DestinationPath "D:\temp\SecureInstaller-1.1.zip"
   ```

   Gói phải có `SecureInstaller.exe` và đủ năm tệp `D3DCompiler_47_cor3.dll`, `PenImc_cor3.dll`, `PresentationNative_cor3.dll`, `vcruntime140_cor3.dll`, `wpfgfx_cor3.dll`. Gói **bị từ chối** nếu có `vault`, `logs`, `sessions`, `DuLieu`, tệp `*.csv`, `*.enc` hoặc `vault.meta` — vì **máy nào trong mạng cũng tải được gói cập nhật mà không cần đăng nhập**.
5. **Thử đúng tệp zip này trên máy ảo trước** (máy chủ thử + một máy trạm thử, xem `docs/e2e-server-checklist.md`). Rút một bản hỏng không cứu được các máy đã nhận nó; chỉ một bản cao hơn mới sửa được.
6. Trên máy quản trị: **Quản trị › Máy chủ** › **Gói cập nhật (.zip)** › **Chọn file…**, kiểm tra ô **Phiên bản** (tự điền từ gói; phải mới hơn bản đang có), bấm **Đưa lên máy chủ**. Máy quản trị giải nén gói và chạy thử chương trình trong gói (`--self-check`, tối đa 60 giây) trước khi gửi.
7. Các thông báo từ chối có thể gặp:
   - `Tệp đã chọn không phải gói .zip đọc được.`
   - `Gói không có SecureInstaller.exe (trong thư mục SecureInstaller hoặc ngay ở gốc gói).`
   - `Gói thiếu tệp ... nên máy trạm không mở được chương trình.` (thiếu một trong năm tệp `*_cor3.dll`)
   - `Gói có dữ liệu của kho (...). Máy nào trong mạng cũng tải được gói này — hãy đóng gói lại, chỉ gồm chương trình.`
   - `SecureInstaller.exe trong gói không mở được trên máy này (đã thử chạy kiểm tra) — hãy kiểm tra lại bản build.`
   - `SecureInstaller.exe trong gói là bản ..., không phải ....`
   - `Bản ... không mới hơn bản đang có trên máy chủ (...).`
   - `Gói cập nhật lớn hơn mức máy chủ cho phép.` (tối đa 1 GiB)
   - Gửi lên bị dừng nếu 60 giây không có tiến triển (mạng chập chờn): bấm gửi lại.
8. Ở máy trạm: lần mở chương trình kế tiếp, sau khi bấm **Đăng nhập**, hiện `Đang cập nhật SecureInstaller lên bản ...…`, tải về (không bỏ qua được), thay từng tệp rồi mở lại. Nếu lỗi: `Không cập nhật được SecureInstaller: .... Hãy thử lại hoặc báo quản trị.` với hai nút **Thử lại** / **Dùng bản hiện tại**.

Lưu ý:
- Lỡ phát hành một số phiên bản quá cao là **vĩnh viễn**: các bản sau phải cao hơn số đó (cách gỡ duy nhất: xóa `%ProgramData%\SecureInstaller\client-state.dat` trên mọi máy).
- Gói cũ trên máy chủ không tự xóa (chiếm dần ổ dữ liệu).

## 7. Đổi địa chỉ máy chủ, đổi chứng chỉ

### 7.1. Đổi hoặc thêm địa chỉ (cùng máy chủ, cùng chứng chỉ)

1. **Quản trị › Máy chủ** › ô **Địa chỉ máy chủ**: mỗi dòng một địa chỉ (tên hoặc IP); máy trạm thử lần lượt từ trên xuống. Sửa **Cổng** nếu cần. Bấm **Lưu danh sách**.
2. Máy trạm nhận danh sách mới ở **lần đăng nhập sau** và dùng nó từ **lần mở kế tiếp**.
3. **Giữ địa chỉ cũ hoạt động** cho tới khi mọi máy đã nhận danh sách mới. Máy nào không còn gọi được địa chỉ nào trong danh sách cũ thì phải chép `server.json` bằng tay (như mục 7.2, bước 4).

### 7.2. Đổi chứng chỉ (hoặc máy chủ mới có chứng chỉ khác)

Chứng chỉ mới = mã ghim mới, máy trạm sẽ báo `Máy chủ không đúng chứng thư đã cấu hình — không kết nối.` cho tới khi có `server.json` mới.

1. Trên máy chủ (Run as administrator), chạy lại script với `-NewCert` và **đúng** các tham số cũ:

   ```powershell
   cd "C:\SecureInstallerServer"
   powershell -ExecutionPolicy Bypass -File ".\install-server.ps1" -DataDir "D:\SecureInstallerData" -Port 8443 -Admin admin -Address "may-chu.local" -NewCert
   ```

2. Ghi lại mã ghim mới in ra.
3. Tạo lại `server.json`:

   ```powershell
   .\Installer.Server.exe client-config --out "C:\SecureInstallerServer\server.json"
   ```

4. Trên **máy quản trị** trước: chép tệp này đè lên `C:\Program Files\SecureInstaller\server.json`, mở SecureInstaller, đăng nhập quản trị, vào **Quản trị › Máy chủ** và bấm **Lưu danh sách** ngay (danh sách mới mang mã ghim mới; danh sách lưu trước khi đổi chứng chỉ mang mã ghim cũ và được máy trạm bỏ qua).
5. Trên **từng máy trạm**: chép tệp này đè lên `C:\Program Files\SecureInstaller\server.json` (cần quyền quản trị). Chạy USB có `server.json` mới **không đủ**: với cùng khóa ký, chương trình giữ `server.json` đã cài. Nhiều máy thì nên đóng gói lại tệp .msi với `server.json` mới và cài đè (mục 4.1).
6. Cập nhật `server.json` trong thư mục USB, và dùng mã ghim mới cho `--pin` của Packager.

Lưu ý: danh sách địa chỉ lưu ở mục 7.1 mang theo mã ghim của chứng chỉ hiện tại; máy chủ từ chối danh sách có mã ghim khác (`Máy chủ từ chối danh sách địa chỉ (chứng thư hoặc kho không khớp với tệp server.json trên máy này).`), và máy trạm bỏ qua danh sách có mã ghim khác tệp `server.json` đã cài. Vì vậy bước 4 phải làm từ máy quản trị đã có `server.json` mới.

## 8. Sao lưu và khôi phục

### 8.1. Cần sao lưu gì

- Thư mục dữ liệu `D:\SecureInstallerData` (cơ sở dữ liệu `secureinstaller.db` và các tệp đi kèm, kho, `DuLieu`, gói cập nhật).
- `C:\SecureInstallerServer\appsettings.json` và `C:\SecureInstallerServer\server.json`.
- **Chứng chỉ**: script tạo chứng chỉ **không xuất được khóa** (NonExportable), nên không chép riêng được. Cách giữ chứng chỉ là sao lưu/snapshot **cả máy ảo** trên Proxmox. Nếu phải cài lại Windows, chứng chỉ sẽ mới: làm theo mục 7.2.

Sao lưu thư mục dữ liệu (dừng dịch vụ để cơ sở dữ liệu không đang ghi dở), PowerShell **Run as administrator**:

```powershell
Stop-Service SecureInstallerServer
robocopy "D:\SecureInstallerData" "F:\SaoLuu\SecureInstallerData-2026-12-08" /E /COPYALL
Start-Service SecureInstallerServer
```

Cất bản sao lưu ở nơi chỉ quản trị đọc được.

Bản do `MAY-CHU.cmd` › **4** tạo có thư mục dữ liệu nằm trong `du-lieu`: khi khôi phục, dùng `...\SecureInstaller-<ngày giờ>\du-lieu` làm thư mục nguồn ở mục 8.2.

### 8.2. Khôi phục

```powershell
Stop-Service SecureInstallerServer
robocopy "F:\SaoLuu\SecureInstallerData-2026-12-08" "D:\SecureInstallerData" /MIR /COPYALL
Start-Service SecureInstallerServer
```

(`/MIR` xóa trong `D:\SecureInstallerData` mọi thứ không có trong bản sao lưu.)

### 8.3. Sau khi khôi phục một bản sao lưu cũ hơn: máy trạm báo `CatalogRolledBack`

Mỗi máy nhớ số phiên bản danh mục cao nhất đã thấy (theo từng khóa ký) và không nhận bản thấp hơn. Sau khi khôi phục bản cũ, máy trạm báo:

`Danh mục trên máy chủ (bản X) cũ hơn bản máy này đã từng thấy (bản Y). Có thể máy chủ vừa được khôi phục từ bản sao lưu — hãy báo quản trị.`

Cũng xảy ra khi một máy chủ trống được nạp lại từ kho thư mục có số phiên bản thấp hơn.

Cách gỡ:
1. Trên **máy quản trị**, xóa tệp:

   ```powershell
   Remove-Item "$env:ProgramData\SecureInstaller\client-state.dat"
   ```

2. Mở SecureInstaller, đăng nhập quản trị.
3. Phát hành lại danh mục: vào **Quản trị › Cấu hình quét**, bấm **Lưu cấu hình** (mỗi lần lưu tăng số phiên bản một bậc). Lặp lại cho tới khi số phiên bản **vượt** số Y lớn nhất mà các máy trạm báo.
4. Máy trạm mở lại chương trình là nhận bình thường.

Lưu ý: xóa `client-state.dat` cũng xóa các nhật ký chưa gửi của máy đó (mục 9.4).

Số phiên bản tối thiểu được nhớ **theo khóa ký**: một máy chủ dựng lại với khóa ký mới (kho khác) bắt đầu lại từ đầu, nhưng máy trạm cần `server.json` mới (chạy lại USB có `server.json` mới, hoặc chép tay như mục 7.2).

## 9. Khi có sự cố

### 9.1. Xem lý do lỗi ở đâu

- **Máy trạm**: `%LOCALAPPDATA%\SecureInstaller\crash.log` của tài khoản Windows đã chạy chương trình. Vì chương trình chạy bằng UAC, đó là hồ sơ của **tài khoản quản trị** đã nhập ở hộp UAC, ví dụ `C:\Users\<tài khoản quản trị>\AppData\Local\SecureInstaller\crash.log`. Lỗi chạy thử bản cập nhật (`--self-check`) cũng ghi ở đây.
- **Máy chủ**: dịch vụ chạy dưới Windows, lỗi của dịch vụ xem trong **Event Viewer** (`eventvwr.msc`) › Windows Logs › Application. Kiểm tra dịch vụ bằng `Get-Service SecureInstallerServer`.
- Nhật ký thao tác của mọi máy: **Quản trị › Nhật ký**.

### 9.2. Máy kẹt ở bản cập nhật dở dang

1. Khởi động lại máy, mở lại SecureInstaller.
2. Nếu vẫn kẹt: xóa thư mục cập nhật tạm (PowerShell Run as administrator):

   ```powershell
   Remove-Item "$env:ProgramData\SecureInstaller\update" -Recurse -Force
   ```

   rồi chạy `SecureInstaller.exe` từ một thư mục USB **bản mới hơn** bản đang cài, hoặc chép tay các tệp chương trình vào `C:\Program Files\SecureInstaller`. Thư mục **cùng bản** không chép gì (kể cả khi một DLL trong `Program Files` đã mất).

### 9.3. Máy không chịu cập nhật

- Còn một cửa sổ SecureInstaller khác đang mở (ở bất kỳ phiên đăng nhập Windows nào): chương trình hoãn cập nhật, có thể báo `Chưa thay được tệp chương trình (có thể còn một cửa sổ SecureInstaller khác đang mở)`. Đóng mọi cửa sổ SecureInstaller rồi mở lại.
- Một người dùng trên chính máy đó có thể làm chậm cập nhật (ví dụ mở bản đã cài không qua quyền quản trị). Chương trình vẫn mở được và việc bỏ qua cập nhật được ghi lại; đóng chương trình của người đó rồi mở lại.
- Tải lỗi: bấm **Thử lại**, hoặc **Dùng bản hiện tại** để làm việc tạm với bản cũ.

### 9.4. Máy làm việc khi mất kết nối máy chủ (nhật ký ngoại tuyến)

- **Mất mạng giữa lúc tải phần mềm**: màn hình ghi `Chờ mạng…` và chờ tới khi có mạng lại (hoặc người dùng bấm **Hủy**), rồi tải tiếp từ chỗ đang dở, không phải bấm gì. Đã tải xong thì việc cài chạy trên máy, không cần mạng (trừ bộ cài của hãng tự tải thêm từ Internet). Máy mất điện hoặc chương trình bị tắt: mở lại, chọn cài lại phần mềm đó, phần đã tải được dùng tiếp.
- **Đồng hồ máy trạm sai quá 2 phút**: nhật ký, lần quét và danh sách được ghi theo giờ máy chủ. Đồng hồ Windows không bị đổi. Vì vậy đồng hồ của máy chủ phải đúng.
- Nhật ký chưa gửi được lưu trong `%ProgramData%\SecureInstaller\client-state.dat` (mã hóa DPAPI), tối đa **5000** mục cho mỗi máy chủ; chỉ 10 lần quét mới nhất còn giữ nội dung báo cáo.
- Đang đăng nhập mà có mạng lại thì chúng tự được gửi. Đã thoát chương trình thì chúng được gửi ở **lần đăng nhập sau của cùng tài khoản** (mục của khách do lần vào chế độ khách sau gửi). Tài khoản không bao giờ đăng nhập lại trên máy đó thì nhật ký của nó chờ cho tới khi bị đẩy ra bởi mức 5000.
- Xóa `client-state.dat` làm mất các nhật ký chưa gửi và số phiên bản đã nhớ.

### 9.5. Thông báo kết nối thường gặp ở máy trạm

- `Không kết nối được máy chủ. Kiểm tra mạng hoặc VPN rồi bấm Thử lại.` — kiểm tra dịch vụ, tường lửa, `Test-NetConnection` (mục 2).
- `Máy chủ đang bận, hãy thử lại sau ít phút.`
- `Máy chủ không đúng chứng thư đã cấu hình — không kết nối.` — xem mục 7.2.
- `Tệp server.json bị hỏng hoặc thiếu thông tin — hãy chép lại thư mục cài đặt.` — thường do quên bước 3.3 (`client-config`).

### 9.6. Những gì máy chủ mở cho mọi máy (không cần đăng nhập)

Ba đường đọc: `/api/app/latest`, `/api/app/package/{v}` (tải gói cập nhật) và `/api/server-config` (danh sách địa chỉ đã ký). Một đường chỉ ghi: `/api/presence` (máy báo mình đang bật, kèm thông tin quét và thiết bị của chính máy đó); qua đường này không đọc được gì. Mỗi ngày nhận tối đa 20.000 máy. Vì vậy gói cập nhật không được chứa dữ liệu kho (mục 6). Tải gói cập nhật dùng một nhóm lượt tải riêng, không chặn việc cài phần mềm.

### 9.7. Nhập gói cập nhật báo «không kiểm tra được chữ ký số trên máy này»

Khi nhập gói cập nhật (Quản trị › Phần mềm › **Nhập gói cập nhật…**), máy quản trị kiểm chữ ký số của từng bộ cài mà không lên mạng, nên cần có sẵn chứng chỉ gốc của hãng ký. Máy quản trị không nối Internet lâu ngày sẽ thiếu chứng chỉ gốc mới và bỏ qua tệp với lý do `không kiểm tra được chữ ký số trên máy này (thiếu chứng chỉ gốc — cập nhật chứng chỉ gốc Windows cho máy quản trị)`. Đây không phải tệp bị sửa (tệp bị sửa hoặc sai hãng báo `chữ ký không đúng hãng ...`). Cách xử lý: giữ chứng chỉ gốc của máy quản trị luôn mới — trên một máy có Internet chạy `certutil -generateSSTFromWU roots.sst`, chép `roots.sst` sang máy quản trị rồi nhập vào kho Trusted Root Certification Authorities của máy (chạy quyền quản trị: `Get-ChildItem roots.sst | Import-Certificate -CertStoreLocation Cert:\LocalMachine\Root`), hoặc cài gói cập nhật chứng chỉ gốc của Microsoft; sau đó nhập lại gói cập nhật. Làm lại định kỳ, ví dụ mỗi lần mang gói cập nhật sang.

## 10. Driver máy in, máy scan (cắm USB)

Máy trạm tự nhận ra máy in, máy scan cắm USB chưa có driver hoặc đang lỗi; người dùng không phải nhập mã lỗi. Kho có driver phù hợp thì người dùng bấm **Cài ngay**; kho chưa có thì máy trạm tự báo về máy chủ. Máy in mạng, máy in chia sẻ không thuộc phần này. Thiết bị đang chạy tốt thì chương trình không thay đổi gì.

### 10.1. Người dùng cài driver

1. Cắm máy in hoặc máy scan, bật nguồn, mở SecureInstaller và đăng nhập.
2. Mở mục **Máy in, máy scan** ở thanh bên (mọi tài khoản đều thấy, kể cả khách; số cạnh mục là số thiết bị cần xử lý). Thiết bị cần xử lý cũng hiện thành một nhóm trên màn hình cài phần mềm. Mỗi thiết bị có một tình trạng:
   - `Chưa có driver`, nút **Cài ngay**: bấm một lần, driver đi qua hàng chờ như phần mềm.
   - `Có lỗi: ...`, nút **Sửa lỗi**: xem mục 10.1a.
   - `Kho chưa có driver, đã báo quản trị`: chờ quản trị làm mục 10.2.
   - `Đang dùng tốt` hoặc `Chưa kiểm tra được hết`, nút **Kiểm tra**.
   Vừa cắm thêm thiết bị thì bấm **Quét lại thiết bị**.
3. Cài xong, máy in vừa cài thành máy in mặc định. Máy scan có gắn phần mềm scan (mục 10.4) thì phần mềm đó được cài tiếp.

Cài không được thì chương trình tự sửa rồi thử lại một lần. Vẫn báo `Đã cài driver nhưng thiết bị vẫn chưa nhận...` thì rút cáp USB, cắm lại rồi bấm Cài ngay lần nữa. Lỗi này cũng được gửi vào Quản trị › **Thiết bị cần xử lý** (`Cài lỗi (mã 28)`); khi máy đó dùng được thiết bị, chương trình tự báo và dòng đó tự ẩn.

### 10.1a. Tự sửa lỗi thường gặp

Bấm **Sửa lỗi** hoặc **Kiểm tra**, chương trình đọc tình trạng từ Windows rồi chỉ sửa những lỗi nó thấy:

| Lỗi | Chương trình làm |
|---|---|
| Dịch vụ in (Print Spooler) hoặc dịch vụ quét bị dừng hoặc bị tắt | Bật lại |
| Máy in đang dùng ngoại tuyến hoặc tạm dừng | Đưa về bình thường |
| Lệnh in bị kẹt (cả lệnh in quá 30 phút chưa xong) | Hỏi người dùng, đồng ý mới xóa; tài liệu bị xóa phải in lại từ đầu |
| Thiết bị bị tắt hoặc bị treo (mã 10, 22, 43...) | Bật lại hoặc khởi động lại thiết bị |
| Lỗi driver khi in (các mã 0x...) | Khởi động lại dịch vụ in, cài lại driver từ kho |

Kết quả là một trong bốn:
- `Đã sửa xong.`: chỉ báo khi đọc lại không còn lỗi. Nên bấm **In thử**.
- `Cần bạn làm tiếp.`: việc phần mềm không làm thay được (thêm giấy, cắm lại cáp, giải phóng ổ đĩa). Không gửi cho quản trị.
- `Chưa tự sửa được. Đã gửi lỗi cho quản trị.`: xem ở Quản trị › **Thiết bị cần xử lý** (mục 10.2). Mất kết nối thì câu sau là `Lỗi sẽ được gửi cho quản trị khi có kết nối lại.`; lỗi đã gửi trong ngày thì không gửi lại.
- `Chưa kiểm tra được hết.`: Windows chưa trả lời đủ. Bấm **Thử lại**, vẫn vậy thì khởi động lại máy.

Chương trình không cài đè driver cũ hơn lên driver mới hơn đang chạy, và không cài đè khi có hai thiết bị cùng đời đang cắm. Đang có tài liệu in dở thì không khởi động lại dịch vụ in. Hỏng phần cứng, kẹt giấy, hết mực thì phải xử lý tại máy in.

### 10.1b. Mang driver sang máy không có SecureInstaller

1. Mục **Máy in, máy scan**, thẻ **Driver máy in, máy scan**: lọc máy in hoặc máy scan, tìm theo đời máy, tích driver cần lấy, bấm **Tải về…** rồi chọn USB. Với máy scan, giữ dấu tích **Kèm phần mềm scan** để `CAI-DRIVER` cài luôn phần mềm scan quản trị đã chọn cho driver đó (mục 10.4); bỏ tích nếu USB ít chỗ.
2. USB có thư mục `Driver may in`, mỗi đời máy một thư mục, kèm `HUONG-DAN-CAI-DRIVER.txt`.
3. Ở máy kia, vào thư mục mang tên máy, bấm đúp tệp **CAI-DRIVER**, bấm Yes, đợi báo `XONG`, rồi rút cáp USB của máy in cắm lại. Báo `DA THEM DRIVER, nhung chua co thiet bi nao nhan` thì kiểm tra nguồn, cáp và đúng đời máy chưa.
4. CAI-DRIVER bị phần mềm diệt virus chặn: mở Device Manager, bấm chuột phải thiết bị → Update driver → Browse my computer for drivers → chọn thư mục driver đó.

**Giữ USB sạch:** `CAI-DRIVER.cmd` chạy với quyền quản trị. USB từng cắm vào máy nhiễm virus thì tệp này có thể bị sửa; khi nghi ngờ, xóa thư mục `Driver may in` rồi tải lại. Windows vẫn kiểm tra chữ ký Microsoft của driver.

Dòng **Hướng dẫn cài chung** ở đầu trang (bấm để mở) có 6 bước cho người dùng, lưu ra tệp được.

### 10.2. Lấy driver còn thiếu về kho

1. Quản trị › **Thiết bị cần xử lý**: mỗi dòng là một đời máy và một trạng thái, kèm số máy và đơn vị. Lọc theo đơn vị hoặc trạng thái ở đầu tab.
   - `Cài lỗi (mã ...)` / `Có lỗi: ...`: máy trạm đã tự sửa mà không được; cột **Đã thử tự sửa** ghi các bước đã làm. Xử lý xong thì tích dòng, bấm **Đánh dấu đã xử lý**: dòng ẩn đi và hiện lại khi có báo cáo mới. Mỗi máy chỉ báo một lỗi một lần trong ngày, nên máy vẫn lỗi có thể đến hôm sau mới báo lại.
   - `Chưa có driver`: thiết bị đang không dùng được, làm trước.
   - `Kho chưa có driver`: thiết bị đang chạy tốt, nên lấy driver về kho để dành cho máy khác.
2. Tích các dòng `Chưa có driver`, `Kho chưa có driver` cần lấy, bấm **Xuất danh sách cho máy Cập nhật…** (dòng lỗi không được xuất), lưu tệp `thieu-driver-....json`.
3. Chép tệp sang máy có Internet, mở `SecureInstaller.CapNhat.exe`, bấm **Mở danh sách driver…**. Chương trình tự tìm trên Microsoft Update Catalog và tải. Mỗi dòng báo `Đã tải`, `Không tìm thấy` hoặc `Lỗi: ...`.
4. Bấm **Xuất ra thư mục…**. Driver nằm chung tệp zip `CapNhat-....zip` với phần mềm.
5. Chép zip về máy quản trị, Quản trị › Phần mềm › **Nhập gói cập nhật…**. Driver dùng được ngay, không phải bật "Hiện". Dòng tương ứng trong "Thiết bị cần xử lý" tự ẩn.

**Dựng kho driver chung trước khi có máy báo:** dùng tệp danh sách máy in, máy scan phổ biến (`thieu-driver-pho-bien.json`) cho bước 3 rồi làm tiếp bước 4, 5.

Một dòng cũng tự ẩn khi 90 ngày không còn máy nào báo.

**Tìm bản mới cho driver kho đã có:** Quản trị › **Driver** › **Kiểm tra bản mới…**, lưu tệp `kiem-tra-driver-....json`, rồi làm tiếp từ bước 3. Chỉ bản mới hơn bản trong kho được tải; còn lại báo `Kho đã có bản mới nhất`.

### 10.3. Khi báo `Không tìm thấy`: thêm driver bằng tay

Microsoft Update Catalog không có driver của mọi máy; nhiều máy in phổ biến (ví dụ Canon LBP 2900, Epson L3150) không tìm thấy ở đó.

1. Tải driver Windows 10/11 **64-bit** từ trang chính thức của hãng.
2. Nếu hãng chỉ cho tệp `.exe`, giải nén nó (ví dụ bằng 7-Zip) và tìm thư mục có tệp `.inf`. SecureInstaller không nhận và không chạy tệp `.exe` trong phần driver.
3. Quản trị › **Driver** › **Thêm driver…**, chọn tệp `.inf` trong thư mục đó (cả thư mục được lấy theo), hoặc tệp `.zip` / `.cab`.

| Thông báo | Nghĩa và cách làm |
|---|---|
| `Không nhận tệp .exe...` | Hộp chọn tệp không hiện tệp `.exe`; thông báo này chỉ gặp khi gõ tay tên tệp. Giải nén như bước 2 rồi chọn tệp `.inf`. |
| `Tệp .inf đã bị sửa so với bản Microsoft kiểm định: ...` | Tệp `.inf` không còn đúng bản được ký trong `.cat`. Tải lại driver gốc từ trang của hãng, không sửa tệp nào. |
| `Driver chưa được Microsoft kiểm định...` | Driver chỉ do hãng tự ký, không cài ngầm được. Tìm bản khác có chữ ký WHQL, hoặc đưa bộ cài của hãng vào kho như một phần mềm thường. |
| `Driver không có phần cho Windows 64-bit.` | Tải nhầm bản 32-bit. |
| `Driver thiếu tệp ... mà tệp .inf cần.` | Thư mục giải nén thiếu tệp; giải nén lại toàn bộ. |
| `Không thấy driver máy in hoặc máy scan trong thư mục này.` | Chọn nhầm thư mục, hoặc tệp `.zip` / `.cab` chứa nhiều driver ở các thư mục khác nhau: giải nén rồi chọn tệp `.inf` của bản 64-bit. |
| `Driver này đã có trong kho.` | Không cần thêm; nhiều đời máy dùng chung một driver. |

### 10.4. Quản lý driver trong kho

- Quản trị › **Driver** liệt kê đời máy, loại, hãng, phiên bản và số máy đã cài (bấm vào số để xem các máy). Tên hiển thị là đời máy đầu tiên ghi trong driver, nên có thể khác tên thiết bị đã báo thiếu.
- Cột **Phần mềm scan**: chọn một phần mềm có sẵn trong kho để cài kèm sau driver máy scan. Bấm mở danh sách rồi chọn; chọn xong là lưu ngay. Phần mềm đã gắn thì mọi tài khoản cài được cùng driver, kể cả khi đang ẩn.
- Tab **Driver** tách **Máy in** và **Máy scan**; driver máy đa năng có ở cả hai. Driver máy scan tự gắn phần mềm của hãng khi kho có phần mềm đó và nó dùng được với máy: tên bắt đầu bằng `Brother iPrint&Scan` cho máy Brother, `Epson ScanSmart` cho máy Epson dòng DS và ES. Mọi máy scan còn lại gắn **NAPS2** (tên bắt đầu bằng `NAPS2`, mục 10.5). Thêm cái nào trước cũng được. Phần mềm đã gắn thì máy đơn vị cài được ngay, không cần bật Hiện. Muốn dùng phần mềm khác thì chọn ở cột **Phần mềm scan**; lựa chọn đó không bị đổi lại.
- Phần mềm scan đi kèm được trong "Tải về…" khi là bộ cài MSI hoặc EXE không có script trước/sau khi cài. Phần mềm khác vẫn cài bình thường qua SecureInstaller, nhưng bảng kết quả tải về ghi `Chưa kèm phần mềm scan`.
- **Xóa** bỏ driver khỏi kho. Máy đã cài vẫn giữ driver.
- Tổng quan có tổng số driver và tổng số máy đã được cài. Quản trị › Nhật ký ghi mọi lần thêm, xóa, cài driver, đổi phần mềm scan, thiết bị có lỗi, đánh dấu đã xử lý và tải driver ra ngoài.

### 10.5. Đưa NAPS2 vào kho

NAPS2 là phần mềm scan mã nguồn mở, miễn phí, dùng cho máy scan có driver WIA hoặc TWAIN. Cần Windows 10 bản 2004 trở lên hoặc Windows 11. Gói mẫu ở `samples/naps2`: `manifest.json` và `appsettings.xml` (tiếng Việt, OCR chọn sẵn tiếng Việt, quét 300 dpi, tắt chia sẻ máy scan qua mạng, không nhắc cập nhật và quyên góp).

1. Tải `naps2-8.6.1-win-x64.msi` từ trang phát hành của NAPS2 (`github.com/cyanfish/naps2`), và `vie.traineddata.zip`, `eng.traineddata.zip` từ `github.com/cyanfish/naps2-components` (bản `tesseract-4.0.0b4`).
2. Đặt MSI vào `naps2\installer`, cạnh `manifest.json`; thêm vào kho thư mục: `SecureInstaller.Packager add-package <kho> naps2 --user <quản trị>`.
3. Cạnh `SecureInstaller.exe` của kho thư mục, tạo `DuLieu\naps2` gồm `appsettings.xml` và `components\tesseract4\fast`, `components\tesseract4\best` (giải nén hai tệp zip vào `components\tesseract4`).
4. Bật **Hiện** và cho **Cán bộ đơn vị** thấy. Đưa lên máy chủ bằng `push-server`: lệnh này chuyển cả thư mục con trong `DuLieu`. Nút "+ Chọn file…" trong Quản trị chỉ chép tệp, không chép được thư mục con.
5. Driver máy scan trong kho tự gắn NAPS2, trừ máy có phần mềm của hãng trong kho (mục 10.4) và driver mà quản trị đã tự chọn ở cột **Phần mềm scan**.

Giữ nguyên `appsettings.xml` đi kèm: riêng `NoScannerSharing` chỉ ẩn nút chia sẻ, phím Ctrl+G vẫn mở được, nên tệp mẫu bỏ cả phím này và khóa phần phím tắt.

## 11. Lỗi của các máy và gói gửi hỗ trợ

Quản trị › **Lỗi** gom lỗi của mọi máy trong 90 ngày gần nhất theo nguyên nhân: lỗi của chương trình, lỗi cập nhật, cài hoặc gỡ phần mềm không được, máy in và máy scan không sửa được. Cùng một lỗi ở nhiều máy chỉ là một dòng, có số lần gặp, phiên bản SecureInstaller và bản Windows. Tab này không ghi máy nào bị lỗi; muốn biết máy thì xem ở tab **Nhật ký**.

- Lỗi xảy ra trước khi đăng nhập hoặc lúc chương trình bị đóng được giữ trên máy đó và gửi ở lần đăng nhập sau.
- Trạng thái: `Mới`; `Đã sửa ở ...` / `Đã sửa gói` sau khi đánh dấu; `Vẫn còn lỗi (...)` khi lỗi gặp lại sau bản đã sửa.

**Gửi lỗi cho người hỗ trợ:**

1. Tích các lỗi cần gửi, bấm **Đóng gói gửi hỗ trợ…**.
2. Bấm từng mục bên trái để xem đúng nội dung sẽ nằm trong tệp. Tên máy, tài khoản, đơn vị, serial, MAC, địa chỉ mạng đã được che bằng `<đã che>`. Việc che là tự động nên có thể sót: mục nào còn thông tin nội bộ, hoặc là lỗi của phần mềm nội bộ, thì bỏ tích.
3. Bấm **Lưu tệp…**. Chương trình không tự gửi tệp đi đâu; người quản trị tự gửi.

**Sau khi có bản sửa:** đưa bản mới lên máy chủ (mục 6) hoặc cập nhật gói phần mềm, tích lỗi, bấm **Đánh dấu đã sửa…** và chọn bản đã sửa. Lỗi nằm ở gói phần mềm hoặc driver thì chọn `Đã sửa gói (phần mềm hoặc driver)`.

## 12. Máy tự điểm danh (chạy ngầm)

Áp dụng cho máy trạm đã cài vào `C:\Program Files\SecureInstaller` và có `server.json`. Windows tự chạy SecureInstaller vài phút sau khi bật máy và 4 giờ một lần; không hiện cửa sổ, không cần ai đăng nhập chương trình, làm xong thì tự thoát. Mỗi lần chạy, máy:

1. báo về máy chủ là hôm nay máy có bật;
2. quét lại máy nếu lần quét gần nhất đã từ 7 ngày;
3. báo máy in, máy scan USB chưa có driver;
4. tự cập nhật SecureInstaller nếu có bản mới và không ai đang mở chương trình.

Máy không tự cài, gỡ hay sửa phần mềm nào khác. Máy chủ đang tắt thì lần chạy sau báo lại.

**Xem ở đâu:** **Danh sách máy** (bấm một ô số để lọc, xuất được CSV) và biểu đồ **Máy hoạt động** trong **Tổng quan**. Số ngày tính trong 30 ngày gần nhất, theo đồng hồ máy chủ:

| Mức | Số ngày có bật |
|---|---|
| Thường xuyên | từ 15 ngày |
| Không thường xuyên | 1–14 ngày |
| Không hoạt động | 0 ngày (trước đó đã từng báo) |
| Chưa từng điểm danh | chưa báo về lần nào |

Trong 15 ngày đầu sau khi triển khai, chưa máy nào đạt mức **Thường xuyên** vì chưa đủ ngày. Đó không phải lỗi.

**Máy có bật mà không thấy điểm danh:** trên máy đó mở Task Scheduler, tìm `SecureInstaller - Chay ngam`. Không có thì mở SecureInstaller một lần, chương trình tự tạo lại. Có mà vẫn không báo thì xem `C:\ProgramData\SecureInstaller\logs\chay-ngam.log`.

## 12a. Thông báo tới máy trạm

Quản trị máy chủ gửi thông báo ngắn tới mọi đơn vị hoặc tới một số đơn vị: mục **Thông báo** trên thanh bên (ngay dưới **Cài phần mềm**).

**Gửi:** điền **Tiêu đề** (tối đa 80 ký tự), **Nội dung** (tối đa 500 ký tự), **Gửi tới** (`Tất cả đơn vị` hoặc tích từng đơn vị), **Hiện từ ngày** / **Đến ngày**, **Mức** (`Quan trọng` hoặc `Thường`), rồi **Gửi thông báo**. Danh sách bên dưới ghi số máy đã đọc trên số máy đã nhận (ví dụ `412 / 500`, đếm theo máy, không theo người dùng Windows). Tích dòng rồi **Thu hồi** thì máy trạm thôi hiện thông báo đó.

**Không ghi mật khẩu hay thông tin mật:** máy nào trong mạng nội bộ cũng đọc được thông báo (không cần đăng nhập).

**Máy trạm thấy gì:**

- Ô nhỏ ở góc phải dưới màn hình khi người dùng đăng nhập Windows và 4 giờ một lần (`SecureInstaller.ThongBao.exe`, tác vụ `SecureInstaller - Thong bao`, chạy không cần quyền quản trị). Mỗi lần chỉ một ô: thông báo `Quan trọng` chưa đọc, rồi thông báo `Thường` chưa hiện, rồi danh sách phần mềm cần cập nhật (một lần mỗi ngày). Ô `Thường` tự ẩn sau 10 giây; ô `Quan trọng` ở lại tới khi bấm.
- **Xem chi tiết** mở SecureInstaller (Windows hỏi quyền quản trị) thẳng vào trang **Thông báo**.
- Trong chương trình: băng thông báo chưa đọc ở đầu danh sách phần mềm, nút **Đã đọc**; trang **Thông báo** liệt kê thông báo của đơn vị trong 30 ngày, chưa đọc nằm trên.

**Thời gian:** máy trạm lấy thông báo ở lần chạy ngầm kế tiếp (tối đa 4 giờ) hoặc khi mở chương trình. Ngày hiện/hết hạn tính theo đồng hồ máy chủ. Số máy đã đọc tăng sau lần chạy ngầm kế tiếp của máy đó.

**Không thấy ô thông báo:** trên máy đó mở Task Scheduler, tìm `SecureInstaller - Thong bao` và `SecureInstaller - Chay ngam`; không có thì mở SecureInstaller một lần. Tệp `C:\ProgramData\SecureInstaller\thong-bao.json` do lần chạy ngầm viết ra; chưa có tệp thì chưa có lần chạy ngầm nào thành công.

## 13. Bảng tra nhanh

| Việc | Lệnh / nơi làm |
|---|---|
| Đóng gói máy chủ | `powershell -ExecutionPolicy Bypass -File "D:\Claude Code\SecureInstaller\build\build-server.ps1" -Out "D:\temp\si-server"` |
| Cài / cập nhật máy chủ (quản trị) | `powershell -ExecutionPolicy Bypass -File ".\install-server.ps1" -DataDir "D:\SecureInstallerData" -Port 8443 -Admin admin -Address "may-chu.local"` |
| Cập nhật chương trình máy chủ | `Stop-Service SecureInstallerServer`; `robocopy "<bản mới>" "C:\SecureInstallerServer" /E /XF appsettings.json server.json`; chạy lại `install-server.ps1` như trên; so mã ghim (mục 2.1) |
| Đổi chứng chỉ | như trên, thêm `-NewCert`; rồi mục 7.2 (máy quản trị Lưu danh sách trước) |
| Đẩy kho + tài khoản | `SecureInstaller.Packager.exe push-server "E:\SecureInstaller" --server may-chu.local --port 8443 --pin "<mã ghim>" --user admin --server-user admin --out-passwords "D:\mat-khau-tam.csv"` |
| Đẩy dữ liệu còn lại | `SecureInstaller.Packager.exe push-data "E:\SecureInstaller" --server may-chu.local --port 8443 --pin "<mã ghim>" --user admin --server-user admin` |
| Tiếp tục lần nhập dở | lệnh `push-data` như trên, thêm `--continue` (cùng tệp Packager) |
| Tạo `server.json` cho máy trạm | `.\Installer.Server.exe client-config --out "C:\SecureInstallerServer\server.json"` |
| Đóng gói máy trạm / bản mới | `powershell -ExecutionPolicy Bypass -File "D:\Claude Code\SecureInstaller\build\build-portable.ps1" -Out "D:\temp\si-client" -Version 1.0` |
| Bộ cài .msi cho máy trạm | `build-msi.ps1 -Source "D:\temp\si-client\SecureInstaller" -Out "D:\temp\si-msi" -Version 1.0`, rồi `Dong-goi.cmd` (mục 4.1) |
| Nén gói cập nhật | `Compress-Archive -Path "D:\temp\si-1.1\SecureInstaller" -DestinationPath "D:\temp\SecureInstaller-1.1.zip"` |
| Phát hành bản mới | Quản trị › Máy chủ › Chọn file… › Đưa lên máy chủ |
| Đổi địa chỉ máy chủ | Quản trị › Máy chủ › Địa chỉ máy chủ › Lưu danh sách |
| Tài khoản, chế độ khách, gỡ khóa | Quản trị › Người dùng |
| Thiết bị máy trạm báo lỗi | Quản trị › Thiết bị cần xử lý (mục 10.2) |
| Xem lỗi của các máy, đóng gói gửi hỗ trợ | Quản trị › Lỗi (mục 11) |
| Mang driver sang máy khác | Máy in, máy scan › Driver máy in, máy scan › Tải về… (mục 10.1b) |
| Lấy driver còn thiếu | Quản trị › Thiết bị cần xử lý › Xuất danh sách cho máy Cập nhật… (mục 10.2) |
| Thêm driver tải tay | Quản trị › Driver › Thêm driver… (mục 10.3) |
| Trạng thái dịch vụ | `Get-Service SecureInstallerServer` |
| Thông cổng từ máy trạm | `Test-NetConnection may-chu.local -Port 8443` |
| Sao lưu dữ liệu | `Stop-Service SecureInstallerServer`; `robocopy "D:\SecureInstallerData" "<nơi sao lưu>" /E /COPYALL`; `Start-Service SecureInstallerServer` |
| Gỡ `CatalogRolledBack` (máy quản trị) | `Remove-Item "$env:ProgramData\SecureInstaller\client-state.dat"`, đăng nhập, Lưu cấu hình đến khi vượt số máy trạm báo |
| Gỡ cập nhật kẹt | `Remove-Item "$env:ProgramData\SecureInstaller\update" -Recurse -Force`, rồi chạy USB bản mới hơn |
| Lý do lỗi máy trạm | `%LOCALAPPDATA%\SecureInstaller\crash.log` (hồ sơ tài khoản quản trị UAC) |
