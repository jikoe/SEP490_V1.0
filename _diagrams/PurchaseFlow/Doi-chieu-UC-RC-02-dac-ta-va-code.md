# Đối chiếu UC-RC-02 Checkout and Place Retail Order: đặc tả và code

**Nguồn so sánh**
- Đặc tả:
  - Report 3 trên Drive, bản sửa lần cuối 28/11/2026 02:41.
  - Các mục đã đọc: §6.2 UC-RC-02, §6.1.1 Retail Checkout Screen, GBR-13 đến GBR-17, DBR-23/32/33/34/41/42, BR-RP-01 đến BR-RP-04, BR-PV-01/05, BR-FEE-05/09, MSG88/116–119/123, MSG-CO-01 đến MSG-CO-05.
  - Nội dung UC-RC-02 không thay đổi so với bản 27/11.
- Code: nhánh `main`, commit `d235490`.
  - Server:
    - `Api/Controllers/CheckoutController.cs`
    - `Application/Services/Checkout/CheckoutService.cs`
    - `Application/Validators/Checkout/CheckoutValidator.cs`
    - `appsettings.Checkout.json`
  - Client: `Client/RetailCustomer/checkout.html`
  - Phần checkout không đổi từ commit `bd01587`.
- Kết quả Report 5.3: ba case ST-PUR-021, ST-PUR-035 và ST-PUR-049 đang Failed.

## 1. Tóm tắt

| Nhóm | Số mục |
|---|---|
| Bước và luồng thay thế khớp với code | 13 bước chính, 12/14 luồng thay thế |
| Code lệch đặc tả, cần sửa code | 4 |
| Đặc tả sai, mâu thuẫn hoặc thiếu, cần sửa Report 3 | 5 |
| Code làm thêm ngoài đặc tả (nên bổ sung vào Report 3) | 4 |

Nguyên nhân của hai case Failed ST-PUR-021 và ST-PUR-049 là một lỗi ở client: hộp xác nhận không đóng được khi đặt hàng lỗi (mục 3.1). Case ST-PUR-035 thuộc màn giỏ hàng (UC-RC-01), không liên quan đến UC-RC-02.

## 2. Đối chiếu từng bước Normal Flow

| Bước | Đặc tả | Code | Kết quả |
|---|---|---|---|
| 1–2 | Mở checkout. Hiển thị các dòng đã chọn nhóm theo farm, địa chỉ đã lưu, phương thức giao hàng, phương thức thanh toán, điểm thưởng và voucher hợp lệ | `GET /api/checkout` → `GetContextAsync` (`CheckoutService.cs:30-51`) trả về các dòng kèm giá hiện tại, địa chỉ, điểm và voucher (có cờ "applicable"). Hai phương thức giao hàng và thanh toán được gán cứng ở client | Khớp |
| 3 | Nhập hoặc chọn địa chỉ, phương thức giao hàng, phương thức thanh toán, 1 voucher, điểm thưởng, ghi chú | Form ở `checkout.html`. Mỗi lần thay đổi, client gọi lại quote (debounce) | Khớp |
| 4 | Kiểm tra địa chỉ, sản phẩm, giá, voucher, điểm (GBR-13, DBR-23, BR-RP-01..04) | `CalculateAsync` (`:315-522`): validator → chuẩn hóa địa chỉ theo catalogue Goship → kiểm tra từng dòng (đã duyệt, đang bán, danh mục còn hoạt động, farm Active và KYC Approved, có ảnh chính, đủ tồn theo lô) → voucher → điểm | Khớp |
| 5–6 | Gửi Goship địa chỉ lấy hàng của từng farm, địa chỉ giao, khối lượng, giá trị khai báo và phương thức. Nhận phí từng kiện | `:425-456`: một lần gọi `GetRateAsync` cho mỗi farm, gồm địa chỉ lấy hàng, địa chỉ giao, các dòng hàng, tổng tiền hàng của farm và phương thức giao | Khớp |
| 7 | Hiển thị tóm tắt: phí giao từng farm, tổng phải trả, thời hạn hiệu lực | `QuoteAsync` (`:90-112`) lưu `RetailCheckoutQuote` (snapshot JSON, mã băm SHA-256, `ExpiresAt` = hiện tại + `QuoteMinutes` = 5 phút). Tổng = tiền hàng + phí giao − voucher − điểm (`:519`) | Khớp. Riêng tham chiếu GBR-17 trong đặc tả bị sai (mục 4.1) |
| 8–10 | Bấm Đặt hàng → hộp xác nhận (số tiền, người nhận) → xác nhận | Hộp `modal-checkout-confirm` ghi số tiền, người nhận, địa chỉ, phương thức thanh toán. Server bắt buộc `Confirmed = true` (`:130`) | Khớp |
| 11 | Hỏi Goship lại phí giao. So khớp sản phẩm, giá, phí, giảm giá | `CurrentDeliveryFeesAsync` (`:236-269`) gọi Goship ngoài transaction. Sau đó, trong transaction Serializable, server tính lại với phí vừa nhận và so `SameCommercialTerms` (`:688-704`) | Khớp |
| 12 | Tạo đơn PendingPayment, mỗi farm một seller order. Giữ tồn, giữ voucher, giữ điểm, xóa khỏi giỏ, ghi phí người bán (GBR-14/15, DBR-23/33/34/41/42, BR-FEE-05) | `BuildOrder` (`:532-585`) tạo snapshot địa chỉ và người nhận theo DBR-33, chia voucher và điểm theo tiền hàng từng farm theo DBR-34. `AddOrderLine` (`:597-629`) giữ lô và ghi `InventoryMovement` Reserve. `AddVoucherReservation` (`:637-650`). `fees.ApplyAsync` theo BR-FEE-05. `RewardPointEntry` Hold theo DBR-42. `RemoveCartItems`. Ghi `AuditLog` | Khớp |
| 13 | Mở màn thanh toán UC-RC-03 | Client chuyển sang `payment.html?orderCode=…&method=SePay` (`checkout.html:1250-1258`) | Khớp |
| Hậu điều kiện | Giữ tồn, voucher, điểm đến hạn giữ (GBR-16) | `ReservationExpiresAt` = hiện tại + `ReservationMinutes` = 15 phút. Allocation và voucher có cùng `ExpiresAt` | Khớp |

## 3. Đối chiếu luồng thay thế và chỗ code lệch đặc tả

| Luồng thay thế (đặc tả) | Code | Kết quả |
|---|---|---|
| B3: đổi thông tin thì tính lại bước 4–7 | Client gọi lại quote khi form đổi | Khớp |
| B4: địa chỉ không có trong catalogue → MSG-CO-01 | `ADDRESS_INVALID` (`:328-332`), nội dung đúng MSG-CO-01 | Khớp (mã lỗi khác tên, xem 3.4) |
| B6: Goship không phục vụ → MSG117 | `MSG117` (`:449-453`) | Khớp |
| B6: không lấy được phí → MSG-CO-02 | `SHIPPING_RATE_UNAVAILABLE` (`:444-448`) | Khớp |
| B4: hết hàng hoặc không bán được → MSG88, quay về giỏ hàng | Server trả `MSG88` (`:734-738`). **Client không đưa về giỏ hàng** | **Lệch, xem 3.2** |
| B4: voucher không hợp lệ → MSG116, bỏ voucher, tính lại | Cảnh báo MSG116, đặt `VoucherCode = null`, tiếp tục tính (`:472-484`) | Khớp |
| B4: điểm vượt mức → MSG-CO-03 kèm số điểm tối đa | `POINTS_INVALID` kèm `maxPoints` (`:504-515`), công thức đúng BR-RP-03 | Khớp |
| B8: quay về giỏ hàng | Nút "Giỏ hàng" / "← Quay lại giỏ hàng" | Khớp |
| B10: "Kiểm tra lại" đóng hộp xác nhận | `closeConfirmModal()` | Khớp |
| B11: tóm tắt hết hạn → MSG-CO-04, tính lại bước 4–7 | Server trả `QUOTE_EXPIRED` với nội dung MSG-CO-04 (`:165-168`, `:276-277`). Client gọi lại quote nhưng **hộp xác nhận vẫn mở** | **Lệch, xem 3.1 (ST-PUR-021)** |
| B11: giá, phí hoặc giảm giá đổi → MSG118 | `MSG118` (`:183-187`, `:264-268`) | Khớp, nhưng cũng bị lỗi hộp xác nhận không đóng |
| B11: sản phẩm không còn bán → MSG88, quay về giỏ hàng | `MSG88`. Client ở lại checkout và hộp xác nhận vẫn mở | **Lệch, xem 3.1 và 3.2 (ST-PUR-049)** |
| B11: yêu cầu đã xử lý → MSG119, hiện đơn đã có (DBR-32) | `ExistingOrderAsync` (`CheckoutRepository.cs:144-151`). Cùng key thì trả đơn cũ (200, `isDuplicate`). Key dùng cho quote khác thì 409 `IDEMPOTENCY_CONFLICT` | Khớp |
| B12: không lưu được đơn → MSG123, không giữ gì, cho thử lại | Không có xử lý riêng. Transaction rollback, `FeatureExceptionMiddleware` trả 409 (xung đột hoặc deadlock) hoặc 500. Client chỉ hiện câu kiểu MSG123 khi status ≥ 500 | **Lệch một phần, xem 3.3** |

### 3.1 Hộp xác nhận không đóng khi đặt hàng lỗi (nguyên nhân của ST-PUR-021 và ST-PUR-049)

- `closeConfirmModal()` thoát ngay nếu `state.busy` là true (`checkout.html:1201-1205`).
- `placeOrderAuthoritative()` đặt `state.busy = true` (`:1227`) và chỉ trả lại false trong khối `finally` (`:1291`).
- Lệnh `closeConfirmModal()` ở nhánh lỗi (`:1283`) chạy khi `busy` vẫn là true, nên không có tác dụng: hộp xác nhận vẫn mở, trong khi summary bên dưới đã được tính lại.
- Ở nhánh thành công (`:1244`) cũng bị chặn như vậy, nhưng trang chuyển sang `payment.html` ngay nên không ai thấy.

**Sửa:** đặt `state.busy = false` trước khi gọi `closeConfirmModal()`, hoặc đóng hộp xác nhận trong `finally` khi mã lỗi thuộc danh sách ở `:1282`.

### 3.2 MSG88 không đưa khách về giỏ hàng và nội dung không giống MSG88

- Đặc tả (B4 và B11) yêu cầu đưa khách về Shopping Cart. MSG88 trong Report 3 viết: "{ProductName} is unavailable for purchase … It has been deselected. Return to the Shopping Cart to continue."
- Code thì khác ở ba điểm:
  - Client xếp `MSG88` chung nhóm với MSG118 nên chỉ tính lại quote (`checkout.html:1282-1285`). Lần quote mới cũng trả MSG88, khách vẫn ở checkout.
  - Server trả câu "… không đủ hàng hợp lệ để giao. Hãy cập nhật giỏ hàng." (`CheckoutService.cs:736-737`). Câu này không nói sản phẩm đã bị bỏ chọn.
  - Server không bỏ chọn dòng đó trong giỏ.
- **Sửa:** khi nhận `MSG88`, client hiện thông báo rồi chuyển sang `cart.html`. Nếu giữ đúng chữ "has been deselected", server hoặc màn giỏ hàng phải thực sự bỏ chọn dòng đó (UC-RC-01).

### 3.3 MSG123 chưa có xử lý rõ

- Đặt hàng chạy trong transaction `Serializable` (`SqlUnitOfWork.cs:11-15`).
- Hai lệnh đặt hàng cùng lúc có thể gặp deadlock (SQL 1205). Middleware coi đó là xung đột và trả 409.
- Với 409, client hiện `res.error` thay cho câu MSG123, và không xóa yêu cầu đang chờ cho tới khi có phản hồi.
- **Sửa:** khi lưu lỗi (409 xung đột hoặc 500), trả về mã `MSG123` với câu đúng như đặc tả để client hiện thống nhất.

### 3.4 Mã voucher và mã lỗi chưa theo đặc tả

- **Mã voucher:** BR-PV-01 quy định 4–20 ký tự A–Z, 0–9, chữ in hoa. Màn hình (Voucher Picker) cũng ghi 4–20 ký tự. Nhưng code chỉ giới hạn độ dài tối đa 100 (`CheckoutValidator.cs:32`, `checkout.html:183`). Mã sai định dạng vẫn ra MSG116, nên chức năng không sai, nhưng quy tắc trường khác đặc tả. Sửa: thêm `Matches("^[A-Z0-9]{4,20}$")` sau khi trim và đổi sang chữ in hoa, và đổi `maxlength` thành 20.
- **Mã lỗi:** server trả `ADDRESS_INVALID`, `SHIPPING_RATE_UNAVAILABLE`, `POINTS_INVALID`, `QUOTE_EXPIRED`, `PICKUP_ADDRESS_MISSING` thay cho MSG-CO-01 / 02 / 03 / 04 / 05. Nội dung thì đúng. Lệch này chỉ ảnh hưởng truy vết khi viết test hoặc đối chiếu SRS. Có thể giữ, nhưng nên ghi bảng ánh xạ mã vào Report 4 hoặc 5.

## 4. Chỗ Report 3 cần sửa

| # | Vị trí trong Report 3 | Vấn đề | Đề xuất |
|---|---|---|---|
| 4.1 | UC-RC-02 bước 7 "…the time until which the summary is valid (GBR-17)" | GBR-17 là quy tắc voucher, không nói về thời hạn tóm tắt. Không có BR nào quy định thời hạn này, trong khi code dùng 5 phút (`QuoteMinutes`) | Thêm một BR, ví dụ "Order summary is valid for 5 minutes; placement requires a summary that has not expired", rồi sửa tham chiếu ở bước 7 và bước 11 |
| 4.2 | §6.1.1, trường Payment Method và mục "Continue to Payment": "SePay (default) and VietQR" | Mâu thuẫn với UC-RC-03 bước 2 (chỉ có "Chuyển khoản ngân hàng (SePay)") và với code (chỉ chấp nhận `SePay`: `CheckoutValidator.cs:29`, `checkout.html:357`). VietQR chỉ là định dạng mã QR mà SePay tạo ra | Sửa §6.1.1 thành một phương thức "Chuyển khoản QR (SePay)" |
| 4.3 | UC-RC-02 luồng thay thế B11 MSG-CO-04 | Không ghi hộp xác nhận có đóng hay không. Report 5.3 ghi nhận nhóm chưa thống nhất điểm này | Thêm "the system closes the confirmation, displays MSG-CO-04 and repeats Steps 4–7" (code sau khi sửa 3.1 sẽ làm đúng như vậy) |
| 4.4 | UC-RC-02 hậu điều kiện / GBR-16 | Không ghi thời hạn giữ hàng. Chỉ UC-RC-03 nhắc tới 15 phút | Ghi "reservation deadline = 15 minutes after placement" vào GBR-16 hoặc UC-RC-02 |
| 4.5 | UC-RC-02 bước 3 ("one voucher") và BR-PV-05 / §6.1.1 ("one platform voucher") | Code cho phép mã đó là voucher của farm (`FarmerProfileId`): chỉ tính trên tiền hàng của farm đó và chỉ gắn vào seller order của farm đó (`:460-461`, `:563-566`, `:647-648`). DBR-41 có nhắc Farmer voucher, nhưng UC và màn hình thì không | Chọn một trong hai: (a) ghi rõ trong UC "one voucher, platform or farm voucher; a farm voucher discounts only that farm's items"; (b) nếu chỉ cho voucher nền tảng thì code phải chặn voucher farm |

## 5. Code làm thêm ngoài đặc tả (nên bổ sung vào Report 3 để hội đồng không hỏi "lấy từ đâu")

| Hành vi trong code | Vị trí | Gợi ý ghi vào |
|---|---|---|
| Lấy hàng theo FEFO: lô người mua đã chọn trước, sau đó lô hết hạn sớm nhất. Lô hết hạn trước ngày giao dự kiến thì không được dùng | `CheckoutService.cs:351-393` | DBR-23 hoặc GBR-13 |
| Giá bán phải lớn hơn 0 và không vượt giá gốc; nếu sai thì báo MSG88 | `:394-399` | GBR-13 |
| Chưa cấu hình giá trị điểm mà khách nhập điểm > 0 thì báo lỗi `POINT_POLICY_UNAVAILABLE` (BR-RP-01 chỉ nói "continue only with 0 points") | `:497-501` | Thêm mã MSG cho trường hợp này |
| Cùng quote nhưng key mới vẫn trả lại đơn cũ, không tạo đơn thứ hai | `CheckoutRepository.cs:149-150` | DBR-32 |

## 6. Ghi chú về ST-PUR-035

ST-PUR-035 (giỏ trống) Failed vì nút ở trạng thái giỏ trống ghi "Khám phá nông sản" thay vì "Tiếp tục mua sắm". Lỗi này thuộc `cart.html` của UC-RC-01, không thuộc UC-RC-02. Phía checkout, server đã chặn bằng `CART_EMPTY` (`:338-341`), đúng với điều kiện tiên quyết của UC-RC-02.

## 7. Thứ tự sửa đề xuất

1. Sửa client theo 3.1 và 3.2 (khoảng 10 dòng trong `checkout.html`). Sau đó chạy lại ST-PUR-021 và ST-PUR-049.
2. Thống nhất Report 3 các mục 4.1–4.5. Mục 4.2 và 4.5 cần nhóm quyết định.
3. Bổ sung quy tắc mã voucher (3.4) và mã lỗi MSG123 (3.3).
