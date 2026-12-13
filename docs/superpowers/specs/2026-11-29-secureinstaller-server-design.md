# SecureInstaller — bản máy chủ (Plan 2): thiết kế

Ngày: 29/11/2026. Trạng thái: chờ anh duyệt. Nguồn: các trao đổi 26, 28 và 29/11/2026 (ghi trong bộ nhớ dự án) và code ở `main` (bản 3.2, commit `c0b1740`).

## 1. Mục đích và lý do

Hiện nay SecureInstaller chạy từ một thư mục kho (USB hoặc thư mục chép). Bản này chỉ còn để anh dùng riêng. Với khoảng **5000 máy ở khoảng 200 đơn vị**, cơ quan cần một bản dùng chung:
- kho phần mềm và mọi dữ liệu dùng chung nằm ở **một máy chủ tại trung tâm**;
- máy trạm đăng nhập, quét và cài qua mạng;
- quyền được **máy chủ kiểm soát**: ai thấy và cài được phần mềm nào.

Đo thành công:
- cán bộ ở đơn vị cài được đúng các phần mềm dành cho mình mà không cần ai mang USB tới;
- admin quản lý toàn bộ từ máy của mình;
- dữ liệu (Dữ liệu tổng, sổ sửa chữa, nhật ký…) là một bản duy nhất ở máy chủ.

## 2. Mục tiêu, ngoài phạm vi, điều cấm

**Mục tiêu bản đầu (phạm vi A, anh chọn 29/11):**
1. Máy chủ giữ kho (danh mục, gói, tài liệu, file DuLieu) và mọi dữ liệu dùng chung:
   - Dữ liệu tổng, Chờ duyệt, Bỏ qua, Máy đã xóa;
   - Sổ sửa chữa, sổ máy quét, nhật ký;
   - tài khoản, khóa phiên, danh sách đơn vị, cấu hình.
2. Máy trạm đăng nhập, quét, cài và gỡ qua mạng. Tải gói bị đứt thì **tải tiếp**, không tải lại từ đầu.
3. Bốn vai trò, máy chủ kiểm tra quyền (mục 6).
4. App **tự chép vào `C:\Program Files\SecureInstaller`** ở lần mở đầu và **tự cập nhật** từ máy chủ trước khi làm việc khác.
5. Admin làm mọi việc quản trị từ máy mình, đăng nhập bằng chính app này. Việc ký vẫn làm trên máy admin.
6. Chuyển một lần toàn bộ dữ liệu kho hiện có lên máy chủ.

**Ngoài phạm vi bản đầu (làm sau, mục 11):**
- tác vụ chạy ngầm hoặc hẹn giờ để tự cập nhật khi app tắt;
- đăng nhập bằng token VGCA;
- chia sẻ gói giữa các máy (P2P);
- máy chủ thứ hai và đồng bộ bằng USB;
- app tải bản mới trên máy có Internet;
- gói thường/gói nội bộ;
- driver máy in;
- cập nhật theo đợt (rollout rings).

**Điều cấm (dù chạy được vẫn coi là hỏng):**
- Cán bộ đơn vị hoặc khách lấy được gói hay khóa của phần mềm không dành cho họ, kể cả khi tự sửa app.
- Admin cài phần mềm (tài khoản admin chỉ để quản trị).
- Không tới được máy chủ mà app vẫn lặng lẽ chạy tiếp bằng dữ liệu cũ (phải báo lỗi và dừng; riêng cài đang dở thì làm xong).
- Mất hoặc lẫn dữ liệu khi chuyển từ kho cũ lên.
- Tốn băng thông vô lý: tải lại cả gói khi chỉ đứt mạng giữa chừng.

## 3. Ràng buộc

- **Máy chủ:** máy ảo **Windows Server** trên Proxmox (máy Dell R760/R420) ở trung tâm, mạng 4.44. Anh có bản quyền và tự quản lý qua Remote Desktop.
- **Mạng:**
  - máy trạm tới máy chủ qua VPN hoặc mạng 4.44;
  - mạng LAN đơn vị (10.55.x.x) không đi thẳng tới trung tâm;
  - khoảng 20 Mbps mỗi đơn vị;
  - mạng không ra Internet.
- **Máy trạm:** mọi bản Windows 10/11 (Home tới LTSC, kể cả bản 1607 trở lên), bản tự chứa win-x64 (CLAUDE.md, `docs/compatibility.md`). Chương trình dưới 120 MB.
- **Giao diện:**
  - chữ tiếng Việt;
  - kiểu Soft UI bản 3.2;
  - mọi danh sách có STT và ô chọn tất cả;
  - hộp thoại làm mờ nền và đóng bằng Esc;
  - thay đổi giao diện phải có mockup và ảnh .png được anh duyệt trước.
- **Bảo mật giữ nguyên tinh thần hiện nay:**
  - gói mã hóa AES-256-GCM theo khúc, giải mã kiểu luồng;
  - mỗi gói một khóa;
  - danh mục ký ECDSA P-256 bằng khóa của admin;
  - Argon2id cho mật khẩu;
  - kiểm SHA-256;
  - không chạy file tải về trong test.
- **Bản USB vẫn phải chạy được** (anh dùng riêng). Code của nó giữ sau các giao diện như hiện nay, không phải đường chính.
- **Quy trình:** TDD, mỗi việc một commit, tóm tắt kèm lựa chọn sau mỗi việc.

## 4. Các cách đã cân nhắc

| Cách | Ý chính | Được | Mất | Kết luận |
|---|---|---|---|---|
| **1. Dịch vụ máy chủ HTTPS** | Windows Server chạy dịch vụ của SecureInstaller với SQLite; app gọi API | Máy chủ kiểm quyền; tải tiếp được; ghi đồng thời an toàn; nền cho tự cập nhật và token sau này | Nhiều code nhất, phải đổi phần lõi | **Anh chọn (29/11)** |
| 2. Thư mục chia sẻ (SMB) | Đặt nguyên thư mục kho lên máy chủ | Gần như không phải viết code | Quyền chỉ ở máy trạm, ai đọc được thư mục là đọc mọi gói; 5000 máy ghi chung CSV; SMB qua VPN chậm, hay rớt | Loại: trái điều cấm số 1 |
| 3. Lai | SMB để tải gói, dịch vụ nhỏ cho khóa, quyền, dữ liệu | Bớt chút code tải | Vẫn vướng SMB qua VPN, vẫn phải tự viết tải tiếp | Loại |

**Phát hiện khi đọc code:** CLAUDE.md ghi "Plan 2 chỉ thêm `ServerRepositorySource`, không đổi Core". Điều này **không đúng nữa**:
- `IRepositorySource` (`src/Installer.Core/Repository/IRepositorySource.cs`) chỉ có danh mục, mở gói, mở tài liệu, lấy khóa và ghi nhật ký.
- Các kho dữ liệu khác đều là file cạnh exe hoặc trong thư mục kho: `MasterDb`/`MasterStore` (du-lieu-tong.enc, may-cho-duyet.csv, may-bo-qua.csv, danh-sach-bi-xoa.csv), `RepairLog` (so-sua-chua.csv), `ScanBook`, `SessionLocks`, `VaultMeta` (người dùng, khóa tài khoản).
- Vì vậy phần lõi phải có thêm các giao diện cho những kho này. Khi làm xong phải sửa dòng đó trong CLAUDE.md.

## 5. Kiến trúc

```
Máy admin (app WPF, vai trò Admin) ──┐  HTTPS (ghim khóa máy chủ)
Máy trạm (app WPF) ×5000 ────────────┼──────────────► Máy chủ Windows Server
                                     │                 Dịch vụ SecureInstaller (Windows service)
                                     │                 ├─ API HTTPS
                                     │                 ├─ SQLite: tài khoản, phiên, dữ liệu, nhật ký
                                     │                 └─ Thư mục dữ liệu: gói .pkg.enc, tài liệu, DuLieu, bản cài app
```

### 5.1 Dự án

- **`Installer.Server` (mới):** ASP.NET Core chạy như Windows service, dùng SQLite, tham chiếu `Installer.Core` để mã hóa, kiểm chữ ký và đọc định dạng kho.
- **`Installer.Core`:**
  - thêm giao diện cho từng kho dữ liệu (mục 4), mỗi giao diện có hai bản: **file** (bản USB, chính là code hiện nay) và **máy chủ** (gọi API);
  - thêm `ServerRepositorySource` cho `IRepositorySource`;
  - logic (cài, gỡ, so sánh máy, duyệt máy…) giữ nguyên, chỉ đổi nơi đọc và ghi.
- **`Installer.App`:**
  - màn đăng nhập biết hai chế độ: máy chủ (mặc định) và kho thư mục (bản riêng của anh);
  - thêm phần tự cài vào máy và tự cập nhật;
  - ẩn hoặc hiện các màn theo vai trò.
- **`Installer.Packager` (CLI):** giữ nguyên cho bản USB. Có thể thêm lệnh nhập kho lên máy chủ (mục 8).

### 5.2 Kết nối và địa chỉ máy chủ

- **Định dạng `server.json`:** nằm trong thư mục cài, chứa danh sách địa chỉ (tên hoặc IP, thử lần lượt) và **dấu khóa công khai của máy chủ** để ghim. File được ký bằng khóa admin.
  - Sau mỗi lần đăng nhập, máy chủ gửi bản mới hơn nếu có.
  - Nhờ vậy đổi IP máy chủ không phải đi từng máy.
  - Có máy chủ DNS nội bộ thì dùng tên; không có thì dùng IP trong danh sách.
- **Cách máy trạm có `server.json` ban đầu:** bản cài đầu tiên (thư mục chép cho các máy) mang sẵn một bản.
- **HTTPS:** chứng thư tự ký; máy trạm chỉ tin đúng khóa đã ghim, không tin theo IP. Giấu IP không phải là lớp bảo vệ; lớp bảo vệ là ghim khóa và đăng nhập.
- **Cổng:** đọc từ cấu hình máy chủ, mặc định 8443.
- **Không tới được máy chủ khi mở app hoặc đăng nhập:** báo lỗi rõ ràng và dừng.
  - Riêng một gói đang tải dở thì hiện "Chờ mạng" và tải tiếp khi có mạng.
  - Gói đã tải xong thì cài nốt khi mất mạng; nhật ký xếp hàng ở máy và gửi lên lần kết nối sau, kèm mã dòng để máy chủ không ghi trùng.

### 5.3 Đăng nhập, phiên, khóa

- **Mật khẩu:** máy chủ lưu băm Argon2id của mật khẩu (không còn "bọc VK bằng mật khẩu" cho tài khoản thường).
  - Khóa tài khoản giữ đúng quy tắc code hiện nay: sai 5 lần thì khóa 15 phút (`VaultStore`). *(Em quyết.)*
  - Tên tài khoản đơn vị là tên đơn vị nên ai cũng đoán được: bộ đếm sai tính **theo tài khoản + máy**, để người gõ bừa ở máy khác không khóa được người phụ trách ở máy của họ. *(Em quyết.)*
  - Phiên là mã ngẫu nhiên do máy chủ giữ, hết hạn sau 8 giờ không hoạt động.
- **Khóa phiên** chuyển lên máy chủ, giữ đúng quy tắc hiện nay:
  - một tài khoản mở trên một máy;
  - máy gửi tín hiệu mỗi phút; quá 3 phút không có tín hiệu thì coi như đã thoát;
  - cùng máy (seri BIOS, không có thì tên máy) được lấy lại phiên;
  - admin "Gỡ khóa" được.
  - Áp dụng cho mọi tài khoản trừ khách, kể cả tài khoản đơn vị (mỗi tài khoản giao cho một người phụ trách).
- **Khóa kho (VK) chỉ nằm ở máy chủ:** mã hóa bằng DPAPI phạm vi máy chủ. Máy trạm **không bao giờ nhận VK**. Máy trạm chỉ nhận khóa của **từng gói nó được phép cài**, mỗi lần một gói, qua phiên HTTPS. Đây là chỗ máy chủ chặn điều cấm số 1.
- **Khóa ký của admin** vẫn được bọc bằng mật khẩu admin và chỉ mở trên máy admin. Như hiện nay, **admin là người mở được khóa ký**, không phải trường `Role`. Máy chủ lưu bản đã bọc, giao cho admin sau khi đăng nhập; máy chủ không mở được khóa ký. Mọi admin dùng chung một khóa ký, như hiện nay.
- **Máy chủ được tin đến đâu** *(em quyết)*:
  - Máy chủ là máy của cơ quan do anh quản lý, nên được tin để giữ bí mật (giữ VK và khóa gói).
  - Chữ ký admin để máy trạm phát hiện dữ liệu bị sửa trên đĩa máy chủ hoặc trên đường truyền, và để máy chủ lọc danh mục theo vai trò mà máy trạm vẫn kiểm được (mục 5.4).
  - Chống "trả bản cũ": danh mục, `server.json` và bản cài app đều mang số phiên bản nằm trong phần được ký. Máy trạm nhớ số cao nhất đã thấy và từ chối bản cũ hơn.
- **Gốc tin cậy của máy trạm** *(em quyết)*: khóa công khai ký của kho (cùng VaultId) nằm trong thư mục cài đầu tiên, tách khỏi `server.json`, và được chép vào `Program Files` lúc tự cài. Bản đầu không có đổi khóa ký (giống bản USB); nếu cần sau này thì làm bằng thông điệp chuyển khóa do khóa cũ ký (mục 11).
- **Admin không cài phần mềm:** chặn ở giao diện (admin không có màn cài). Máy chủ giao mọi khóa gói cho phiên admin vì việc sửa, cập nhật gói và bước DuLieu cần chúng; mỗi lần lấy khóa đều ghi nhật ký. *(Em quyết.)*

### 5.4 Danh mục và quyền xem gói

- **Ký phần đầu danh mục** *(em quyết cách cụ thể)*: admin ký một phần đầu gồm số phiên bản, danh sách đơn vị, cấu hình (tắt BitLocker/IPv6, Secure Boot, quét…) và **mã băm của từng mục gói**.
  - Máy chủ gửi phần đầu đã ký cùng **chỉ những mục gói vai trò đó được thấy**. Máy trạm kiểm chữ ký phần đầu, rồi kiểm mỗi mục nhận được có mã băm nằm trong danh sách.
  - Nhờ vậy lọc được theo vai trò mà không mục nào bị sửa lén.
  - Khóa gói tách khỏi phần ký, chỉ ở máy chủ.
- **Quyền thấy gói:** mỗi gói thêm hai cờ, **Cán bộ đơn vị** và **Khách**, bên cạnh cờ **Hiện** đã có. Đặt theo **Cách 1**, anh chọn 29/11, ảnh 140:
  - hai cột tích trong Quản trị › Phần mềm;
  - tắt Hiện thì hai ô mờ đi;
  - thanh hàng loạt "Cho cán bộ đơn vị thấy / Cho khách thấy / Bỏ đơn vị và khách".
- **Cán bộ trung tâm luôn thấy mọi gói đang Hiện**; không có cột quyền cho trung tâm. Cờ giống nhau cho mọi đơn vị.
- **Máy chủ chỉ gửi gói, tài liệu, khóa và file DuLieu** của các gói vai trò đó được thấy. Bộ cài đặt (bundle) chỉ hiện những phần mềm vai trò đó thấy.
- **File DuLieu** *(em quyết)*:
  - Máy chủ tự xét các dòng của gói theo đơn vị của phiên và chỉ gửi đúng các file lần cài đó cần: file của đơn vị mình, file cố định; dòng `*` thì cả thư mục, đúng như gói được soạn.
  - Trên đĩa máy chủ để nguyên như hiện nay (không mã hóa), chỉ gửi qua HTTPS cho phiên có quyền.

### 5.5 Tải gói

- Tải bằng HTTP Range để tải tiếp khi đứt. Lưu tạm vào `%ProgramData%\SecureInstaller\download\<sha>.part`, kiểm SHA-256 xong mới cài.
- Phần cài và giải mã giữ nguyên `InstallService` (giải mã kiểu luồng vào `TempWorkspace`).
- Máy chủ giới hạn số lượt tải đồng thời (cấu hình), để vài đơn vị không chiếm hết đường truyền.
- **Khóa gói khi mất mạng** *(em quyết)*:
  - App lấy khóa gói ngay khi bắt đầu tải gói đó, chỉ giữ trong bộ nhớ của lần chạy app đó. Tải xong thì cài được dù mạng đã mất.
  - Đóng app trước khi cài thì lần sau phải có mạng để lấy lại khóa.
  - Khóa không bao giờ ghi ra đĩa.
- **Dữ liệu tạm trên máy trạm** *(em quyết)*: hàng đợi nhật ký chờ gửi và bản quét gần nhất (hiện mã hóa bằng VK) chuyển sang mã hóa bằng DPAPI phạm vi máy, vì máy trạm không còn VK.

### 5.6 Tự cài vào máy và tự cập nhật

- **Lần mở đầu tiên** (chạy từ thư mục chép):
  - app chép mình vào `C:\Program Files\SecureInstaller`, mang theo `server.json` và `tools\BCU`;
  - tạo lối tắt trên màn hình và Start;
  - mở lại từ đó. Bản cài trên máy **không có kho**.
- **Mỗi lần mở:** hỏi máy chủ phiên bản app mới nhất.
  - Nếu mới hơn thì tải, kiểm chữ ký admin, rồi một chương trình nhỏ chạy từ thư mục tạm chờ app thoát, thay file và mở lại.
  - Xong mới gửi mật khẩu lên máy chủ. Từ kế hoạch 3c (2026-12-12) màn hình đăng nhập hiện ngay, việc kiểm tra chạy ngầm và phải xong sau khi bấm "Đăng nhập".
- **Admin đưa bản app mới lên** từ Quản trị. Bản app được ký như một gói.
- **Gỡ SecureInstaller khỏi máy:** có cách gỡ sạch (xóa thư mục, lối tắt, dữ liệu tạm). Việc này không xóa các phần mềm đã cài.

### 5.7 Dữ liệu ở máy chủ

- **SQLite** cho:
  - tài khoản, phiên, khóa phiên, khóa tài khoản;
  - Chờ duyệt, Bỏ qua, Máy đã xóa;
  - Sổ sửa chữa, sổ máy quét, nhật ký (kể cả kết quả quét đầy đủ).
- **Danh sách đơn vị và cấu hình** nằm trong phần đầu danh mục đã ký (giữ mô hình hiện nay), chỉ admin sửa từ máy mình. Các bảng SQLite tham chiếu đơn vị theo tên. *(Em quyết.)*
- **Dữ liệu tổng** giữ đúng cách bảo vệ hiện nay: một khối JSON ký bằng khóa admin, có bản sao lưu bản hợp lệ trước. Chỉ admin lưu được. Khối hỏng thì báo `MasterTamperedException` như cũ.
- **File trên đĩa:** gói `.pkg.enc` (đặt tên theo SHA-256), tài liệu, file DuLieu, các bản cài app.
- **Ghi đồng thời:** sổ sửa chữa và Chờ duyệt ghi từng bản ghi, không còn ghi đè cả file. Các quy tắc gộp hiện có (gộp theo mã, `MachineSystemCompare.Compatible`…) chạy ở máy chủ hoặc trong giao dịch.
- **Sao lưu:** ảnh chụp máy ảo Proxmox, cộng một bản sao SQLite hằng đêm vào thư mục sao lưu, giữ số ngày theo cấu hình.

## 6. Vai trò

| Màn / việc | Admin | Cán bộ trung tâm | Cán bộ đơn vị | Khách |
|---|---|---|---|---|
| Cài / gỡ phần mềm | **không** (admin không cài) | mọi gói đang Hiện | gói tích "Cán bộ đơn vị" | gói tích "Khách" |
| Tổng quan | có | có | không | không |
| Danh sách máy, Duyệt máy | có | có (duyệt, nhập… cần khóa admin như hiện nay) | không | không |
| Sửa chữa, cài đặt | có | có | không | không |
| Báo cáo quét của máy mình | có | có | có | có |
| Quản trị | có | không | không | không |
| Đổi mật khẩu của mình | có | có | có | không |
| Đơn vị khi vào phiên | chọn bất kỳ | chọn bất kỳ | **khóa vào đơn vị của tài khoản** | chọn trong danh sách |
| Khóa phiên | có | có | có | không |

- **Cán bộ đơn vị:**
  - admin gắn đơn vị khi tạo tài khoản; anh đặt tên đăng nhập trùng tên đơn vị;
  - mỗi đơn vị một tài khoản, giao cho một người phụ trách; người đó cũng cài các phần mềm nội bộ cho đơn vị.
- **Tạo hàng loạt:** Người dùng › "Tạo tài khoản cho các đơn vị" tạo tài khoản cho mọi đơn vị trong danh sách chưa có tài khoản.
  - Tất cả dùng một **mật khẩu ban đầu chung** do admin gõ.
  - Người dùng phải đổi mật khẩu ở lần đăng nhập đầu tiên.
- **Khách:**
  - không cần mật khẩu, bật hoặc tắt trong Người dùng như hiện nay;
  - ở máy chủ, khách là một phiên quyền thấp nhất, không còn khóa VK suy ra từ VaultId (mô hình đó chỉ còn ở bản USB).
- **Chuyển vai trò cũ:** `UserRole.User` thành Cán bộ trung tâm, `UserRole.Admin` giữ nguyên.
- **Nhập máy vào màn sửa chữa:** khi đã chọn đơn vị, ô tìm máy chỉ hiện máy của đơn vị đó (giữ quy tắc hiện nay).

## 7. Giao diện cần thay đổi (mockup và ảnh duyệt trước khi làm)

1. **Đăng nhập:**
   - bỏ dòng "Kho phiên bản…" khi ở chế độ máy chủ;
   - thông báo "Không kết nối được máy chủ" rõ ràng, có nút "Thử lại";
   - màn "Đang cập nhật SecureInstaller…" khi tự cập nhật.
2. **Màn chọn đơn vị:** khóa đơn vị với cán bộ đơn vị.
3. **Quản trị › Phần mềm:** hai cột "Cán bộ đơn vị" / "Khách" và thanh hàng loạt. Ảnh 140 đã duyệt; nút thứ ba đổi tên thành "Bỏ đơn vị và khách".
4. **Quản trị › Người dùng:**
   - bốn vai trò; ô đơn vị cho cán bộ đơn vị;
   - nút "Tạo tài khoản cho các đơn vị";
   - bắt đổi mật khẩu lần đầu.
5. **Quản trị:** chỗ đưa bản app mới lên; chỗ xem và sửa `server.json`.
6. **Thanh bên:** ẩn các mục theo vai trò.
7. **Hàng đợi cài:** trạng thái "Đang tải x%" và "Chờ mạng".

## 8. Chuyển dữ liệu từ kho hiện có

- **Thao tác:** admin chọn thư mục kho cũ. Công cụ nhập (trong app khi đăng nhập admin, hoặc lệnh Packager) đọc kho, giải mã bằng mật khẩu admin rồi đưa lên máy chủ.
- **Những gì được đưa lên:**
  - danh mục (ký lại theo kiểu phần đầu mới), gói, tài liệu, file DuLieu;
  - người dùng (vai trò cũ chuyển như mục 6; mật khẩu không chuyển được vì kho cũ không lưu băm, nên đặt mật khẩu tạm và bắt đổi);
  - Dữ liệu tổng và bản sao lưu;
  - các file CSV: chờ duyệt, bỏ qua, bị xóa, sổ sửa chữa;
  - sổ máy quét, nhật ký.
- **Cách chạy:**
  - **chạy một lần vào máy chủ còn trống**, có báo cáo số bản ghi mỗi loại;
  - máy chủ đã có dữ liệu thì công cụ từ chối; muốn nhập lại phải xóa dữ liệu máy chủ trước;
  - không sửa kho cũ;
  - bản USB anh dùng riêng không đồng bộ với máy chủ. *(Em quyết.)*

## 9. Kiểm thử

- **Logic mới viết theo TDD:** quyền theo vai trò, lọc danh mục, ký phần đầu danh mục, phiên và khóa phiên, tải tiếp, tự cập nhật (phần quyết định), nhập dữ liệu.
- **API máy chủ:** test tích hợp chạy máy chủ ngay trong tiến trình test (`WebApplicationFactory`) với SQLite tạm. Có test cho **điều cấm số 1**: tài khoản đơn vị và khách xin khóa, gói hoặc tài liệu của gói không được thấy thì bị từ chối.
- **Test bản USB hiện có:** phải tiếp tục qua.
- **Thử thật trên Windows Server và nhiều máy trạm:** theo một danh sách kiểm tra mới (`docs/e2e-server-checklist.md`), kể cả rút dây mạng giữa lúc tải.

## 10. Những điều đã quyết

- Phạm vi A (29/11).
- Một máy chủ ở trung tâm.
- Không duyệt từng lần cài; quyền theo vai trò.
- Bốn vai trò và quyền màn hình như mục 6 (29/11).
- Cách 1 cho quyền thấy gói (29/11).
- Tài khoản đơn vị gắn đơn vị, tên trùng đơn vị, một người phụ trách, giữ khóa phiên, mật khẩu ban đầu chung.
- Máy chủ là Windows Server trên Proxmox, anh tự quản lý.
- App tự chép vào `C:\Program Files\SecureInstaller` và tự cập nhật trước khi làm việc khác.
- Không tới được máy chủ thì báo lỗi và dừng; tải đứt thì tải tiếp; cài xong được khi mất mạng; nhật ký gửi sau.
- Việc ký làm trên máy admin. Admin không cài phần mềm.
- Dùng HTTPS tự ký có ghim khóa, SQLite (lựa chọn của em, 28/11).

## 11. Làm sau (không làm trong bản đầu)

1. **Tự cập nhật khi app tắt:** dịch vụ chạy ngầm hay tác vụ hẹn giờ, anh quyết sau. Số đo trên máy anh:
   - hẹn giờ: mỗi lần kiểm khoảng 0,15 giây, 0,13 giây CPU, 40 MB rồi thoát;
   - chạy ngầm: giữ khoảng 44 MB, khoảng 0,1% một nhân.
   Cần thêm: admin đặt khung giờ cập nhật; máy chủ đánh dấu "bắt buộc cập nhật".
2. **Đăng nhập bằng token VGCA (Bit4id):**
   - dùng `bit4xpki.dll` (PKCS#11) qua Pkcs11Interop (Apache 2.0);
   - máy chủ gửi chuỗi ngẫu nhiên để token ký; admin gắn chứng thư token cho từng tài khoản.
   Câu hỏi còn mở: vai trò nào bắt buộc có token; token thay hay thêm vào mật khẩu; rút token thì khóa app không.
3. P2P trong LAN đơn vị (MonoTorrent hoặc cách khác).
4. Máy chủ thứ hai và đồng bộ bằng USB.
5. App "SecureInstaller Cập nhật" trên máy có Internet.
6. Gói thường/gói nội bộ.
7. Driver máy in/máy quét theo mã phần cứng.
8. Cập nhật theo đợt, giới hạn băng thông theo dải IP.
9. Đổi khóa ký của kho (thông điệp chuyển khóa do khóa cũ ký) và khóa ký riêng cho từng admin.

## 12. Phần để người làm tự quyết

- Bố cục API cụ thể (đường dẫn, dạng JSON), cấu trúc bảng SQLite, cách đánh phiên bản API.
- Thư viện: ASP.NET Core, `Microsoft.Data.Sqlite` (hoặc Dapper nếu cần), `UseWindowsService`. Không thêm thư viện khi vài dòng code là đủ.
- Cách chia giao diện cho các kho trong Core, miễn bản USB vẫn chạy và logic không bị nhân đôi.
- Cách tạo và cài chứng thư tự ký trên máy chủ; công cụ in dấu khóa để đưa vào `server.json`.
- Thứ tự làm. Đề xuất:
  1. máy chủ và đăng nhập;
  2. danh mục, gói, tải tiếp;
  3. các kho dữ liệu;
  4. vai trò và giao diện;
  5. tự cài và tự cập nhật;
  6. nhập dữ liệu;
  7. danh sách kiểm tra thực tế.
