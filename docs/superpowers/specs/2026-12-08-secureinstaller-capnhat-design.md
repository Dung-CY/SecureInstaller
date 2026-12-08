# SecureInstaller Cập nhật — thiết kế

Ngày: 2026-12-08. Trạng thái: người dùng duyệt mô hình năm nguồn 2026-12-08; chờ duyệt bản đầy đủ. Nhánh: `feat/server-2a`. Đây là mục C1 trong phần "làm sau" của thiết kế máy chủ (`2026-11-29-secureinstaller-server-design.md`). Phần driver máy in/máy scan (C2) có thiết kế riêng, làm sau.

## 1. Mục đích

Người dùng thường xuyên phải cập nhật các phần mềm như Google Chrome trên hàng nghìn máy trong mạng nội bộ không có Internet. Hiện nay, với mỗi bản mới, admin phải tự tìm, tự tải, rồi tạo bản mới của gói bằng tay trong Quản trị. Người dùng muốn:

- trên một máy có Internet, một ứng dụng riêng tự tìm và tải bản mới của các phần mềm đang theo dõi, rồi xuất ra **một tệp nén trong thư mục người dùng chọn**;
- mang tệp đó vào mạng nội bộ bằng USB, và trên máy quản trị **nhập một lần là xong**, không phải cài thử hay chọn gì;
- tự thêm phần mềm mới vào danh sách theo dõi **bằng cách gõ tên**;
- việc cập nhật trên máy trạm là **nâng cấp tại chỗ** bằng bộ cài của hãng. Chỉ khi bất đắc dĩ mới gỡ bản cũ rồi cài lại.

## 2. Mục tiêu, không làm, không được xảy ra

**Năm nguồn cập nhật (người dùng duyệt 2026-12-08).** Thiết kế phải bao quát mọi phần mềm, không có ngoại lệ riêng cho phần mềm nào. Mỗi gói trong kho có một ô **"Nguồn cập nhật"** thuộc một trong năm loại:

| # | Nguồn | Cách làm | Ví dụ |
|---|---|---|---|
| 1 | Danh mục winget | Gõ tên để tìm; ứng dụng Cập nhật tự kiểm tra và tải | Chrome, Firefox, Foxit, 7-Zip, Zoom |
| 2 | Link tải của hãng | Dán link một lần, ứng dụng tự xem có bản mới. Link trả về tệp nén thì lần đầu chỉ tệp cài nằm ở đâu trong đó, các lần sau tự lấy ra | Zalo, UniKey |
| 3 | Tải tay | Người dùng tự lấy tệp cài, kéo vào ứng dụng Cập nhật hoặc nhập thẳng ở máy quản trị; chương trình vẫn tự đọc phiên bản, kiểm chữ ký, ghép gói, tạo bản mới | phần mềm phải đăng nhập mới tải, có bản quyền, gói cài độc lập tạo từ KSC, phần mềm nội bộ |
| 4 | Do hệ thống khác cập nhật | SecureInstaller chỉ cài lần đầu; máy trạm không báo "Cần cập nhật", không cập nhật, không bao giờ hạ cấp bản hệ thống kia đã nâng | Kaspersky (KSC), Office tự cập nhật |
| 5 | Không cập nhật | Giữ một bản cố định; máy trạm không báo "Cần cập nhật" | phần mềm chuyên ngành bắt buộc một bản |

Gói đã có và gói chưa đặt nguồn đọc là loại 3 (Tải tay), tức đúng như hành vi hiện nay.

**Mục tiêu**
- Ứng dụng Cập nhật trên máy Internet:
  - danh sách theo dõi do người dùng tự thêm (gõ tên để tìm, hoặc dán link của hãng);
  - nút kiểm tra bản mới;
  - tải về và kiểm tra (SHA-256 và chữ ký số của hãng);
  - xuất ra một tệp `.zip`.
- Trên máy quản trị, nút **"Nhập gói cập nhật…"** ở Quản trị › Phần mềm. Chọn tệp zip của ứng dụng Cập nhật, **hoặc một hay nhiều tệp cài `.exe`/`.msi`** (nguồn 3), là chương trình tự làm hết:
  - kiểm tra lại từng tệp;
  - ghép mỗi tệp với gói của nó;
  - tạo bản mới thừa hưởng mọi thiết lập của bản trước;
  - tự đặt quy tắc nâng cấp;
  - ký và lưu (lên máy chủ, hoặc vào kho thư mục).
- Máy trạm đã có sẵn trạng thái "Cần cập nhật" và nút "Cập nhật tất cả". Thêm vào đó:
  - quy tắc "gỡ trước" khi bản đang cài quá cũ;
  - kiểm tra sau khi cài xem máy còn đúng một bản không.

**Không làm (đợt này)**
- Tự đăng nhập vào cổng của hãng để tải: các phần mềm này đi nguồn 3 (Tải tay).
- Ứng dụng chỉ có trên Microsoft Store (`msix`/`appx`), và bộ cài chỉ cho từng người dùng (`Scope: user`): báo "không hỗ trợ" ngay khi thêm vào theo dõi.
- Tự đẩy cập nhật xuống máy trạm khi chưa mở chương trình. Việc này thuộc tác nhân chạy nền (mục B), người dùng chưa chọn cách làm.
- Danh mục Chocolatey.
- Ký kho trên máy Internet.
- Ứng dụng Cập nhật nói chuyện trực tiếp với máy chủ nội bộ.
- Driver máy in/máy scan (C2).

**Không được xảy ra**
- Một bộ cài không mang chữ ký của đúng hãng đã ghi khi thêm vào theo dõi lọt vào kho. Ngoại lệ có ghi rõ: phần mềm **không có chữ ký số** (nhiều phần mềm Việt Nam). Người dùng xác nhận "không có chữ ký" khi thêm vào theo dõi; mỗi bản mới khi nhập được đánh dấu **"chưa xác minh được hãng"** trong báo cáo. Một tệp không chữ ký cho phần mềm đã ghi là có chữ ký thì luôn bị từ chối.
- SecureInstaller hạ cấp một phần mềm nguồn 4.
- Máy Internet giữ bất kỳ khóa, mật khẩu hay dữ liệu nào của kho.
- Mỗi lần cập nhật admin phải điền form.
- Chương trình chạy thử bộ cài đã tải. Quy tắc của dự án: chỉ đọc nội dung tệp, không bao giờ thực thi.
- Tự động gỡ một phần mềm (ví dụ phần mềm diệt virus) chỉ vì nâng cấp tại chỗ để sót bản cũ.

## 3. Ràng buộc
- Windows 10/11 mọi phiên bản, build tự chứa `win-x64`. Không có winget trên LTSC, nên không gọi winget.
- Toàn bộ chữ trên giao diện bằng tiếng Việt, giao diện Soft UI như SecureInstaller. Có mockup được duyệt trước khi viết XAML, và ảnh màn hình thật được duyệt trước khi đóng gói.
- Mọi danh sách có cột STT và ô chọn tất cả. Mọi hộp thoại làm tối cửa sổ phía sau.
- Khóa ký kho chỉ ở máy quản trị (`IAdminBackend`). Việc nhập đi qua `IAdminBackend`, nên dùng được cả ở chế độ máy chủ lẫn kho thư mục mà không phải viết riêng.
- Máy Internet có thể đi qua proxy: dùng proxy hệ thống, tức mặc định của `HttpClient`.
- Bộ cài có thể lớn (vài trăm MB). Tải và nén phải xử lý theo dòng, có thể tiếp tục khi đứt (giống `ResumableDownload`). Không nén lại bộ cài: lưu nguyên trong zip.

## 4. Các cách đã cân nhắc

| Cách | Ưu | Nhược |
|---|---|---|
| **A. Danh mục winget của Microsoft, kèm link hãng khi không có** *(người dùng chọn 2026-12-08)* | Khoảng 16.800 phần mềm. Mỗi bản có link tải chính hãng, SHA-256, loại bộ cài, mã sản phẩm và mã nâng cấp. Không cần winget. | Phần mềm chỉ có link hãng thì phụ thuộc link đó. |
| B. Chỉ dùng link của hãng | Đơn giản | Không tìm được theo tên. |
| C. Chocolatey | Nhiều gói | Gói do cộng đồng đóng lại, kèm script riêng, kém tin cậy. |

**Định dạng winget đã thử thật trên máy này (2026-12-08):**

1. Tải `https://cdn.winget.microsoft.com/cache/source2.msix` (khoảng 4 MB, là một tệp ZIP). Bên trong có `Public/index.db` (SQLite).
2. Bảng `packages(rowid, id, name, moniker, latest_version, arp_min_version, arp_max_version, hash)`. Kèm các bảng phụ `norm_names2`, `norm_publishers2`, `productcodes2`, `upgradecodes2`, `tags2(_map)`, `commands2(_map)`, liên kết qua `package` = `packages.rowid`.
3. Danh sách phiên bản của một phần mềm ở `https://cdn.winget.microsoft.com/cache/packages/<id>/<8 ký tự hex đầu của packages.hash>/versionData.mszyml`.
   - Tệp được nén MSZIP, giải bằng Windows Compression API (`cabinet.dll`: `CreateDecompressor(COMPRESS_ALGORITHM_MSZIP = 2)` / `Decompress`).
   - Nội dung là YAML: `vD: [{v, rP, s256H}]`.
4. Tệp mô tả của một bản ở `https://cdn.winget.microsoft.com/cache/<rP>`. Đây là YAML thường (gộp mọi phần), SHA-256 của nó phải bằng `s256H`. Các trường dùng:
   - `Installers[].{Architecture, InstallerUrl, InstallerSha256, ProductCode, InstallerType, Scope}`;
   - `InstallerType` ở gốc;
   - `AppsAndFeaturesEntries[].UpgradeCode`;
   - `Publisher` / `Author`.

   Ví dụ: Chrome 158 có `InstallerType: wix` và link `googlechromestandaloneenterprise64.msi`.

5. Phần mềm không có trên winget (ví dụ Zalo, UniKey) thì đi đường link hãng.

## 5. Thiết kế

### 5.1. Ứng dụng Cập nhật (máy Internet)
- Dự án mới `src/Installer.Updater`, tên tệp `SecureInstaller.CapNhat.exe`, chạy không cần cài.
  - Dùng lại `Installer.Core`: `InstallerKindDetector`, `InstallerInfoReader`, kiểm chữ ký, tải tiếp tục, `Strings`.
  - Dùng lại theme Soft UI. Theme nằm trong `Installer.App`, nên phải tách ra thư viện dùng chung hoặc liên kết tệp. Cách nào là việc của người lập kế hoạch.
- Dữ liệu cạnh exe, dạng JSON thường (không có gì bí mật): `theo-doi.json` (danh sách theo dõi, bản đã tải gần nhất), thư mục `tai-ve\` (bộ cài đã tải, dùng lại giữa các lần).
- **Thêm phần mềm:**
  - Gõ tên để tìm trong `index.db`: theo tên, id, moniker, tên chuẩn hóa, hãng. Kết quả hiện tên, hãng, bản mới nhất.
  - Hoặc dán link tải của hãng: chương trình tải về, đọc tên và phiên bản trong tệp (`InstallerInfoReader`). Link trả về tệp nén: hiện danh sách tệp bên trong để người dùng chỉ tệp cài một lần (lưu đường dẫn trong tệp nén vào mục theo dõi); chương trình chỉ đọc, không giải nén ra đĩa ngoài thư mục làm việc của nó, và kiểm chống zip-slip.
  - Hoặc **"Thêm tệp…"** (nguồn 3): chọn hay kéo thả tệp cài đã có; chương trình đọc tên, phiên bản, chữ ký và đưa vào lần xuất kế tiếp. Lần đầu của một phần mềm thì nó cũng thành một mục theo dõi (không tự kiểm tra bản mới).
  - Khi thêm, chương trình tải bản hiện tại, đọc **chữ ký số** và hiện "Hãng ký: Google LLC" để người dùng xác nhận. Tên chủ thể chứng chỉ của người ký được ghi vào mục theo dõi; từ đó mọi bản sau phải cùng người ký.
- **Chọn bộ cài** trong tệp mô tả winget:
  - ưu tiên `x64`, rồi `x86`, rồi `neutral`;
  - ưu tiên `Scope: machine` hoặc không ghi scope;
  - ưu tiên loại `msi`/`wix`, sau đó `inno`, `nullsoft`, `burn`, `exe`;
  - `zip`/`portable` (chương trình giải nén chạy luôn) dùng kiểu gói zip mà SecureInstaller đã hỗ trợ (giải vào thư mục đích);
  - bỏ `msix`, `appx`, `pwa` và bộ cài chỉ cho người dùng riêng (`user`).

  Không có bộ cài phù hợp thì báo rõ.
- **Kiểm tra bản mới:**
  - Với winget: tải lại `source2.msix` (dùng ETag hoặc Last-Modified để khỏi tải khi chưa đổi), so `latest_version` với bản đã tải.
  - Với link hãng: hỏi máy chủ của hãng (HEAD: ETag, Last-Modified, Content-Length). Có thay đổi, hoặc máy chủ không trả các thông tin đó, thì tải về rồi so phiên bản đọc từ tệp.
- **Tải về và kiểm tra:**
  - SHA-256 phải đúng giá trị trong winget. Với link hãng, chương trình tự tính và ghi lại.
  - *(Lựa chọn của người thiết kế)* Nhiều link winget không gắn với phiên bản (Chrome luôn trả bản mới nhất), nên SHA có thể lệch khi hãng ra bản trước winget. Khi lệch, tệp vẫn được nhận nếu chữ ký đúng người ký đã ghi và phiên bản đọc trong tệp không thấp hơn bản winget. Khi đó tệp được ghi như một mục link hãng: SHA tự tính, phiên bản lấy từ tệp. Bảo vệ chính là chữ ký của hãng, không phải SHA của winget.
  - Chữ ký Authenticode phải hợp lệ (`WinVerifyTrust`, không cần mạng thu hồi), và chủ thể người ký phải bằng giá trị đã ghi.
  - Sai thì không đưa tệp vào gói xuất và báo lý do.
- **Xuất:** người dùng chọn thư mục. Chương trình ghi `CapNhat-yyyyMMdd-HHmm.zip` (không nén lại) gồm:
  - `capnhat.json`: định dạng 1, thời điểm tạo, và các mục `{khóa theo dõi, nguồn (winget:<id> hoặc url:<link>), tên, hãng, phiên bản, tên tệp, sha256, người ký, loại bộ cài, ProductCode?, UpgradeCode?}`;
  - thư mục `files\`.

  Mặc định chỉ xuất các bản mới chưa từng xuất. Người dùng có thể tích để xuất lại.

### 5.2. Nhập trên máy quản trị
- Quản trị › Phần mềm có thêm nút **"Nhập gói cập nhật…"**. Hộp chọn tệp làm tối cửa sổ phía sau.
- Với từng mục trong `capnhat.json`:
  1. Kiểm tra SHA-256 của tệp, chữ ký hợp lệ, và người ký bằng giá trị trong mục. Nếu gói đã có người ký được ghi thì phải bằng cả giá trị đó.
  2. **Ghép với gói:** gói có `UpdateSource` bằng nguồn của mục.
     - Lần đầu, khi chưa có gói nào mang nguồn đó, chương trình đề xuất gói khớp theo ProductCode, UpgradeCode hoặc tên. Một hộp hỏi duy nhất liệt kê mọi mục chưa ghép để admin chọn gói, hoặc "Tạo gói mới".
     - Lựa chọn được lưu vào `UpdateSource` của gói, nên các lần sau không hỏi nữa.
     - *(Lựa chọn của người thiết kế)* Lần nhập đầu của một gói đã có, `Signer` được lấy từ mục trong zip. Người ký đã được người dùng xác nhận trên máy Internet và được kiểm lại ở đây. Giá trị lưu là CN và O trong chủ thể chứng chỉ. Kèm điều kiện chuỗi chứng chỉ hợp lệ tới gốc tin cậy của Windows: giả CN thì phải có chứng chỉ do CA cấp mang tên đó.
     - *(Lựa chọn của người thiết kế)* "Tạo gói mới": id lấy từ tên (chuẩn hóa như các gói hiện có), tên hiển thị lấy từ mục, quy tắc nhận biết theo tên hiển thị hoặc ProductCode như trình sửa gói vẫn đề xuất. **Gói mới luôn bắt đầu ở trạng thái ẩn** (bỏ tích Hiện). Báo cáo nhắc "M gói mới đang ẩn — bật Hiện sau khi cài thử". Như vậy không gói chưa thử nào hiện ra ở máy trạm.
  3. Bản đã có trong kho (cùng id, cùng phiên bản) thì bỏ qua và ghi vào báo cáo. *(Lựa chọn của người thiết kế)* Bản **thấp hơn** bản mới nhất trong kho cũng bị bỏ qua, ghi là "cũ hơn bản đang có", để không lùi bản.
  4. **Phiên bản ghi vào gói** *(lựa chọn của người thiết kế)*: là giá trị mà mục Uninstall sẽ hiện, vì máy trạm so với giá trị này để biết "Cần cập nhật". Thứ tự lấy: `AppsAndFeaturesEntries.DisplayVersion` của winget nếu có; với MSI là `ProductVersion` trong tệp; nếu không thì phiên bản winget; cuối cùng là phiên bản sản phẩm trong tệp exe. Bước kiểm tra sau khi cài (5.3) ghi vào nhật ký nếu DisplayVersion thật khác giá trị này.
  5. **Tạo bản mới:** thừa hưởng mọi thiết lập của bản mới nhất cùng id: tham số cài ngầm, quy tắc nhận biết, script, dữ liệu kèm, thứ tự cài, Hiện, Cán bộ đơn vị, Khách. Chỉ thay tệp cài, phiên bản và các mã đọc được từ tệp. Gói mới dùng thiết lập do `InstallerKindDetector` đề xuất.
  6. Đặt **quy tắc nâng cấp** (mục 5.3).
- Kết thúc hiện một dòng: "Đã cập nhật N phần mềm[, thêm M phần mềm mới][, bỏ qua K: lý do…]".
- **Lựa chọn của người thiết kế:** giữ lại đúng một bản trước để có đường lùi, xóa các bản cũ hơn nữa của gói đó. Người dùng có thể đổi. Bản nào đang được một bộ phần mềm ghim (`BundleItem.Version`) thì không xóa, và báo cáo ghi rõ.

### 5.3. Quy tắc nâng cấp và kiểm tra sau khi cài
- `PackageEntry` có thêm:
  - `UpdateSource` (string?): `winget:<id>`, `url:<link>[#đường dẫn trong tệp nén]`, `manual`, `external`, `pinned`. Không có giá trị là `manual`;
  - `Signer` (string?);
  - `UpgradeCode` (string?);
  - `UninstallBelow` (string?): máy đang có bản thấp hơn giá trị này thì gỡ bản cũ rồi mới cài. Để trống là nâng cấp tại chỗ (như hiện nay).
  - *(Lựa chọn của người thiết kế)* **Bản cũ cần gỡ** được tìm qua các bản trước của cùng gói trong kho: mục Uninstall HKLM hiện được (bỏ `SystemComponent=1`), khớp quy tắc tên hoặc ProductCode hoặc UpgradeCode của bất kỳ bản trước nào, có DisplayVersion thấp hơn `UninstallBelow`. Mỗi mục như vậy được gỡ bằng BCU theo khóa Uninstall của chính nó (cách `BcuList` đang làm). Gỡ hỏng thì không cài bản mới, báo lỗi như một lần cài hỏng. Tìm như vậy để gỡ được cả khi hãng đổi tên sản phẩm và tên bản mới không còn khớp bản cũ.
- **Tự đặt khi nhập:**
  - Cả bản mới lẫn bản trước đều là MSI có UpgradeCode, và hai mã khác nhau (hãng đổi dòng sản phẩm): đặt `UninstallBelow` = phiên bản bản mới.
  - Còn lại: nâng cấp tại chỗ.
  - Admin vẫn sửa được ô này trong trình sửa gói, khi thấy nhật ký báo.
- **Nguồn 4 và 5 trên máy trạm:** gói không bao giờ hiện "Cần cập nhật", không có trong "Cập nhật tất cả". Máy đang có bản cao hơn bản trong kho thì coi là "Đã cài", không bao giờ cài bản trong kho đè lên. Admin đặt nguồn này trong trình sửa gói (một ô chọn); nhập một tệp cho gói nguồn 4/5 bị bỏ qua và ghi trong báo cáo.
- **Kiểm tra sau khi cập nhật trên máy trạm:** cài xong, đọc lại các mục Uninstall HKLM khớp quy tắc tên của gói. Nếu còn bản khác bản vừa cài, ghi vào nhật ký "Còn sót bản cũ X — cần quy tắc gỡ trước cho bản này". Không tự gỡ.

## 6. Phần để người lập kế hoạch quyết
- Mã mới phải viết: kiểm chữ ký Authenticode (Core chưa có), đọc UpgradeCode của MSI (`InstallerInfoReader` chưa đọc bảng Upgrade).
- Cách tách theme dùng chung.
- Thư viện đọc YAML. Gợi ý: YamlDotNet (MIT) hoặc bộ đọc nhỏ cho đúng các trường cần.
- SQLite qua `Microsoft.Data.Sqlite`, máy chủ đã dùng.
- Cách đọc ETag và tiếp tục tải; bố cục `theo-doi.json`.
- Vị trí và cách hiện "Còn sót bản cũ" trong nhật ký.
- Chuỗi giao diện cụ thể (có danh sách để người dùng duyệt) và mockup các màn hình: màn hình chính, hộp thêm phần mềm, hộp ghép gói lần đầu, báo cáo nhập.
