# SecureInstaller — thông báo ở góc màn hình: thiết kế

Bản nháp chờ người dùng duyệt, 2026-12-16. Ảnh mẫu đã duyệt 2026-12-15: `D:\SecureInstaller-3.1-anh-duyet\15-12\mau-25a…25d`. Chỉ có ở bản máy chủ.

**Bổ sung 2026-12-16 (ảnh mẫu 29a–29d đã duyệt):** "Thông báo" là một mục ở thanh bên cho mọi tài khoản (quản trị: soạn, gửi, thu hồi; tài khoản khác: xem lại thông báo của đơn vị trong 30 ngày, nút "Đã đọc", số chưa đọc ở thanh bên), không phải tab Quản trị. Các tab Quản trị gom thành 4 nhóm: Kho phần mềm, Người dùng, Theo dõi, Cài đặt. Chỗ nào dưới đây khác thì theo kế hoạch `docs/superpowers/plans/2026-12-16-secureinstaller-thong-bao-3h.md`.

## 1. Mục đích

Máy trạm không mở cả SecureInstaller khi bật Windows (4–5 nghìn máy sẽ cùng hiện UAC — người dùng, 2026-12-15). Thay vào đó, **chỉ khi có việc** mới hiện một ô nhỏ ở góc phải dưới:
- máy có phần mềm cần cập nhật (25a);
- quản trị gửi thông báo (25b).

Mở chương trình thì thông báo chưa đọc nằm trên cùng danh sách phần mềm, có nút "Đã đọc" (25c). Quản trị soạn và gửi thông báo ở Quản trị › Thông báo, xem bao nhiêu máy đã đọc (25d).

## 2. Mục tiêu, không làm, không được xảy ra

**Mục tiêu**
- Một chương trình nhỏ `SecureInstaller.ThongBao.exe`, chạy bằng quyền người dùng thường (không UAC), hiện ô góc rồi tự tắt.
- Ô "Phần mềm · N phần mềm cần cập nhật" liệt kê tối đa 3 tên rồi "…", nút "Mở SecureInstaller" / "Để sau".
- Ô "Thông báo từ quản trị · Quan trọng|Thường": tiêu đề, nội dung, nút "Xem chi tiết" (mở SecureInstaller) / "Để sau".
- Quan trọng ở lại tới khi bấm; Thường tự ẩn sau 10 giây.
- Quản trị: soạn (tiêu đề, nội dung, gửi tới tất cả hoặc các đơn vị chọn, hiện từ ngày, đến ngày, mức), danh sách đã gửi với số máy đã đọc / đã nhận, thu hồi.

**Không làm**
- Biểu tượng ở khay hệ thống, chương trình chạy thường trực (người dùng chọn cách A, 2026-12-16).
- Bản portable (không có máy chủ, không có phần chạy ngầm).
- Tự cài/cập nhật phần mềm từ ô thông báo: nút chỉ mở SecureInstaller (có UAC), người dùng tự bấm Cập nhật.
- Thông báo theo từng máy hay từng người dùng; sửa thông báo đã gửi (thu hồi rồi gửi lại).
- Ô thông báo của Windows (Action Center) — cách B, bỏ.

**Không được xảy ra**
- Chương trình nhỏ đòi quyền quản trị, chạy mãi, hay làm hỏng việc đăng nhập Windows khi lỗi (mọi lỗi: tắt im lặng, ghi `CrashLog`).
- Nút trong ô thông báo chạy thứ gì khác `SecureInstaller.exe` cạnh chính nó. Nội dung thông báo chỉ là chữ: không link, không lệnh.
- Người dùng thường sửa được nội dung thông báo trên máy (file do SYSTEM ghi, người dùng chỉ đọc).

## 3. Cách làm (đã chọn A)

| Cách | Nội dung | Kết quả |
|---|---|---|
| **A** | Chương trình nhỏ chạy lúc đăng nhập Windows và mỗi 4 giờ, đọc file kết quả do phần chạy ngầm ghi, có việc thì hiện ô góc rồi tắt | **Chọn** (2026-12-16) |
| B | Như A nhưng dùng ô thông báo của Windows | Bỏ: khác ảnh mẫu, "Không làm phiền" chặn được, Quan trọng khó giữ lại |
| C | Chương trình nằm ở khay hệ thống | Bỏ: chạy cả ngày trên hàng nghìn máy, tự cập nhật khó hơn |

## 4. Luồng dữ liệu

1. **Phần chạy ngầm (SYSTEM, `--background`, mỗi 4 giờ)** — thêm một việc sau điểm danh:
   - hỏi máy chủ các thông báo đang hiệu lực cho đơn vị của máy (`GET /api/notices?unit=&ids=`, không cần đăng nhập, giống `/api/presence`); máy chủ ghi máy này "đã nhận";
   - đếm phần mềm cần cập nhật theo đúng luật "Cần cập nhật" của danh sách chính (`VersionComparer` + `UpdateSources.Effective`, gói ẩn bỏ qua), chỉ trên các gói tài khoản đăng nhập lần trước nhìn thấy;
   - gửi các dấu "đã đọc" đang chờ (`POST /api/notices/read`);
   - ghi `%ProgramData%\SecureInstaller\thong-bao.json` (SYSTEM/Administrators ghi, Users chỉ đọc): danh sách cập nhật (tên, phiên bản) + thông báo (id, tiêu đề, nội dung, mức, đến ngày).
   - Muốn đếm được thì `BackgroundSettings` lưu thêm danh sách gói rút gọn: id, tên, phiên bản, cách nhận biết, nguồn cập nhật, ẩn. Không khóa, không đường dẫn tệp; vẫn mã hóa bằng khóa máy như hiện nay.
2. **Chương trình nhỏ (người dùng, tác vụ hẹn giờ "SecureInstaller Thông báo")** — chạy lúc đăng nhập Windows và mỗi 4 giờ, trong phiên của từng người đang đăng nhập (nhóm Users, quyền thường):
   - đọc `thong-bao.json`; chọn tối đa **một** ô để hiện: thông báo Quan trọng chưa đọc trước, rồi thông báo Thường chưa hiện, rồi "cần cập nhật" (nhiều nhất một lần mỗi ngày);
   - không có gì thì tắt ngay;
   - "Mở SecureInstaller"/"Xem chi tiết" chạy `SecureInstaller.exe` cạnh nó; bấm vào ô thông báo cũng tính là đã đọc;
   - "Để sau"/✕: ẩn; Quan trọng hiện lại ở lần chạy sau, Thường không hiện lại.
   - Ghi dấu vào `%ProgramData%\SecureInstaller\thong-bao-da-doc\` (Users được tạo tệp, không đọc được tệp của người khác là không cần): một tệp nhỏ mỗi thông báo đã đọc/đã hiện. Lần chạy ngầm sau gửi các dấu "đã đọc" lên.
3. **Trong chương trình (25c)**: sau đăng nhập, `GET` thông báo bằng phiên đăng nhập; chưa đọc → băng trên cùng màn hình Cài phần mềm, nút "Đã đọc" gửi dấu đọc ngay (và ghi tệp dấu như trên để ô góc không hiện lại).
4. **Máy chủ**: bảng `notices(id, json)` và `notice_seen(id, machine, read)`; đếm theo máy (`MachineSystemCompare.Canon(ids)`), không theo người dùng Windows.
   - Admin: `POST /admin/notices` (gửi), `GET /admin/notices` (danh sách + đã đọc/đã nhận), `DELETE /admin/notices/{id}` (thu hồi).
   - Máy trạm: `GET /api/notices`, `POST /api/notices/read` — giới hạn kích thước và số lượng như `/api/presence`.
   - Ghi nhật ký `notice-send`, `notice-revoke` (nhóm "Khác" của Nhật ký, hoặc nhóm riêng nếu người dùng muốn).

## 5. Màn hình và chữ (chép đúng ảnh mẫu)

- Ô góc: rộng 410, sát góc phải dưới của vùng làm việc màn hình chính (trên thanh tác vụ), viền trái màu theo loại (cam: Phần mềm, đỏ: Quan trọng, xanh: Thường), logo + "SecureInstaller", ✕. Theme Soft UI và font Be Vietnam Pro như chương trình chính.
- Quản trị › Thông báo (chỉ bản máy chủ, chỉ Admin): form + danh sách STT, chọn tất cả, "Đã gửi", "Tới", "Thời gian", "Đã đọc" (`đã đọc / đã nhận`), nút "Thu hồi" các dòng đã tích (hỏi trước). Tiêu đề ≤ 80 ký tự, nội dung ≤ 500.
- Băng trong chương trình: "THÔNG BÁO TỪ QUẢN TRỊ · dd/MM/yyyy", tiêu đề, nội dung, "Đã đọc". Nhiều thông báo thì xếp chồng, mới nhất trên.

## 6. Cài đặt, cập nhật, gỡ

- `SecureInstaller.ThongBao.exe` (project mới `src/Installer.Notifier`, WPF, asInvoker) nằm cạnh `SecureInstaller.exe`, đi cùng gói tự cập nhật và MSI.
- **Viết trên .NET Framework 4.6.2** (có sẵn trong mọi Windows 10 1607+ và Windows 11, đúng mức tối thiểu của .NET 8), không phải .NET 8 tự chứa: chương trình hiện ~110 MB, ngân sách 120 MB, một exe WPF .NET 8 tự chứa thêm ~60 MB; bản .NET Framework chỉ vài trăm KB (thử 2026-12-16: 5 KB, cộng font ~1 MB). Vì vậy nó không dùng được `Installer.Core`: chỉ đọc `thong-bao.json` (định dạng cố định, `DataContractJsonSerializer`), ghi tệp dấu, hiện ô góc. Mọi tính toán (đếm cập nhật, lọc thông báo) do phần chạy ngầm làm sẵn. Quyết định của người lập thiết kế, 2026-12-16.
- Tác vụ hẹn giờ đăng ký cùng chỗ với tác vụ chạy ngầm (`Background.Register`, chỉ bản đã cài vào Program Files); MSI gỡ thì xóa cả hai tác vụ và `thong-bao.json`, `thong-bao-da-doc\`.
- Phải chạy trên mọi bản Windows 10/11 (`docs/compatibility.md`).

## 7. Rủi ro chấp nhận

- `GET /api/notices` không cần đăng nhập: ai trong mạng nội bộ biết tên đơn vị cũng đọc được thông báo của đơn vị đó. **Thông báo không được chứa mật khẩu hay thông tin mật** — form ghi rõ dòng này.
- Thông báo tới chậm tối đa khoảng 4 giờ (hoặc tới lần đăng nhập Windows sau).
- "Đã đọc" đếm theo máy: máy nhiều người dùng, một người đọc là cả máy tính đã đọc.
- Máy tắt lâu ngày không nhận; thông báo hết hạn ("Đến ngày") thì không hiện nữa.

## 8. Để người lập kế hoạch quyết

Tên lớp, chia task, cách ghi tác vụ hẹn giờ cho nhóm Users (XML như tác vụ chạy ngầm), giao diện chi tiết của tab Quản trị theo ảnh 25d (ảnh thật phải được duyệt trước khi build).
