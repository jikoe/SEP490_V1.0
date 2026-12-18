# Đối chiếu code, đặc tả, màn hình và luồng: Mua hàng của RetailCustomer và Vận chuyển đến RetailCustomer

| Mục | Nội dung |
|---|---|
| Ngày | 09/12/2026 |
| Code | `main` commit `b67b302` (đã fast-forward nhánh `Huy` local về commit này) |
| Đặc tả | Report 3 bản Drive sửa lần cuối 09/12/2026 09:44: UC-RC-01, 02, 03, 04, 06; UC-FAR-06; GBR-13 đến 38; BR-RP, BR-CO-01, BR-CN-01 đến 03 |
| Màn hình | Mô tả màn hình trong Report 3 (6.1.1 Checkout, 6.3 Order History/Detail, 3.1.1 Farmer Order Fulfillment) và client `Client/RetailCustomer/*.html`, `Client/Farmer/orders.html`, `js/farmer-orders.js` |
| Luồng | Report 3 §2.1 BF-01 (Consumer Purchase Flow) và §2.3 Simulated Delivery Flow (ảnh sơ đồ) |
| Nguồn ngoài | Mục 4 |

## 1. Kết luận nhanh

- **Luồng mua hàng (UC-RC-01..03):** code khớp đặc tả ở tất cả quy tắc chính. Phần lệch nằm ở **tài liệu**: màn hình Checkout tự mâu thuẫn, sơ đồ BF-01 thiếu nhánh, vài chi tiết code làm mà đặc tả không ghi.
- **Luồng vận chuyển (UC-FAR-06, UC-RC-04):** còn **2 lệch lớn**:
  1. **GBR-38 (Farmer phải xác nhận trong 48 giờ, quá hạn hệ thống tự hủy) có trong đặc tả nhưng không có trên `main`.** Code đã viết trên `origin/Huy` (commit `4ba1b9e`, "Enforce farmer confirmation deadlines") nhưng chưa merge.
  2. **Không có trạng thái "Đã giao" (Delivered) thật.** Code chuyển thẳng Shipping → Completed khi khách xác nhận, trong khi đặc tả, GBR-24 và sơ đồ đều dựa vào mốc "Delivered".
- **So với các sàn:** thiếu **hạn giao hàng sau khi Farmer đã xác nhận** và **tự chấp nhận yêu cầu hủy khi Farmer không phản hồi**. Hiện khách đã trả tiền có thể bị kẹt vô thời hạn nếu Farmer xác nhận đơn rồi không giao và không trả lời yêu cầu hủy.

## 2. Luồng mua hàng của RetailCustomer

### 2.1 Những điểm đã khớp (code ↔ đặc tả ↔ màn hình)

| Quy tắc | Code | Kết quả |
|---|---|---|
| BR-CO-01 báo giá 5 phút; GBR-16 giữ hàng 15 phút | `appsettings.Checkout.json` (`QuoteMinutes` 5, `ReservationMinutes` 15) | Khớp |
| UC-RC-02 B11: hỏi lại Goship trước khi đặt, phí đổi thì báo MSG118 | `CheckoutService.CurrentDeliveryFeesAsync`, gọi ngoài transaction | Khớp |
| MSG119 chống đặt trùng (DBR-32) | `PlaceAsync`, kiểm tra `RequestKey`/`QuoteId` | Khớp |
| GBR-13 FEFO, không dùng lô hết hạn trước ngày giao dự kiến, giá > 0 và ≤ giá gốc | `CalculateAsync` | Khớp |
| GBR-14/15 mỗi farm một seller order, giữ hàng, xóa khỏi giỏ | `BuildOrder`, `AddOrderLine`, `RemoveCartItems` | Khớp |
| GBR-17 voucher; BR-RP-01..04 điểm (1 điểm = 1.000 đ, tối đa 50% sau voucher, không giảm phí giao) | `CalculateAsync`, `VoucherOption` | Khớp |
| GBR-16 hết hạn: nhả hàng, voucher, điểm, đóng yêu cầu SePay | `ReservationExpiryService` | Khớp |
| UC-RC-03 B10: thanh toán đủ → Order `Pending`, mọi seller order `Pending` chờ farm | `BankTransferReconciler.cs:373, 383` | Khớp |
| GBR-37 chuyển sai tiền / chuyển muộn / không có mã đơn → hoàn toàn bộ | `BankTransferReconciler` (`AmountMismatch`, `Unmatched`) | Khớp |

### 2.2 Điểm lệch

| # | Mức | Lệch giữa | Mô tả | Đề xuất |
|---|---|---|---|---|
| P1 | Trung bình | Đặc tả ↔ đặc tả | Màn hình 6.1.1 tự mâu thuẫn: phần mô tả ghi *"select SePay or VietQR… SePay is selected by default"* và *"with the selected SePay or VietQR method"*, còn bảng trường ghi *"One option: bank transfer through SePay"*. Code và UC-RC-03 chỉ có SePay | Sửa 2 câu mô tả thành "SePay (mã VietQR hiển thị ở trang thanh toán)" |
| P2 | Thấp | Đặc tả ↔ code | Trường *Reward Points Redemption* ghi "Dùng hết" lấy **toàn bộ** số dư rồi báo MSG-CO-03 nếu vượt. Từ 05/12, code điền `MaxPoints` = min(số dư, mức tối đa của đơn), không báo lỗi | Sửa đặc tả theo code (giống cách các sàn tự điền số xu tối đa) |
| P3 | Trung bình | Đặc tả ↔ code | Đặc tả ngầm hiểu ngày giao dự kiến đến từ Goship. Code tính `now + EstimatedStandardDeliveryDays` (3) hoặc `EstimatedFreshExpressDeliveryDays` (1) từ cấu hình (`CheckoutService.CalculateAsync`). `Goship.Enabled` mặc định là `false`, phải bật bằng token trong `.env` | Ghi rõ trong UC-RC-02 B7: ngày giao dự kiến là ước tính theo cấu hình |
| P4 | Thấp | Đặc tả ↔ code | "Giao nhanh nông sản (FreshExpress)" được đặc tả như một dịch vụ riêng. Code chọn rate rẻ nhất có tên dịch vụ chứa "nhanh" / "hỏa tốc" (`GoshipShippingRateProvider.SelectRate`). Nếu hãng không đặt tên như vậy thì báo MSG117; nếu dịch vụ rẻ nhất cũng là dịch vụ nhanh thì hai lựa chọn cùng giá (Q1 trong báo cáo 05/12: cùng 15.700 đ) | Ghi quy tắc chọn dịch vụ vào đặc tả, hoặc map theo mã dịch vụ |
| P5 | Trung bình | Code ↔ nghiệp vụ | Code chỉ tính được khối lượng kiện khi đơn vị bán là **kg hoặc g** (`CalculateWeightGrams`). Sản phẩm bán theo "bó", "trái", "hộp" luôn bị MSG-CO-02 ("chưa tính được phí, thử lại"), tức là báo sai lý do và không có cách sửa. Đặc tả không nhắc | Thêm "khối lượng mỗi đơn vị bán" khi Farmer đăng sản phẩm (các sàn đều bắt buộc nhập cân nặng), hoặc giới hạn đơn vị bán là kg/g trong UC-FAR-03 |
| P6 | Thấp | Đặc tả ↔ code | Code hỗ trợ **voucher của farm** (`Voucher.FarmerProfileId`, chỉ tính trên dòng của farm đó). GBR-17 và màn hình chỉ nói "platform voucher" | Bổ sung vào GBR-17/BR-PV, hoặc tắt nếu không dùng |
| P7 | Trung bình | Luồng ↔ đặc tả | Sơ đồ BF-01 thiếu: (a) nhánh chuyển sai tiền / chuyển muộn → hoàn tiền (GBR-37); (b) khách hủy khi đang Chờ thanh toán (BR-CN-01); (c) MSG117 / MSG-CO-02 không có dịch vụ giao. Ô cuối "Confirm Order and Seller Orders" dễ hiểu là trạng thái *Confirmed*, nhưng thực tế đơn chuyển sang `Pending` (chờ farm xác nhận) | Đổi tên ô thành "Mark order paid; seller orders await farm confirmation" và thêm 2 nhánh (a), (b) |
| P8 | Thấp | Đặc tả ↔ code | Màn hình Order History (2) ghi tìm theo "#ORD-xxxxxx-xxx"; mã đơn bán lẻ thực tế là `RC-` + 32 ký tự (`CheckoutService.cs:571`); ô tìm kiếm đã ghi "RC-… hoặc ORD-…" | Sửa đặc tả. Mã đơn ngắn (D5) vẫn chờ nhóm quyết định |
| P9 | Thấp | Đặc tả ↔ đặc tả | UC-RC-04 cho nút "Đánh giá" khi đơn "Completed / Delivered"; màn hình (6) và code (`OrderTrackingService.ResolveActions`) chỉ cho khi Completed | Sửa UC-RC-04 thành chỉ Completed (khớp GBR-19) |
| P10 | Gợi ý | Màn hình ↔ nghiệp vụ | Tab lịch sử đơn chỉ có Tất cả / Hoàn thành / Đã hủy (khớp đặc tả). Các sàn chia theo giai đoạn: Chờ thanh toán, Chờ xác nhận, Chờ lấy hàng, Đang giao, Hoàn thành, Đã hủy, Trả hàng/Hoàn tiền | Không bắt buộc; nên thêm ít nhất "Chờ thanh toán" và "Đang giao" |

## 3. Luồng vận chuyển đến RetailCustomer

### 3.1 Những điểm đã khớp

| Quy tắc | Code | Kết quả |
|---|---|---|
| GBR-33 Confirm → Ready to Ship → Shipping, chặn chuyển sai bước (MSG131) | `SellerOrder.Fulfillment.cs`, `OrderFulfillmentService.ValidateAction` | Khớp |
| Giao mô phỏng: trừ kho đúng 1 lần, không cần mã vận đơn | `OrderFulfillmentService.Dispatch` (allocation → `Consumed`, `StockOut`) | Khớp |
| GBR-32 kiểm tra thanh toán và lô trước khi xác nhận và giao (MSG148, MSG69, MSG139) | `FulfillmentRules.PaymentSatisfied`, `AllocationsValid` | Khớp |
| GBR-34 / AF1 từ chối trước khi giao: nhả hàng, bỏ phí sàn, tạo 1 yêu cầu hoàn tiền | `ProcessActionAsync` case `reject` | Khớp |
| BR-CN-01..03 khách hủy theo giai đoạn; AF6 Farmer duyệt/từ chối yêu cầu hủy | `OrderFulfillmentService.BuyerCancel.cs`, `RetailOrderCancelController` | Khớp |
| UC-RC-04 xác nhận đã nhận hàng; chặn khi có khiếu nại đang chờ (MSG226) | `OrderTrackingService.CanConfirmReceipt`, `HasOpenComplaint` | Khớp (sửa 18-12: xác nhận **theo từng nông trại**, xem S7) |
| GBR-33 tự hoàn tất sau 3 ngày, tính từ max(giờ giao, ngày giao dự kiến); bỏ qua đơn có khiếu nại | `OrderAutoCompleteService.DeliveredMoment`, `DueParts` | Khớp (sửa 18-12: tính theo từng nông trại) |
| GBR-24 từ chối nhận hàng khi đang giao: đơn vẫn Shipping, không nhập lại kho | UC-RC-06 + `OrderTrackingService` | Khớp |

### 3.2 Điểm lệch

| # | Mức | Lệch giữa | Mô tả | Đề xuất |
|---|---|---|---|---|
| S1 | **Cao** | Đặc tả + màn hình ↔ code `main` | GBR-38 / UC-FAR-06 AF7: hạn xác nhận 48 giờ, nhắc trước 12 giờ (MSG230), quá hạn hệ thống tự hủy và tạo yêu cầu hoàn tiền (MSG231). Màn hình Farmer (2), (5) và Order Detail (3) phải hiện hạn này. **Trên `main` không có worker, không có hạn, không hiện hạn.** Code đã có trên `origin/Huy`, commit `4ba1b9e` (`FarmerConfirmDeadlineWorker`, `FarmerConfirmDeadlineTests`), nhưng chưa merge vào `main` | Mở PR từ `origin/Huy` vào `main`, chạy lại test, rồi demo |
| S2 | **Cao** | Đặc tả + luồng ↔ code | Không có trạng thái "Đã giao" thật. Seller order đi Shipping → Completed khi khách xác nhận hoặc hệ thống tự hoàn tất; `DeliveredAt` được gán bằng thời điểm nhận (`OrderTrackingService.ApplyReceipt`). Trong khi đó GBR-24 tính 48 giờ "sau khi chuyển Delivered", GBR-33 và UC-RC-04 nhắc trạng thái Delivered nhiều lần, sơ đồ Delivery có ô "Mark order delivered" | Chọn 1 trong 2: (a) sửa đặc tả: cửa sổ khiếu nại 48 giờ tính từ lúc **nhận hàng** (khách xác nhận hoặc hệ thống tự hoàn tất), bỏ Delivered khỏi luồng bán lẻ; (b) thêm bước mô phỏng "Đã giao" (Farmer bấm, hoặc tự động vào ngày giao dự kiến). (a) ít việc hơn và khớp code hiện tại |
| S3 | Trung bình | Luồng ↔ đặc tả | Sơ đồ Simulated Delivery Flow đã cũ: gộp "Mark ready" và "Start simulated delivery" thành 1 bước (đặc tả có 2 bước, MSG146 và MSG66); thiếu yêu cầu hủy của khách (AF6), từ chối nhận hàng (GBR-24), tự hoàn tất sau 3 ngày, hạn xác nhận 48 giờ (AF7). Kết thúc ở "Mark order delivered", trong khi code và UC kết thúc ở Completed. Nửa dưới sơ đồ là luồng hoàn tiền của Finance Staff (thuộc UC-FIN-09) | Vẽ lại: tách 2 bước của Farmer, thêm 4 nhánh còn thiếu, thu gọn phần hoàn tiền thành 1 ô "Create Pending refund request (UC-FIN-09)" |
| S4 | Trung bình | Code ↔ đặc tả + màn hình | Backend có thao tác `delivery-report` (giao thất bại / hàng trả về) đưa seller order sang `DeliveryFailed` / `Returned` và mở ticket (`OrderFulfillmentService.cs:267`, `ReportDelivery`). Đặc tả không có, màn hình Farmer không có nút. Sau `DeliveryFailed` không có bước tiếp (giao lại, hoàn tiền) | Bỏ endpoint này, hoặc viết thành AF trong UC-FAR-06 kèm luồng hoàn tiền. Nếu giữ giao mô phỏng thì nên bỏ |
| S5 | **Cao (nghiệp vụ)** | Đặc tả + code ↔ thực tế sàn | Sau khi Farmer **xác nhận**, không có hạn chuẩn bị hay hạn giao. Đơn có thể nằm ở Preparing / Ready to Ship mãi. Yêu cầu hủy của khách "never approved automatically" (BR-CN-02). Hệ quả: khách đã trả tiền có thể bị kẹt nếu Farmer xác nhận rồi không giao và không trả lời. Đây đúng là tình huống mà GBR-38 muốn tránh, nhưng GBR-38 chỉ áp dụng trước khi xác nhận | Thêm BR: (1) hạn giao, ví dụ 3 ngày sau xác nhận, quá hạn thì tự hủy và hoàn 100%; (2) yêu cầu hủy không được trả lời trong 24–48 giờ thì tự chấp nhận. Xem mục 4 |
| S6 | Thấp | Đặc tả ↔ code | Đặc tả ghi "Confirmed / Preparing"; code chỉ đặt `Confirmed`, không bao giờ có `Preparing` | Ghi rõ trong GBR-33 là 1 trạng thái, hiển thị "Đang chuẩn bị" |
| S7 | **Cao** | Code ↔ nghiệp vụ (GBR-14, GBR-34) | *(Phát hiện và sửa code 18-12.)* Đơn có 2 nông trại: nông trại A đang vận chuyển, nông trại B chưa xác nhận. Màn hình người mua chỉ có "Hủy phần của B" và "Từ chối nhận hàng", **không có "Đã nhận được hàng"**, vì code chỉ cho xác nhận khi mọi nông trại đã gửi hàng hoặc đã hủy, và xác nhận luôn đóng cả đơn. Tự hoàn tất sau 3 ngày cũng bị chặn, khách không đánh giá được sản phẩm của A. UC-RC-04 không có AF nào cho "Đã nhận được hàng"; GBR-33 không nói xác nhận theo đơn hay theo nông trại | **Code đã sửa:** xác nhận theo từng nông trại (`POST /api/orders/{id}/seller-orders/{sellerOrderId}/confirm-received`, nút "✓ Đã nhận hàng của nông trại này" trong khối từng nông trại); đơn cha chỉ Completed khi không còn phần nào chờ khách, còn lại là Processing/Shipping; tự hoàn tất, đánh giá và khiếu nại tính theo từng nông trại. **Đặc tả cần sửa:** (1) thêm vào UC-RC-04: *"Step 7_Confirm Receipt: Khi phần đơn của một nông trại đang vận chuyển, hệ thống hiển thị nút Đã nhận hàng cho phần đó (đơn 1 nông trại: một nút cho cả đơn). RetailCustomer xác nhận; hệ thống chuyển phần đó sang Completed, ghi thời điểm nhận và mở đánh giá/khiếu nại 48 giờ cho phần đó. Đơn chuyển Completed khi mọi phần đã nhận, đã hủy hoặc đã hoàn tiền. Bị chặn nếu phần đó có khiếu nại/từ chối nhận hàng đang chờ (MSG226)."* (2) thêm vào GBR-33: *"Receipt is confirmed per farm's seller order; another farm's unconfirmed or undispatched part does not block it. Auto-completion after the waiting period also applies per seller order."* |

## 4. So sánh với nghiệp vụ của các sàn thương mại điện tử

Lưu ý về nguồn: phần lớn mốc thời gian dưới đây lấy từ blog của hãng vận chuyển và phần mềm bán hàng, không phải trang chính sách gốc của sàn. Nên kiểm tra lại trong Seller Center / Trung tâm trợ giúp trước khi trích dẫn trong báo cáo chính thức.

| Nghiệp vụ | AgriSustain (đặc tả / code `main`) | Các sàn | Đánh giá |
|---|---|---|---|
| Hạn thanh toán chuyển khoản | 15 phút, có đồng hồ; hết hạn tự hủy, nhả hàng | Shopee hiện QR sau khi đặt, có đếm ngược; không tìm được mốc chính thức | Hợp lý cho hàng tươi tồn kho ít |
| Người bán xác nhận / chuẩn bị hàng | 48 giờ (GBR-38), **chưa có trên `main`** | Shopee: nhấn "Chuẩn bị hàng" trong tối đa 2 ngày, quá hạn tự hủy và hoàn tiền | Đặc tả khớp thông lệ; code cần merge (S1) |
| Hạn bàn giao cho vận chuyển | **Không có** | Shopee: bàn giao trễ quá 2 ngày so với hạn thì tự hủy. TikTok Shop: tự hủy nếu chưa sang "Chờ lấy hàng" trước 23:59 ngày làm việc thứ 2, hoặc chưa lấy hàng trước ngày làm việc thứ 3 | **Thiếu** (S5) |
| Khách hủy sau khi người bán xác nhận | Gửi yêu cầu, Farmer duyệt/từ chối, không bao giờ tự duyệt | Shopee: người bán có khoảng 24 giờ phản hồi, không phản hồi thì tự chấp nhận và hủy | **Nên thêm tự chấp nhận** (S5) |
| Hủy khi đang giao | Không cho hủy; được từ chối nhận hàng kèm ảnh (GBR-24) | Lazada: khách có thể từ chối nhận khi shipper giao | Khớp thông lệ |
| Kiểm hàng khi nhận | Từ chối tại cửa kèm 1–4 ảnh | Nghị định 85/2021 yêu cầu website TMĐT công bố chính sách kiểm hàng | Nên thêm một mục "Chính sách kiểm hàng" công khai trong đặc tả / trang trợ giúp |
| Tự hoàn tất khi khách không xác nhận | 3 ngày sau ngày giao (mô phỏng), tính từ max(giờ giao, ngày dự kiến) | Shopee: tiền về người bán ngay khi khách xác nhận, hoặc ngày thứ 4 sau giao thành công nếu không có yêu cầu trả hàng (từ 29/03/2024) | Khớp |
| Thời hạn khiếu nại / trả hàng | 48 giờ sau khi nhận | Shopee: trả hàng trong 15 ngày (Đổi ý miễn phí). Tiki Trading: đổi trả 30 ngày. GrabMart: "100% Tươi Ngon, Đổi Miễn Phí" cho hàng tươi | 48 giờ hợp lý cho nông sản tươi; nên ghi lý do trong đặc tả để trả lời hội đồng |
| Giao thất bại | Không có (giao mô phỏng); endpoint `delivery-report` bỏ dở (S4) | GHTK tự giao lại 3 lần rồi mới chuyển "Không giao được hàng". GHN chuyển "Chờ trả hàng" sau 3 lần, cho kích hoạt giao lại 1 lần trong 72 giờ; phí hoàn 5.000 đ nội tỉnh, 50% cước cho tuyến khác | Ghi rõ là giới hạn của bản mô phỏng |
| Công khai chính sách | Chưa có trang chính sách giao hàng / đổi trả | Luật Thương mại điện tử 2025 (122/2025/QH15, hiệu lực 01/07/2026): sàn phải công khai chính sách giao hàng, đổi trả, hoàn tiền | Nên thêm vào phạm vi đặc tả (NFR hoặc trang tĩnh) |

## 5. Việc nên làm (theo thứ tự ưu tiên)

| # | Việc | Loại |
|---|---|---|
| 1 | Merge `origin/Huy` (commit `4ba1b9e`, hạn xác nhận 48 giờ) vào `main`, chạy lại test | Code (S1) |
| 2 | Quyết định cách xử lý "Đã giao" (S2), rồi sửa GBR-24, GBR-33, UC-RC-04 hoặc code cho thống nhất | Quyết định nghiệp vụ |
| 3 | Thêm BR hạn giao sau xác nhận và tự chấp nhận yêu cầu hủy (S5) | Quyết định nghiệp vụ, sau đó code |
| 4 | Vẽ lại sơ đồ Simulated Delivery Flow (S3) và bổ sung BF-01 (P7) | Tài liệu |
| 5 | Sửa các câu đặc tả lệch: P1, P2, P3, P6, P8, P9, S6 | Tài liệu |
| 6 | Xử lý khối lượng kiện cho đơn vị không phải kg/g (P5) | Code + đặc tả |
| 7 | Bỏ hoặc đặc tả endpoint `delivery-report` (S4) | Code hoặc tài liệu |

## 6. Nguồn tham khảo

- Shopee, hạn chuẩn bị hàng và tự hủy: [GHN - Lý do Shopee tự hủy đơn](https://ghn.vn/blogs/tip-ban-hang/ly-do-shopee-tu-huy-don-hang-nguoi-mua), [Sapo - Quy trình xử lý đơn Shopee](https://www.sapo.vn/blog/quy-trinh-xu-ly-don-hang-shopee), [GHN - Quy trình xử lý đơn Shopee](https://ghn.vn/blogs/tip-ban-hang/quy-trinh-xu-ly-don-hang-shopee-nhu-the-nao-thoi-gian-bao-lau)
- Shopee, yêu cầu hủy 24 giờ: [GHN - Cách hủy đơn hàng trên Shopee](https://ghn.vn/blogs/tip-ban-hang/cach-huy-don-hang-tren-shopee)
- Shopee, tiền về người bán và trả hàng 15 ngày: [BigSeller - Shopee trả tiền cho người bán khi nào](https://www.bigseller.com/blog/articleDetails/shopee-tra-tien-cho-nguoi-ban-khi-nao.4996.htm), [Người Quan Sát - Trả hàng trong 15 ngày](https://nguoiquansat.vn/shopee-cho-nguoi-mua-tra-hang-trong-15-ngay-nguoi-ban-bat-binh-vi-bi-chon-von-123907.html), [VnExpress - Shopee cập nhật chính sách đổi trả](https://vnexpress.net/shopee-cap-nhat-chinh-sach-doi-tra-hang-4721617.html)
- Shopee, thanh toán chuyển khoản: [Shopee Blog - Thanh toán bằng tài khoản ngân hàng](https://shopee.vn/blog/cach-thanh-toan-shopee-bang-tai-khoan-ngan-hang/)
- TikTok Shop: [BigSeller - Thời hạn giao hàng TikTok Shop](https://www.bigseller.com/blog/articleDetails/order-fulfillment-deadlines.5068.htm), [BrandsVietnam - Tránh bị hủy đơn tự động](https://www.brandsvietnam.com/congdong/topic/330316-Nha-ban-hang-nen-lam-the-nao-de-tranh-bi-huy-don-tu-dong-tren-TikTok-Shop), [BigSeller - Tỷ lệ gửi hàng muộn](https://www.bigseller.com/blog/articleDetails/4878/ty-le-gui-hang-muon-ldr-tiktok-shop.htm)
- Lazada: [Viettel Store - Hủy đơn Lazada theo trạng thái](https://viettelstore.vn/tin-tuc/cach-huy-don-hang-tren-lazada-theo-tung-trang-thai-don)
- Tiki: [FPT Shop - Tiki Trading](https://fptshop.com.vn/tin-tuc/danh-gia/tiki-trading-175849)
- GrabMart: [Grab - 100% Tươi Ngon, Đổi Miễn Phí](https://www.grab.com/vn/blog/an-tam-mua-hang-voi-chuong-trinh-100-tuoi-ngon-doi-mien-phi-tren-grabmart/)
- Vận chuyển: [GHTK - Giao lại](https://ghtk.vn/blog/giao-lai/), [GHN - Kích hoạt giao lại](https://ghn.vn/blogs/trang-thai-don-hang/lam-the-nao-de-kich-hoat-giao-hang-lai), [GHN - Phí hoàn hàng](https://ghn.vn/blogs/van-de-khac/don-hang-giao-khong-thanh-cong-tra-hang-thi-toi-co-mat-phi-khong), [GHN - Chính sách bồi thường](https://ghn.vn/pages/chinh-sach-boi-thuong-cua-ghn-moi)
- Pháp lý: [LuatVietnam - Phải công bố chính sách kiểm hàng (NĐ 85/2021)](https://luatvietnam.vn/tin-van-ban-moi/cong-bo-chinh-sach-kiem-hang-tren-web-thuong-mai-dien-tu-186-33198-article.html), [Bộ Công Thương - Điểm mới về bảo vệ người tiêu dùng trong NĐ 85/2021](https://moit.gov.vn/tin-tuc/thong-bao/mot-so-diem-moi-ve-bao-ve-quyen-loi-nguoi-tieu-dung-trong-nghi-dinh-so-85-2021-nd-cp-ve-thuong-mai-dien-tu.html), [Thư viện pháp luật - Luật Thương mại điện tử 2025](https://thuvienphapluat.vn/van-ban/Thuong-mai/Luat-Thuong-mai-dien-tu-2025-so-122-2025-QH15-662035.aspx), [VnEconomy - Luật TMĐT 2025](https://vneconomy.vn/luat-thuong-mai-dien-tu-2025-cam-cuong-va-minh-bach-hoa-thi-truong.htm)
