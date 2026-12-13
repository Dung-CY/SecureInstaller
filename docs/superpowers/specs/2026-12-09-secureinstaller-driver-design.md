# SecureInstaller — cài driver máy in và máy scan (USB): thiết kế

Bản nháp chờ người dùng duyệt, 2026-12-09.

**Kiểm chứng (2026-12-09):** driver chính thức của Canon cho LBP 2900, bản 64-bit (`LBP2900_R150_V330_W64_uk_EN_2.exe`, R1.50 Ver.3.30), có file `.cat` mang chữ ký hợp lệ "Microsoft Windows Hardware Compatibility Publisher" (WHQL). File `.inf` khai `Class=Printer`, mã `USBPRINT\CanonLBP2900287A`, có phần `NTamd64`. Thư mục driver 7,7 MB, 46 file; bộ cài đầy đủ 11 MB. Như vậy cách a dùng được với LBP 2900.

Nhánh `feat/server-2a`. Đây là phần C2 trong kế hoạch bản máy chủ, làm sau đợt 3a (ứng dụng Cập nhật).

## 1. Mục đích

Các đơn vị có rất nhiều đời máy in và máy scan khác nhau. Tìm driver trên mạng cho từng đời máy mất nhiều thời gian, và người dùng không tự cài được (người dùng, 2026-12-09). Ba việc cần đạt:
- SecureInstaller tự nhận ra máy in và máy scan cắm USB chưa có driver.
- Driver lấy từ kho đã mã hóa và đã ký, gói càng nhỏ càng tốt.
- Người dùng chỉ phải bấm một lần.

Thiết bị nào chưa có driver trong kho thì máy trạm tự báo về máy chủ. Quản trị thấy danh sách đó, tải driver trên máy có internet bằng ứng dụng "SecureInstaller Cập nhật", rồi nhập vào kho như phần mềm thường.

## 2. Mục tiêu, không làm, không được xảy ra

> **Bổ sung 2026-12-12 (kế hoạch 3c, `docs/superpowers/plans/2026-12-12-secureinstaller-driver-3c.md`):** có trang "Máy in, máy scan", tự sửa lỗi thường gặp, "Tải về…" driver cho máy khác. Tab "Thiết bị chưa có driver" đổi tên thành "Thiết bị cần xử lý" và có thêm các dòng lỗi. Chỗ nào dưới đây khác kế hoạch 3c thì theo kế hoạch 3c.

**Mục tiêu**
- Nhận diện máy in và máy scan **cắm USB** bằng mã phần cứng: VID/PID, compatible ID và mã IEEE 1284 của máy in. Không cần quản trị gán tay: chương trình tự ghép mã của thiết bị với danh sách mã ghi trong file `.inf` của driver.
- Driver dạng gói `.inf` gồm `.inf`, `.cat` (có chữ ký) và các file mà `.inf` trỏ tới. Cài ngầm bằng `pnputil`.
- Máy trạm báo thiết bị thiếu driver về máy chủ. Quản trị có danh sách "Thiết bị chưa có driver" và nút xuất danh sách cho ứng dụng Cập nhật.
- Ứng dụng Cập nhật tra Microsoft Update Catalog theo mã phần cứng, tải gói driver rồi xuất vào cùng tệp zip cập nhật. Không tìm được thì quản trị thêm driver tải tay.
- Khi có driver: mở SecureInstaller thấy "… chưa có driver — Cài ngay", bấm một lần (người dùng chọn cách B, 2026-12-09). Máy in vừa cài được đặt làm máy in mặc định. Máy scan cài driver để dùng ứng dụng "Scan" của Windows, kèm phần mềm scan của hãng nếu quản trị đã gắn.
- Giữ dung lượng nhỏ theo thứ tự người dùng đã duyệt:
  1. Thiết bị Windows đã tự nhận thì không đụng tới.
  2. Dùng chung gói khi nhiều đời máy cùng một driver.
  3. Nén khi lưu.
  4. Ưu tiên driver chung của hãng.
  5. Bỏ phần cho máy 32-bit và ARM: để sau, không làm trong đợt này.

**Không làm (đợt này)**
- Máy in mạng hoặc máy in dùng chung qua LAN (người dùng: chỉ cắm USB).
- Tự cài khi vừa cắm mà không mở SecureInstaller, tức là không có tiến trình chạy nền (cách A, để sau).
- **Không bao giờ** lấy tệp driver từ máy trạm (`pnputil /export-driver`). Người dùng bỏ cách này (2026-12-10) vì máy trạm có thể nhiễm virus và có thể gửi lên một driver thật nhưng có lỗ hổng. Mọi tệp trong kho chỉ đến từ nguồn chính thức, qua ứng dụng Cập nhật.
- Bỏ phần x86/ARM64 khỏi gói (mục 5 ở trên).
- Cấu hình in (khổ giấy, in hai mặt), chia sẻ máy in.
- Máy scan chỉ có driver TWAIN: dùng gói phần mềm của hãng như phần mềm thường, đã làm được từ trước.

**Không được xảy ra**
- Cài driver cho sai thiết bị. Chỉ cài khi mã của thiết bị khớp mã ghi trong `.inf`, đúng phần cho x64.
- Đụng vào thiết bị đang chạy bình thường (Windows báo không lỗi).
- Cài driver chưa qua Microsoft kiểm định. Chỉ nhận `.cat` có chữ ký hợp lệ của Microsoft cho driver phần cứng: WHQL hoặc attestation, người ký "Microsoft Windows Hardware Compatibility Publisher", EKU `1.3.6.1.4.1.311.10.3.5` (người dùng chọn cách a, 2026-12-09). Driver chỉ do hãng tự ký sẽ làm Windows bật hộp hỏi và làm hỏng cách cài ngầm. Thêm chứng chỉ của hãng vào danh sách tin cậy của máy trạm (cách b) thì mở rộng phạm vi tin cậy, nên để sau và chỉ làm khi danh sách thiết bị thiếu driver cho thấy cần.
- Đặt máy in mặc định khi cài thất bại, hoặc đặt nhầm sang máy in khác.
- Chạy một tệp `.exe` của hãng từ luồng driver. Bộ cài `.exe` đầy đủ chỉ là phương án dự phòng dưới dạng gói phần mềm thường.

## 3. Ràng buộc

- Chạy trên mọi phiên bản Windows 10 (1607 trở lên) và 11, 64-bit (`docs/compatibility.md`). `pnputil /add-driver … /install` có từ Windows 10 1607.
- Ứng dụng đã chạy với quyền quản trị (requireAdministrator), đủ quyền cài driver.
- Mọi gói đi qua kho hiện có: mã hóa từng gói, danh mục có chữ ký, máy chủ, tải tiếp khi rớt mạng, nhật ký. Người dùng đã chọn cách A.
- Mọi chữ trên giao diện bằng tiếng Việt. Màn hình mới phải có mẫu được duyệt trước khi viết XAML, và ảnh được duyệt trước khi build. Danh sách có STT và ô chọn tất cả. Hộp thoại làm mờ cửa sổ phía sau.
- Máy ở đơn vị không có internet, nên không dùng Windows Update trên máy trạm.

## 4. Các cách đã cân nhắc

| | Cách | Kết quả |
|---|---|---|
| A | Driver là một loại gói mới trong kho hiện có (nén, mã hóa; danh sách mã lưu trong danh mục đã ký) | **Người dùng chọn (2026-12-09).** Dùng lại toàn bộ cơ chế bảo vệ, máy chủ, nhập gói và ứng dụng Cập nhật. |
| B | Thư mục driver riêng trên máy chủ, không mã hóa | Bỏ: nằm ngoài cơ chế ký, có thể bị tráo driver mà không ai biết. |
| C | Dùng Windows Update | Bỏ: máy trạm không có internet. |

Về cách cài: chọn B, tức người dùng mở SecureInstaller rồi bấm "Cài ngay". Không chọn A (tiến trình nền tự cài) vì cách đó phải thêm một thành phần chạy thường trực trên khoảng 5.000 máy.

## 5. Thiết kế

### 5.1. Nhận diện thiết bị (máy trạm)

- Lần quét máy hiện có đã đọc `Win32_PnPEntity` (`HardwareScanner`). Mở rộng để đọc thêm `HardwareID`, `CompatibleID` và `ConfigManagerErrorCode` của các thiết bị USB đang cắm.
- **Thiết bị cần driver** khi có cả hai điều kiện:
  - Windows báo không có driver (`ConfigManagerErrorCode = 28`).
  - Thiết bị là máy in hoặc máy scan. Nhận ra qua lớp USB trong compatible ID (`USB\Class_07` là máy in, `USB\Class_06` là máy scan), qua mã `USBPRINT\…`, hoặc qua lớp PnP `Printer`/`Image` nếu Windows đã biết.
- Máy in đa năng (vừa in vừa scan) hiện thành nhiều phần (`MI_00`, `MI_01`…). Mỗi phần thiếu driver được xét riêng; một gói driver có thể phủ cả hai phần. Phần scan thường báo lớp USB của hãng (`USB\Class_FF`) chứ không báo là máy scan. Phần như vậy thiếu driver mà có cùng VID/PID với một phần máy in hoặc máy scan thì được tính là phần của chiếc máy đó. *(Quyết định của em.)*
- Tên hiển thị:
  - Máy in: lấy `MFG`/`MDL` trong mã 1284 hoặc tên Windows đặt.
  - Không có tên: "Máy in (chưa rõ tên)" hoặc "Máy scan (chưa rõ tên)", kèm VID/PID.
- Thiết bị Windows đã tự cài được (mã lỗi 0) thì không hiện và không báo về máy chủ.

### 5.2. Gói driver trong kho

- Driver nằm ở **một danh sách riêng** trong danh mục (ví dụ `Catalog.Drivers`), không thêm giá trị mới vào `InstallerType`. Lý do: danh mục ghi enum dưới dạng chữ, nên client cũ gặp loại lạ sẽ không mở được cả kho, mà bản thư mục không tự cập nhật trước khi đăng nhập. Client cũ bỏ qua trường mới mà nó không biết. *(Quyết định của em.)* Mỗi gói driver là zip của thư mục driver (một hoặc nhiều `.inf`), mã hóa như mọi gói khác, có khóa riêng như gói phần mềm.
- Khi thêm driver vào kho, chương trình đọc từng `.inf` và lưu vào danh mục:
  - danh sách mã phần cứng lấy từ phần `[Models]` cho `NTamd64` (bỏ phần chỉ dành cho x86/ARM64);
  - lớp thiết bị (`Class = Printer`/`Image`);
  - `DriverVer`;
  - tên các đời máy;
  - hãng ký file `.cat`;
  - mã SHA-256 của `.cat`.

  Máy trạm ghép mã mà không phải giải mã gói.
- **Từ chối** khi:
  - không có phần x64;
  - `.cat` không có chữ ký hợp lệ;
  - `.inf` trỏ tới file không có trong thư mục;
  - gói không có `.inf` nào thuộc lớp máy in hoặc máy scan. Các `.inf` phụ đi cùng gói (lớp `Dot4`, `Dot4Print`, `USB`, `Ports`… của máy in đa năng) được nhận, vì thiếu chúng thì máy không chạy. Chúng cũng chỉ được cài khi khớp mã của chính thiết bị. *(Quyết định của em.)*
  - `.cat` không phải chữ ký Microsoft cho driver (xem mục 2).
- **Dùng chung:** nếu mã SHA-256 của `.cat` đã có trong kho thì không thêm gói mới, chỉ báo "đã có trong kho".
- **Chọn driver khi có nhiều gói khớp**, theo cách Windows xếp hạng:
  1. khớp đúng mã phần cứng;
  2. khớp compatible ID (thường là driver chung của hãng);
  3. cùng hạng thì lấy `DriverVer` mới hơn.

  Driver đã vào kho là dùng được ngay, không có công tắc "Hiện" (người dùng, 2026-12-09). Driver có vấn đề thì quản trị bấm "Xóa" để bỏ khỏi kho. Máy đã cài thì vẫn giữ driver, chỉ không đề nghị cài cho máy khác nữa.
- **Phần mềm scan đi kèm:** gói driver máy scan có thể gắn một gói phần mềm có sẵn trong kho. Cài driver xong, phần mềm đó được thêm vào hàng chờ cài.
- **Quản trị › mục mới "Driver"** liệt kê các gói driver: STT, chọn tất cả, tên đời máy, loại, hãng (Provider), phiên bản, số mã phần cứng, nút Xóa. Có nút "Thêm driver…" nhận thư mục, `.zip`, `.cab` hoặc `.inf`. Bố cục chi tiết cần vẽ mẫu để người dùng duyệt.

### 5.3. Cài trên máy trạm

- Màn hình chính có thêm một nhóm "Máy in, máy scan", chỉ hiện khi có thiết bị cần driver:
  - Có driver phù hợp trong kho: "<tên> chưa có driver — Cài ngay".
  - Chưa có: "<tên> chưa có driver — đã báo quản trị".
- "Cài ngay" đi qua hàng chờ cài hiện có, theo các bước:
  1. Giải mã gói vào workspace.
  2. Chạy `pnputil /add-driver <inf> /install` cho từng `.inf` của gói.
  3. Chờ thiết bị hết mã lỗi 28.
  4. Ghi nhật ký `driver-install`.
  5. Xóa workspace (đã có).

  Nếu thiết bị vẫn chưa nhận driver thì báo thất bại, kèm hướng dẫn trong hộp "Cách khắc phục".
- **Máy in mặc định:** sau khi cài thành công, tìm hàng in mới gắn với cổng USB của thiết bị và đặt làm mặc định cho **người dùng Windows đang đăng nhập**. Cần tắt "Để Windows quản lý máy in mặc định" của người đó, nếu không Windows sẽ đổi lại. Không tìm thấy hàng in thì không đặt mặc định và ghi chú vào nhật ký.
- **Máy scan:** cài driver; nếu gói có phần mềm scan đi kèm thì thêm vào hàng chờ.
- Không cần gỡ driver trong đợt này.

### 5.4. Báo thiết bị thiếu driver về máy chủ

- Mỗi lần quét, mỗi thiết bị cần driver mà kho chưa có gói khớp được ghi một mục nhật ký `driver-missing`. Nội dung gồm mã phần cứng, compatible ID, `MFG`/`MDL`, loại, tên máy, đơn vị và người dùng. Không ghi trùng thiết bị trên cùng một máy trong cùng một ngày.
- Mỗi máy in, máy scan USB **đang chạy tốt** mà driver của nó (khác driver có sẵn của Windows) chưa có trong kho được ghi một mục `driver-seen`. Nội dung chỉ là thông tin: mã phần cứng, tên đời máy, hãng (Provider), phiên bản driver (`DriverVer`), tên file `.inf`, người ký. Không gửi tệp nào. Thông tin này giúp ứng dụng Cập nhật tìm đúng phiên bản đã chạy được ở đơn vị.
- Đi qua đường nhật ký sẵn có, nên chạy được cả bản thư mục lẫn bản máy chủ, kể cả hàng đợi nhật ký khi mất kết nối.
- **Quản trị › "Thiết bị chưa có driver":**
  - mỗi dòng có một nhãn:
    - **"Chưa có driver"**: máy đang không dùng được, xếp lên đầu;
    - **"Kho chưa có driver"**: máy đang chạy tốt, nên lấy driver về kho để dành cho máy khác; kèm phiên bản driver đang chạy;
  - gộp theo VID/PID (hoặc mã 1284 với máy in);
  - cột: STT, chọn tất cả, thiết bị, loại, mã phần cứng, số máy, các đơn vị, lần thấy gần nhất;
  - một dòng tự ẩn khi kho đã có gói khớp, hoặc khi không còn máy nào báo trong 90 ngày.
- Nút "Xuất danh sách cho máy Cập nhật…" ghi tệp `thieu-driver-yyyyMMdd-HHmm.json` gồm mã phần cứng, compatible ID, tên, số máy, và phiên bản driver đang chạy (nếu có) của các dòng được chọn. Quản trị chép tệp này sang máy có internet, giống cách chép tệp cập nhật phần mềm (người dùng, 2026-12-10).

### 5.5. Tải driver trên máy có internet

- Ứng dụng Cập nhật có thêm "Mở danh sách thiếu driver…". Mở tệp xong, chương trình **tự tìm và tải hết**, quản trị không phải chọn từng dòng. Với mỗi thiết bị:
  - tra Microsoft Update Catalog theo mã phần cứng, thử mã cụ thể nhất trước, rồi compatible ID;
  - lọc bản cho Windows 10/11 x64;
  - ưu tiên đúng phiên bản đang chạy tốt (nếu danh sách có), nếu không thì lấy bản mới nhất;
  - tải gói `.cab`.
- Kiểm tra sau khi tải:
  - chữ ký của `.cab`;
  - chữ ký của `.cat` bên trong;
  - phần `[Models]` có đúng mã cần tìm.

  Đạt cả ba điều kiện thì nhận luôn, không phải xác nhận từng dòng, vì quy tắc chỉ nhận chữ ký Microsoft cho driver (mục 2) đã thay cho việc xác nhận hãng. Mỗi dòng hiện kết quả: đã tải, không tìm thấy, hoặc lỗi kèm lý do.
- Microsoft Update Catalog không có giao diện lập trình chính thức, phải đọc trang web, nên có thể hỏng khi Microsoft đổi trang. Khi không tìm được, hoặc trang bị lỗi, dòng đó báo rõ lý do. Quản trị dùng "Thêm driver…" với tệp tải tay từ trang hãng (`.cab`, `.zip` hoặc thư mục có `.inf`; không nhận `.exe`).
- Driver được xuất vào cùng tệp zip cập nhật (mục có `Kind = "Driver"`). Quản trị chép zip về máy quản trị và bấm "Nhập gói cập nhật…", **như cập nhật phần mềm**. Bước nhập kiểm tra lại đúng các điều kiện ở 5.2.
- Toàn bộ vòng đi: máy trạm báo → Quản trị › "Xuất danh sách cho máy Cập nhật…" → chép sang máy có internet → Cập nhật tự tìm và tải → "Xuất ra thư mục…" → chép về → "Nhập gói cập nhật…" → máy trạm thấy "Cài ngay".
- Gói driver mới nhập **được dùng ngay**, không ẩn như phần mềm mới (người dùng, 2026-12-09). Người dùng vẫn phải tự bấm "Cài ngay": không cài khi chưa có thao tác của người dùng.

## 6. Phần để người lập kế hoạch quyết

- Đọc mã thiết bị bằng WMI hay SetupAPI. Cách đặt máy in mặc định cho người dùng đang đăng nhập khi tiến trình chạy với quyền quản trị (cùng tài khoản, hoặc khác tài khoản nếu UAC nhập mật khẩu quản trị khác).
- Cách đọc `.inf`: các phần `[Models]` có hậu tố, chuỗi `%…%`, `Include`/`Needs`.
- Cách tra và tải từ Microsoft Update Catalog.
- Cách lưu và gộp các mục `driver-missing` trên máy chủ: đọc nhật ký theo `action`, hoặc thêm bảng tổng hợp.
- Cách đưa `Catalog.Drivers` vào phần đầu danh mục có chữ ký của bản máy chủ (mã băm từng mục), để client cũ vẫn kiểm tra được danh mục.
- Bố cục các màn hình mới: mục "Driver", "Thiết bị chưa có driver", nhóm "Máy in, máy scan" trên màn hình chính, và phần driver trong ứng dụng Cập nhật. Tất cả cần vẽ mẫu để người dùng duyệt trước.
- Tách thành mấy đợt kế hoạch.
