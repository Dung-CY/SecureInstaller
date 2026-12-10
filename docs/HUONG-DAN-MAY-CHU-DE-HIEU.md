# Cài máy chủ SecureInstaller trên Proxmox: hướng dẫn từng bước dễ hiểu

> **Dành cho Claude (khi anh tải tệp này lên ứng dụng Claude để hỏi):** người hỏi là cán bộ CNTT, đang tự dựng máy chủ thử cho phần mềm nội bộ **SecureInstaller**. Hãy trả lời bằng tiếng Việt, từng bước, chỉ rõ bấm vào đâu và gõ lệnh gì. Mọi lệnh và đường dẫn trong tài liệu này là đúng với phần mềm; đừng tự nghĩ ra lệnh hay tham số khác. Câu hỏi nằm ngoài tài liệu thì nói rõ là không có trong tài liệu, đừng đoán. Bản đầy đủ là `HUONG-DAN-MAY-CHU.md` (cùng thư mục); danh sách kiểm tra là `e2e-server-checklist.md`.

---

## 0. Hình dung chung (đọc trước)

SecureInstaller có **4 vai máy**. Khi thử, một máy thật có thể đóng nhiều vai.

| Vai | Là máy nào | Làm gì |
|---|---|---|
| **Máy chủ** | Máy ảo Windows Server trên Proxmox (đang dựng) | Chạy dịch vụ `SecureInstallerServer`, giữ kho phần mềm, tài khoản, dữ liệu máy |
| **Máy đóng gói** | Máy có mã nguồn (máy anh đang làm với Claude Code) | Tạo các thư mục chương trình. **Đã đóng gói sẵn** trong `D:\SI-VM-kit` |
| **Máy quản trị** | Một máy Windows nối mạng được tới máy chủ | Đẩy kho cũ (USB) lên máy chủ, đăng nhập quản trị |
| **Máy trạm** | Máy của người dùng ở đơn vị | Chạy SecureInstaller, cài phần mềm từ máy chủ |

Thư mục `D:\SI-VM-kit` (đã chuẩn bị sẵn):

| Thư mục / tệp | Là gì | Mang đi đâu |
|---|---|---|
| `may-chu\` | Chương trình máy chủ (`Installer.Server.exe`, `install-server.ps1`, `appsettings.json`) | Chép sang máy chủ thành `C:\SecureInstallerServer` |
| `may-tram-3.3.0\SecureInstaller\` | Chương trình máy trạm bản 3.3.0 (chưa có `server.json`) | Máy quản trị và máy trạm thử |
| `SecureInstaller-3.3.1.zip` | Gói cập nhật bản 3.3.1 | Dùng ở bước thử "tự cập nhật" |
| `HUONG-DAN-MAY-CHU.md`, `e2e-server-checklist.md` | Hướng dẫn đầy đủ, danh sách kiểm tra | Đọc khi cần chi tiết |

Thứ tự công việc: **(1) chuẩn bị máy ảo → (2) cài dịch vụ máy chủ → (3) đẩy kho cũ lên → (4) tạo `server.json` → (5) cài máy trạm → (6) kiểm tra theo checklist.**

---

## 1. Máy ảo hiện tại của anh: ổ 60 GB có đủ không?

Cấu hình máy ảo hiện tại (VM 102 "SecureInstall"): Windows Server 2025, 4 nhân, 8 GB RAM, UEFI + TPM, ổ hệ thống 60 GB (VirtIO SCSI), card mạng VirtIO.

**Trả lời ngắn: đủ để chạy thử, nhưng nên thêm một ổ dữ liệu riêng.**

| Phần | Chiếm khoảng |
|---|---|
| Windows Server 2025 (bản có giao diện) sau khi chạy Windows Update | 25–35 GB, còn tăng dần sau mỗi đợt cập nhật |
| Chương trình máy chủ | dưới 200 MB |
| Kho phần mềm | **bằng dung lượng thư mục `vault` của kho USB hiện nay** (xem bên dưới) |
| Gói cập nhật SecureInstaller | khoảng 100 MB mỗi bản; bản cũ không tự xóa |
| Cơ sở dữ liệu, nhật ký | nhỏ, vài trăm MB sau nhiều tháng |

Cách tự tính: trên máy đang có kho USB, bấm chuột phải vào thư mục `vault` › Properties, xem **Size**.
- Kho **dưới 15 GB**: ổ 60 GB đủ cho bản thử.
- Kho **lớn hơn**, hoặc dùng lâu dài: thêm ổ dữ liệu.

**Nên làm (tài liệu chính giả định có ổ dữ liệu riêng `D:`):**
1. Proxmox › VM 102 › **Hardware** › **Add** › **Hard Disk**: Bus **SCSI**, dung lượng **100–200 GB**, tích **Discard** và **SSD emulation** giống ổ hiện tại.
2. Trong Windows Server: **Disk Management** (`diskmgmt.msc`) › ổ mới hiện "Unknown/Not Initialized" › Initialize (GPT) › New Simple Volume › NTFS.
3. **Lưu ý ký tự ổ:** hai ổ CD (đĩa Windows và đĩa `virtio-win`) có thể đã chiếm `D:` và `E:`. Hoặc đổi ký tự ổ CD sang `Y:`/`Z:` trong Disk Management (chuột phải › Change Drive Letter) để ổ dữ liệu là `D:`, hoặc giữ nguyên và **thay `D:\SecureInstallerData` bằng ổ thật** (ví dụ `F:\SecureInstallerData`) ở mọi lệnh bên dưới.

Thêm ổ không bắt buộc với bản thử. Không thêm thì dùng `C:\SecureInstallerData`; **không bao giờ** dùng thư mục nằm trong `C:\ProgramData\SecureInstaller`.

---

## 2. Chuẩn bị Windows Server (làm một lần)

Trên máy ảo, đăng nhập bằng tài khoản Administrator:

1. **Cài driver VirtIO và QEMU Guest Agent:** mở ổ CD `virtio-win` › chạy `virtio-win-guest-tools.exe` › Next đến hết. Thiếu bước này thì có thể chưa có mạng, và Proxmox không đọc được IP của máy.
2. **Đặt IP tĩnh:** Settings › Network & Internet › Ethernet › IP assignment › Edit › Manual. Ghi lại IP, ví dụ `192.168.1.10`. Đây là địa chỉ máy trạm sẽ gọi.
3. **Đặt tên máy** (tùy chọn): Server Manager › Local Server › Computer name. Tên dễ nhớ, ví dụ `SI-MAYCHU`. Khởi động lại.
4. **Bật Remote Desktop:** Server Manager › Local Server › Remote Desktop › Enabled.
5. **Windows Update:** Settings › Windows Update, cập nhật đến khi hết.
6. **Chọn địa chỉ cho máy trạm gọi:** dùng **IP tĩnh** ở bước 2 là đơn giản nhất. Địa chỉ này được ghi vào chứng chỉ, nên chọn một lần rồi giữ nguyên.
7. **Tắt máy ảo, chụp snapshot** trên Proxmox (VM 102 › Snapshots › Take Snapshot, đặt tên `sach`). Cài lỗi thì quay lại snapshot này.

---

## 3. Cài dịch vụ máy chủ

1. Chép thư mục `D:\SI-VM-kit\may-chu` sang máy chủ thành **`C:\SecureInstallerServer`** (chép qua Remote Desktop, ổ mạng hoặc USB).
2. Trên máy chủ: chuột phải nút Start › **Terminal (Admin)** hoặc **Windows PowerShell (Admin)**.
3. Gõ (thay `192.168.1.10` bằng IP thật, `D:\SecureInstallerData` bằng ổ thật):

   ```powershell
   cd "C:\SecureInstallerServer"
   powershell -ExecutionPolicy Bypass -File ".\install-server.ps1" -DataDir "D:\SecureInstallerData" -Port 8443 -Admin admin -Address "192.168.1.10"
   ```

4. Script hỏi **mật khẩu cho tài khoản quản trị `admin`**. Nhập hai lần. **Ghi lại cẩn thận: mất mật khẩu này là không lấy lại được.**
5. Cuối cùng script in dòng **`Mã ghim chứng chỉ: ...`**. **Chép lại mã ghim này** (bôi đen, chuột phải để copy) vào một tệp văn bản: các bước sau cần đến.
6. Kiểm tra dịch vụ:

   ```powershell
   Get-Service SecureInstallerServer
   ```

   Cột Status phải là **Running**.
7. Từ một máy khác trong mạng (máy quản trị), kiểm tra thông cổng:

   ```powershell
   Test-NetConnection 192.168.1.10 -Port 8443
   ```

   Dòng **`TcpTestSucceeded : True`** là được. Nếu `False`: kiểm tra IP, dịch vụ đang chạy, và tường lửa (script đã tự mở cổng 8443).

---

## 4. Đẩy kho cũ (USB) lên máy chủ

Làm trên **máy quản trị** (máy Windows nối mạng tới máy chủ), có thư mục kho cũ, ví dụ `E:\SecureInstaller`. Kho cũ **chỉ được đọc, không bị sửa**.

Công cụ dùng: `SecureInstaller.Packager.exe` nằm trong `may-tram-3.3.0\SecureInstaller\tools\`. Dưới đây gọi thư mục đó là `<tools>`.

**4.1. Đẩy phần mềm và tài khoản**

```powershell
& "<tools>\SecureInstaller.Packager.exe" push-server "E:\SecureInstaller" --server 192.168.1.10 --port 8443 --pin "<mã ghim>" --user admin --server-user admin --out-passwords "D:\mat-khau-tam.csv"
```

- Lệnh hỏi hai mật khẩu, lần lượt: mật khẩu **quản trị kho cũ**, rồi mật khẩu **quản trị máy chủ** (bước 3.4).
- Các tài khoản khác của kho cũ được chuyển sang, mỗi người một **mật khẩu tạm** ghi trong `D:\mat-khau-tam.csv`. Phát mật khẩu cho từng người xong thì **xóa tệp này**.

**4.2. Đẩy dữ liệu còn lại** (Dữ liệu tổng, Sổ sửa chữa, nhật ký…). Chạy **ngay sau** 4.1:

```powershell
& "<tools>\SecureInstaller.Packager.exe" push-data "E:\SecureInstaller" --server 192.168.1.10 --port 8443 --pin "<mã ghim>" --user admin --server-user admin
```

Bị ngắt giữa chừng (mất mạng) thì chạy lại đúng lệnh, thêm `--continue` ở cuối. Chỉ làm vậy ngay sau lần bị ngắt, trước khi mọi người dùng máy chủ.

---

## 5. Tạo `server.json` cho máy trạm

Trên **máy chủ**, PowerShell (Admin):

```powershell
cd "C:\SecureInstallerServer"
.\Installer.Server.exe client-config --out "C:\SecureInstallerServer\server.json"
```

Báo `Đã ghi ...` là xong. Chép tệp `server.json` này **vào cạnh `SecureInstaller.exe`** trong thư mục `may-tram-3.3.0\SecureInstaller\`.

---

## 6. Cài máy trạm

1. Chép cả thư mục `SecureInstaller` (đã có `server.json`) vào USB hoặc sang máy trạm.
2. Chạy `SecureInstaller.exe`, bấm **Yes** ở hộp UAC.
3. Chương trình tự cài vào `C:\Program Files\SecureInstaller`, tạo lối tắt trên Desktop, rồi tự mở lại.
4. Đăng nhập bằng tài khoản đã chuyển (mật khẩu tạm ở 4.1), hoặc `admin` để vào Quản trị.

Máy quản trị làm y như vậy rồi đăng nhập `admin`.

---

## 7. Kiểm tra theo danh sách

Làm lần lượt theo `e2e-server-checklist.md` (cùng thư mục). Việc quan trọng nhất: **thử tự cập nhật** từ bản 3.3.0 lên 3.3.1 bằng `SecureInstaller-3.3.1.zip` (Quản trị › Máy chủ › Gói cập nhật (.zip) › Chọn file… › Đưa lên máy chủ, rồi mở lại SecureInstaller trên máy trạm).

Gặp lỗi: chụp màn hình thông báo, kèm bước đang làm, gửi cho Claude Code trên máy đóng gói.

---

## 8. Hỏi nhanh

| Tình huống | Làm gì |
|---|---|
| Máy trạm báo `Không kết nối được máy chủ…` | Trên máy chủ: `Get-Service SecureInstallerServer` phải Running; từ máy trạm: `Test-NetConnection <IP> -Port 8443` phải True |
| Máy trạm báo `Máy chủ không đúng chứng thư đã cấu hình…` | Chứng chỉ máy chủ đã đổi (cài lại Windows hoặc dùng `-NewCert`): làm lại bước 5 rồi chép `server.json` mới vào `C:\Program Files\SecureInstaller` trên từng máy (mục 7.2 bản đầy đủ) |
| Máy trạm báo `Tệp server.json bị hỏng hoặc thiếu thông tin…` | Thường do quên bước 5 |
| Quên mã ghim | Xem lệnh ở cuối tài liệu |
| Chạy lại `install-server.ps1` | Được, không mất dữ liệu; **luôn dùng đúng** `-DataDir`, `-Port`, `-Address` như lần đầu, rồi làm lại bước 5 |
| Sao lưu | Snapshot **cả máy ảo** trên Proxmox (chứng chỉ không chép riêng được); hoặc `Stop-Service SecureInstallerServer`, chép thư mục dữ liệu, `Start-Service SecureInstallerServer` |
| Xem lỗi máy chủ | `eventvwr.msc` › Windows Logs › Application |
| Xem lỗi máy trạm | `C:\Users\<tài khoản quản trị nhập ở UAC>\AppData\Local\SecureInstaller\crash.log` |

**Xem lại mã ghim** (trên máy chủ, PowerShell Admin):

```powershell
cd "C:\SecureInstallerServer"
.\Installer.Server.exe pin --thumbprint ((Get-Content .\appsettings.json -Raw | ConvertFrom-Json).SecureInstaller.CertThumbprint)
```
