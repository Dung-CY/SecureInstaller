# Checklist kiểm thử máy chủ trên máy ảo (cổng trước mọi bản build thử)

Đây là cổng của `docs/superpowers/backlog-server-2d.md` ("Gate before any test build or release"): đường cập nhật chưa từng chạy thật. Chưa đạt hết các mục dưới đây thì không làm bản build thử hay phát hành.

Chuẩn bị:
- Một máy ảo Windows Server cài theo `docs/HUONG-DAN-MAY-CHU.md` mục 1–3 (snapshot sạch trước khi cài).
- Ít nhất một máy ảo máy trạm Windows 10/11 sạch, có snapshot.
- Một bản sao của một kho thư mục thật (không dùng bản gốc).
- Thư mục máy trạm đóng gói theo mục 4 của hướng dẫn, bản `3.3.0`, có `server.json`.

## Kết quả lần chạy 13/12/2026 (Hyper-V: Windows Server 2025 + Windows 11 LTSC, bản 3.3.0 → 3.3.1 → 3.3.2)

| Mục | Kết quả |
|---|---|
| 1–12, 16, 17, 20 | **Đạt** |
| 13, 14, 15, 18, 19 | Chưa chạy: cần máy in, máy scan USB thật |

- Mục 1: kho mẫu 1.000 máy, 1.500 phiếu sửa, 3.000 dòng nhật ký; ngắt mạng lúc gửi sổ sửa chữa, `--continue` xong đủ số, kho cũ không đổi.
- Mục 7: tắt cứng hai lần (lúc vừa thay tệp đầu, và lúc đang thay các DLL chính); lần mở sau tự thay nốt.
- Mục 10: sau khi khôi phục, máy chủ chỉ còn bản 3.3.1; máy trạm 3.3.2 không bị hạ cấp. Nhớ đưa bản mới nhất lên lại.
- Mục 16: khóa nút Đăng xuất khi đang lưu Sổ sửa chữa chỉ kiểm bằng test tự động (lưu quá nhanh để bấm kịp).
- Chỉ có một máy trạm ảo: "máy thứ hai" được giả bằng Packager, bằng lời gọi đăng nhập thẳng tới máy chủ, hoặc bằng tệp `client-state.dat` cũ.
- Chưa thử: Windows 10, nhiều máy trạm cùng tải, ứng dụng Cập nhật trên máy ảo.

Lỗi tìm ra trong lần chạy và đã sửa: xem `docs/superpowers/backlog-3d.md`, mục "VM run".

## Kết quả lần chạy 15/12/2026 (mục 21, bản 3.3.3 → 3.3.4)

- Cài `.msi` im lặng, không mở chương trình: tác vụ `SecureInstaller - Chay ngam` có ngay (SYSTEM, sau khởi động 12 phút 13 giây, 4 giờ một lần). Khởi động lại, không đăng nhập Windows: tác vụ chạy sau 12 phút, máy chủ nhận điểm danh và dòng quét "Tự động".
- Máy chủ tắt: tác vụ thoát sau 7 giây, không ghi lỗi; bật lại thì chạy bình thường.
- Đẩy đồng hồ hai máy lên 8 ngày (ngày quét nằm trong tệp mã hóa): máy quét lại; chạy lần nữa ngay thì không quét.
- Bản 3.3.4 lên máy chủ: chương trình đang mở thì giữ 3.3.3 (gói tải sẵn); đóng rồi chạy tác vụ thì lên 3.3.4 sau 10 giây, không cửa sổ nào hiện. `--self-check` của 3.3.4 đạt.
- Gỡ `.msi`: không còn tác vụ, không còn `C:\Program Files\SecureInstaller`.
- Chưa đạt trọn: gỡ ngay sau một lần tự cập nhật còn để lại `%ProgramData%\SecureInstaller\update` (306 MB, bản đã giải nén; thường được dọn ở lần chạy sau). Đơn vị trong điểm danh để trống cho tới khi có người mở chương trình chọn đơn vị.
- Lưu ý khi thử: `Restart-VM -Force` ngay sau khi cài là ngắt điện, Windows chưa kịp ghi registry nên mất tác vụ; khởi động lại từ trong Windows.

## Kết quả lần chạy 16/12/2026 (mục 22, bản 1.1, `.msi` máy trạm)

- Quản trị gửi từ chương trình trên SI-CL1 (đăng nhập admin, máy chủ SI-SRV). Thông báo `Quan trọng` cho tất cả: tác vụ chạy ngầm ghi `thong-bao.json`, ô góc sọc đỏ; **Xem chi tiết** hỏi UAC, đăng nhập xong mở thẳng trang Thông báo; cột `Đã đọc` lên `0 / 1` rồi `1 / 1` sau lần chạy ngầm kế tiếp.
- Thông báo cho AnBinh không tới máy LamThao. Ô `Thường` sọc xanh tự ẩn sau khoảng 10 giây, không hiện lại, cột `Đã đọc` giữ `0 / 1` (chỉ "đã hiện"). Thu hồi hỏi lại rồi mất khỏi danh sách và khỏi `thong-bao.json` ở lần chạy sau.
- Khách đơn vị LamThao: băng đỏ trên danh sách, số đỏ ở mục Thông báo, trang Thông báo đúng mẫu; **Đã đọc** làm mất băng và số.
- Quyền: `thong-bao.json` Users chỉ đọc; `thong-bao-da-doc` Users chỉ `RX,WD` (tạo tệp, không xóa). Gỡ `.msi`: không còn tác vụ nào, `thong-bao.json`, `thong-bao-da-doc` hay thư mục chương trình.
- Khác với bước ghi trong mục: tác vụ `SecureInstaller - Thong bao` được chạy tay (`Start-ScheduledTask`) thay cho đăng xuất/đăng nhập Windows, và tài khoản Windows dùng thử là quản trị; quyền thư mục được đọc bằng `icacls`, chưa thử xóa từ một tài khoản thường.
- Lỗi tìm ra và đã sửa: mục **Thông báo** ở thanh bên luôn ẩn (`2973053`).
- Ghi nhận: ô chọn đơn vị ở "Gửi tới" không có ô tìm; đã thêm ô tìm sau lần chạy (`663c4fa`).

Mỗi mục tick sau khi đạt; ghi lại lỗi và `crash.log` (`%LOCALAPPDATA%\SecureInstaller\crash.log` của tài khoản quản trị UAC) nếu không đạt.

1. **Đẩy dữ liệu từ kho thật (`push-data`)**
   - [x] Làm: trên bản sao kho thật chạy `push-server` rồi `push-data` (hướng dẫn mục 3.1–3.2). Ngắt mạng giữa chừng một lần, rồi chạy lại `push-data` với `--continue` bằng cùng tệp Packager.
   - Kết quả mong đợi: dòng `Đã nhập: ...` khớp số liệu kho cũ (Dữ liệu tổng, chờ duyệt, bỏ qua, đã xóa, sổ sửa chữa, sổ máy quét, nhật ký); không dòng nào bị nhân đôi sau `--continue`; nhật ký trong Quản trị › Nhật ký giữ đúng tên người dùng cũ; kho cũ không bị sửa.

2. **Cài lần đầu từ USB**
   - [x] Làm: trên máy trạm sạch chạy `SecureInstaller.exe` từ USB, chấp nhận UAC.
   - Kết quả mong đợi: hiện `Đang cài SecureInstaller vào máy…`; có `C:\Program Files\SecureInstaller` (có `server.json`, không có `vault`, `logs`, `DuLieu`); lối tắt SecureInstaller trên Desktop và Start menu của mọi người dùng; chương trình tự mở lại từ `Program Files`. Chạy lại một USB bản cũ hơn: máy không bị hạ cấp.

3. **Đăng nhập từng vai trò**
   - [x] Làm: đăng nhập lần lượt Quản trị, Cán bộ trung tâm (tài khoản chuyển từ kho cũ, mật khẩu tạm), Cán bộ đơn vị (tạo bằng "Tạo tài khoản cho các đơn vị"), và "Vào chế độ khách" (sau khi bật "Chế độ khách").
   - Kết quả mong đợi: mật khẩu tạm / mật khẩu đầu bắt đổi mật khẩu ở lần đăng nhập đầu; mỗi vai trò thấy đúng màn hình của mình; cùng tài khoản đăng nhập ở máy thứ hai bị từ chối cho tới khi "Gỡ khóa" hoặc quá 3 phút.

4. **Cài phần mềm theo vai trò**
   - [x] Làm: cài một phần mềm bằng Cán bộ trung tâm, một phần mềm được tích "Cán bộ đơn vị" bằng Cán bộ đơn vị, một phần mềm được tích "Khách" bằng Khách.
   - Kết quả mong đợi: cài thành công; Cán bộ đơn vị và Khách chỉ thấy phần mềm được tích cho mình; nhật ký cài hiện trong Quản trị › Nhật ký (khách ghi là "Khách").

5. **Tải lên bị từ chối và tải lên 90 MB**
   - [x] Làm: ở Quản trị › Máy chủ chọn một gói `.zip` có thư mục `vault`; rồi một gói thiếu `wpfgfx_cor3.dll`. Sau đó thêm/cập nhật một phần mềm có bộ cài khoảng 90 MB qua Quản trị.
   - Kết quả mong đợi: hai gói đầu bị từ chối với `Gói có dữ liệu của kho (vault). ...` và `Gói thiếu tệp wpfgfx_cor3.dll ...`, không có gì lên máy chủ; phần mềm 90 MB lên đủ và cài được trên máy trạm.

6. **Phát hành bản mới, máy trạm tự cập nhật**
   - [x] Làm: đóng gói `-Version 3.3.1`, nén zip (hướng dẫn mục 6), "Đưa lên máy chủ" từ máy quản trị; mở SecureInstaller trên máy trạm bản 3.3.0, đăng nhập.
   - Kết quả mong đợi: máy quản trị chạy kiểm tra gói rồi gửi lên; máy trạm hiện ngay màn hình đăng nhập, bấm Đăng nhập xong mới hiện `Đang cập nhật SecureInstaller lên bản 3.3.1…`, tải, thay tệp, mở lại; Thuộc tính của `C:\Program Files\SecureInstaller\SecureInstaller.exe` là 3.3.1. Đưa lên lại một bản 3.3.1 hoặc thấp hơn: `Bản ... không mới hơn bản đang có trên máy chủ (...).`

7. **Tắt ngang lúc đang thay tệp, rồi khởi động lại**
   - [x] Làm: phát hành 3.3.2; trên máy trạm, trong lúc đang thay tệp, tắt cứng máy ảo (Stop trên Proxmox); bật lại, mở SecureInstaller.
   - Kết quả mong đợi: lần mở sau hoàn tất bản 3.3.2 hoặc mở lại được (không mất chương trình); nếu kẹt, cách gỡ ở hướng dẫn mục 9.2 đưa máy về chạy được.

8. **Làm việc khi mất mạng, nhật ký về sau**
   - [x] Làm: trên máy trạm đã đăng nhập, ngắt mạng tới máy chủ, thực hiện vài thao tác được ghi nhật ký (quét lại); nối mạng, đăng xuất, đăng nhập lại **cùng tài khoản**.
   - Kết quả mong đợi: thao tác không báo lỗi; sau lần đăng nhập lại, các mục nhật ký hiện trong Quản trị › Nhật ký với đúng tài khoản và giờ gốc. Đăng nhập bằng tài khoản khác trên máy đó không gửi các mục này.

9. **Đổi danh sách địa chỉ**
   - [x] Làm: Quản trị › Máy chủ thêm địa chỉ thứ hai (IP), Lưu danh sách; máy trạm đăng nhập một lần, thoát, mở lại; rồi tạm làm địa chỉ đầu không gọi được.
   - Kết quả mong đợi: máy trạm nhận danh sách mới ở lần đăng nhập, dùng từ lần mở sau, và kết nối qua địa chỉ thứ hai khi địa chỉ đầu không gọi được.

10. **Khôi phục bản sao lưu cũ của máy chủ và gỡ**
    - [x] Làm: sao lưu `DataDir` (hướng dẫn mục 8.1); bấm "Lưu cấu hình" vài lần để tăng phiên bản danh mục; máy trạm mở để nhận; khôi phục bản sao lưu (mục 8.2); mở máy trạm.
    - Kết quả mong đợi: máy trạm báo `Danh mục trên máy chủ (bản X) cũ hơn bản máy này đã từng thấy (bản Y). ...`; làm theo mục 8.3 (xóa `client-state.dat` trên máy quản trị, "Lưu cấu hình" đến khi vượt Y) thì máy trạm nhận lại bình thường.

11. **Cập nhật chương trình máy chủ giữ chứng chỉ**
    - [x] Làm: đóng gói lại máy chủ, cập nhật theo hướng dẫn mục 2.1 (dừng dịch vụ, `robocopy ... /XF appsettings.json server.json`, chạy lại `install-server.ps1`).
    - Kết quả mong đợi: dòng `Mã ghim chứng chỉ: ...` giống hệt trước khi cập nhật; máy trạm đăng nhập bình thường không cần chép `server.json`.

12. **Đổi chứng chỉ sau khi đã lưu danh sách địa chỉ**
    - [x] Làm: sau bước 9 (đã có danh sách đã ký), chạy `install-server.ps1 ... -NewCert`, `client-config`; làm mục 7.2 theo thứ tự (máy quản trị chép `server.json`, Lưu danh sách; rồi từng máy trạm chép `server.json`); máy trạm đăng nhập, thoát, mở lại hai lần.
    - Kết quả mong đợi: máy trạm vẫn kết nối ở mọi lần mở (danh sách cũ mang mã ghim cũ bị bỏ qua, danh sách mới được nhận).

13. **Cài driver máy in USB thật (kho đã có driver)**
    - [ ] Chuẩn bị: một máy in USB Windows không tự nhận (ví dụ Canon LBP 2900, nối thẳng vào máy trạm hoặc chuyển USB vào máy ảo), máy trạm ngắt Internet để Windows Update không tự cài driver; driver 64-bit của hãng đã giải nén, thêm bằng Quản trị › Driver › Thêm driver….
    - [ ] Làm: cắm máy in, đăng nhập bằng Cán bộ đơn vị, bấm **Cài ngay** ở nhóm "Máy in, máy scan"; in trang thử. Làm lại một lần trên máy mà tài khoản UAC khác tài khoản Windows đang đăng nhập.
    - Kết quả mong đợi: Windows không bật hộp hỏi nào; dòng trong hàng chờ báo thành công và thiết bị biến khỏi nhóm ở màn hình chính, ở trang "Máy in, máy scan" chuyển thành `Đang dùng tốt`; máy in mới là máy in mặc định của **người đang đăng nhập Windows** (cả sau khi đăng xuất, đăng nhập lại); trang thử in ra; Quản trị › Driver tăng "Số máy đã cài", Nhật ký có "Cài driver". Ghi lại mã phần cứng thật của máy in trong Device Manager (có đủ cả `USBPRINT\...` và mã không tiền tố hay không).

14. **Thiết bị kho chưa có driver: báo, xuất, tải, nhập**
    - [ ] Làm: cắm một máy in hoặc máy scan mà kho chưa có driver và Microsoft Update Catalog có (ví dụ Canon LiDE 110/120); đăng nhập máy trạm; làm đủ vòng ở hướng dẫn mục 10.2; mở lại máy trạm và bấm Cài ngay. Thử thêm một máy không có trên Catalog (ví dụ LBP 2900).
    - Kết quả mong đợi: máy trạm hiện `đã báo quản trị`; Quản trị › Thiết bị cần xử lý có đúng một dòng `Chưa có driver` với đúng số máy, đơn vị; ứng dụng Cập nhật báo `Đã tải` (LBP 2900: `Không tìm thấy`); nhập zip xong dòng đó tự ẩn; máy trạm cài được; máy scan quét được bằng ứng dụng Scan của Windows.

15. **Driver cài lỗi và driver bị từ chối**
    - [ ] Làm: rút cáp máy in ngay sau khi bấm Cài ngay; bấm Thêm driver… rồi gõ tay đường dẫn một tệp `.exe` vào ô tên tệp (hộp chọn chỉ hiện `.inf`, `.zip`, `.cab`); thử Thêm driver… với một driver chỉ do hãng tự ký, và với một driver WHQL đã thêm một dòng chú thích vào tệp `.inf`.
    - Kết quả mong đợi: dòng trong hàng chờ báo lỗi, máy in mặc định giữ nguyên, hộp "Cách khắc phục" mở; cả ba lần thêm bị từ chối với đúng thông báo ở hướng dẫn mục 10.3 (`Không nhận tệp .exe...`, `Driver chưa được Microsoft kiểm định...`, `Tệp .inf đã bị sửa...`) và không có gì vào kho.

16. **Đăng nhập, đăng xuất, thanh bên (không cần phần cứng)**
    - [x] Làm: mở chương trình khi máy chủ chạy, rồi khi máy chủ tắt; đăng nhập sai rồi đúng mật khẩu; đóng cửa sổ khi đang ở bước "Chuẩn bị thông tin máy"; đăng xuất rồi đăng nhập ngay bằng tài khoản khác; thử đăng xuất khi đang cài phần mềm và khi đang lưu Sổ sửa chữa; thu gọn thanh bên, thoát, mở lại.
    - Kết quả mong đợi: màn hình đăng nhập hiện ngay; thẻ "Đang vào hệ thống…" tích từng bước; sai mật khẩu thì giữ tên đăng nhập; đang bận thì nút Đăng xuất bị khóa kèm lý do; tài khoản vừa đăng xuất mở được ngay ở máy khác; thanh bên giữ trạng thái đã chọn.

17. **Cài xong rồi rời màn hình bằng thanh bên**
    - [x] Làm: cài một phần mềm, đợi "Hoàn tất", không bấm "Quay lại" mà bấm một mục ở thanh bên; rồi về "Cài phần mềm".
    - Kết quả mong đợi: mọi nút Cài, Gỡ, Quét lại, Quản trị dùng được bình thường.

18. **Tự sửa lỗi máy in (máy in USB thật; giả lập USB trong máy ảo chỉ thay được một phần)**
    - [ ] Làm: lần lượt tắt dịch vụ Print Spooler; đặt máy in "Use Printer Offline"; tạm dừng máy in; in khi máy in tắt để lệnh in kẹt; tắt thiết bị trong Device Manager. Sau mỗi lần bấm **Quét lại thiết bị** rồi **Sửa lỗi**. Với lệnh in kẹt, thử cả "Không" và "Có".
    - [ ] Làm: rút giấy rồi in; cắm hai máy in cùng đời; in bằng một máy in khác trong lúc sửa.
    - Kết quả mong đợi: mỗi lỗi được nhận ra đúng tên và sửa được; trả lời "Không" thì không lệnh in nào bị xóa; hết giấy thì báo `Cần bạn làm tiếp.` và không gửi quản trị; máy in đang in không bị ngắt; lỗi không sửa được xuất hiện ở Quản trị › Thiết bị cần xử lý, "Đánh dấu đã xử lý" làm ẩn dòng; máy sửa hoặc cài được sau đó thì dòng tự ẩn (cả khi cắm sang cổng USB khác).
    - Ghi lại: HardwareID của máy in USB và của hàng in (`SWD\PRINTENUM\...`), `ContainerID` của hai mục, mã trong sự kiện 372 của `Microsoft-Windows-PrintService/Admin`, `StatusMask` của lệnh in sau khi xóa; thiết bị được bật lại có còn bật sau khi khởi động lại máy không; cài đè driver có sinh thêm hàng in "(Copy 1)" không.

19. **Mang driver sang máy khác bằng USB**
    - [ ] Làm: tải hai driver ra USB FAT32 và USB exFAT; sang một máy Windows 10 và một máy Windows 11 không có SecureInstaller, bấm đúp CAI-DRIVER khi máy in đã cắm, rồi khi chưa cắm. Thử USB gần đầy, USB khóa ghi, rút USB giữa chừng, bấm Hủy. Tắt mạng tới máy chủ giữa lúc tải.
    - Kết quả mong đợi: có máy in thì báo `XONG` và in được; chưa có thì báo `DA THEM DRIVER, nhung chua co thiet bi nao nhan...`; mọi trường hợp lỗi có thông báo rõ và không để lại thư mục trông như đã tải xong.

20. **Lỗi của các máy và gói gửi hỗ trợ**
    - [x] Làm: trên máy trạm cài một phần mềm chắc chắn lỗi (ví dụ gói MSI bị chặn bởi bản mới hơn đã có); gây một lỗi của chương trình trước khi đăng nhập; đăng nhập. Ở máy quản trị mở Quản trị › Lỗi, tích hai dòng, **Đóng gói gửi hỗ trợ…**, lưu, giải nén tệp; rồi **Đánh dấu đã sửa…**.
    - Kết quả mong đợi: mỗi lỗi một dòng, có phiên bản và bản Windows; nội dung tệp giống hệt phần xem trước, không có tên máy, tài khoản, đơn vị, serial, MAC, địa chỉ máy chủ; dòng đã đánh dấu thành `Đã sửa ...`, gặp lại lỗi thì thành `Vẫn còn lỗi`; tab Nhật ký vẫn ghi đúng máy bị lỗi.

21. **Chạy ngầm và điểm danh (không cần phần cứng)**
    - [x] Làm: cài máy trạm bằng `.msi`, không mở chương trình, khởi động lại máy và không đăng nhập Windows; đợi 15 phút. Tắt máy chủ rồi khởi động lại máy trạm, bật lại máy chủ, chạy lại tác vụ `SecureInstaller - Chay ngam`. Lùi ngày quét gần nhất 8 ngày rồi chạy tác vụ. Tải một bản mới lên máy chủ rồi chạy tác vụ khi chương trình đang đóng, và khi đang mở. Gỡ `.msi`.
    - Kết quả mong đợi: Danh sách máy ghi `Hôm nay` cho máy đó dù chưa ai đăng nhập; máy chủ tắt thì lần chạy sau báo được; máy được quét lại, `Quét lần cuối` là hôm nay; bản mới được lắp khi chương trình đóng và không cửa sổ nào hiện ra, đang mở thì để lần sau; gỡ xong không còn tác vụ nào.

22. **Thông báo tới máy trạm (plan 3h)**
    - [x] Làm: trên SI-SRV đăng nhập quản trị, mục **Thông báo**, gửi một thông báo `Quan trọng` tới đơn vị của SI-CL1 và một thông báo `Thường` tới đơn vị khác; chạy tác vụ `SecureInstaller - Chay ngam` trên SI-CL1, đăng xuất rồi đăng nhập Windows bằng tài khoản thường. Bấm **Xem chi tiết**. Gửi thêm một thông báo `Thường` tới đơn vị của SI-CL1, chạy lại hai tác vụ. Chạy lại tác vụ chạy ngầm rồi xem danh sách đã gửi. **Thu hồi** một thông báo, chạy lại hai tác vụ. Gỡ `.msi`.
    - Kết quả mong đợi: ô góc hiện thông báo `Quan trọng` (sọc đỏ), không thấy thông báo của đơn vị khác; **Xem chi tiết** hỏi quyền quản trị rồi mở thẳng trang **Thông báo**; ô `Thường` tự ẩn sau 10 giây và không hiện lại; băng và trang Thông báo trong chương trình khớp, **Đã đọc** làm mất băng và số đỏ; cột `Đã đọc` trên máy chủ tăng thành `1 / 1`; thông báo đã thu hồi không hiện nữa; thư mục `thong-bao-da-doc` không cho người dùng thường xóa tệp; gỡ xong không còn tác vụ `SecureInstaller - Thong bao`, `thong-bao.json` và `thong-bao-da-doc`.
