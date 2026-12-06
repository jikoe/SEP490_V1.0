# Báo cáo review luồng WF-Retail-Purchase

| Mục | Nội dung |
|---|---|
| Luồng | WF-Retail-Purchase: Khách lẻ mua hàng, từ Marketplace đến thanh toán SePay, nối tiếp xử lý đơn, nhận hàng, đánh giá |
| Căn cứ review | Video demo `Meet_ghep_2026-12-05.mp4` (5:15, quay 05/12/2026); kịch bản `Kich-ban-demo-WF-Retail-Purchase.md`; Report 5.3 sheet `WF-Retail-Purchase`; code nhánh `Huy` (commit `8d2d1b7`); dữ liệu LocalDB |
| Ngày review | 05/12/2026 |
| Người review | ______ |
| Cách review | Xem từng khung hình của video, đối chiếu với đặc tả UC (Report 3), test case trong Report 5.3 và code. **Phần lời thuyết minh trong video chưa được nghe lại**, chỉ review phần hình |

## 1. Kết luận chung

**Luồng chính chạy thông suốt từ đầu đến cuối.** Khách tìm được sản phẩm, xem truy xuất, thêm giỏ, checkout, thanh toán SePay thành công. Farmer nhận đơn đã xác minh thanh toán và chuyển qua đủ các trạng thái. Khách xác nhận nhận hàng, đánh giá được sản phẩm và mở được form khiếu nại. Các con số trên màn hình khớp nhau ở mọi bước (55.000 + 15.700 − 27.000 = 43.700 đ; tồn 990 → 989 kg).

**Đánh giá:** Đạt cho luồng chính. Review phát hiện **1 lỗi mức trung bình** (thông báo voucher sai lý do), **5 lỗi nhỏ về giao diện**, và **3 điểm cần xác nhận với đặc tả**. **Cập nhật 05/12/2026: đã sửa D1–D4** (xem mục 4.3); còn D5, D6 và Q1–Q3. Video mới demo được một ngoại lệ (điểm vượt mức); các ngoại lệ quan trọng của checkout và thanh toán chưa có trong video.

| Tiêu chí | Kết quả | Ghi chú |
|---|---|---|
| Luồng chính chạy hết, không lỗi chặn | Đạt | 11 UC xuất hiện, không có màn hình lỗi |
| Tính toán tiền đúng | Đạt | Tổng tiền, giảm điểm, phí giao khớp ở checkout, trang thanh toán, đơn của khách và đơn của Farmer |
| Khớp quy tắc nghiệp vụ trong đặc tả | Đạt phần lớn | 12 quy tắc kiểm chứng được (mục 3); 3 điểm cần xác nhận (mục 4.2) |
| Thông báo và giao diện | Đạt một phần | 1 lỗi trung bình, 5 lỗi nhỏ (mục 4.1). Đã sửa D1–D4 (mục 4.3); còn D5, D6 |
| Độ phủ so với test case | Thấp | Video thể hiện 12/58 case của WF-Retail-Purchase (mục 5) |
| Chất lượng video | Đạt một phần | Rõ hình; đoạn đánh giá sản phẩm quá nhanh; đơn chỉ có 1 farm nên không thấy tách đơn |

## 2. Phạm vi UC trong video

| UC | Tên | Có trong video | Cảnh | Nhận xét |
|---|---|---|---|---|
| UC-MKT-01 | Browse Marketplace | Có | A1–A3 | Tìm kiếm có chip từ khóa; chưa demo lọc và sắp xếp |
| UC-MKT-02 | View Product Detail & Add to Cart | Có | A4, A6 | Đủ thông tin: giá lẻ, giá sỉ, tồn, chứng nhận, lô |
| UC-TRC-01 | View Product Traceability | Có | A5 | Hiện đủ lô, nông trại, nhật ký, chứng chỉ; ảnh nhật ký không tải được (D6) |
| UC-RC-01 | Manage Cart | Có | B1–B2 | Gộp dòng cùng sản phẩm, đổi số lượng, tính lại tạm tính |
| UC-RC-02 | Checkout and Place Retail Order | Có | B3–B9 | Báo giá, đổi địa chỉ, đổi hình thức giao, voucher, điểm, hộp xác nhận |
| UC-RC-03 | QR Payment & Bank Transfer | Có | C1–C2 | QR VietQR, đếm ngược 15 phút, tự xác nhận khi tiền về |
| UC-RC-04 | Track Retail Order | Có | C3–C4, E2–E3, E6 | Hành trình đơn đầy đủ; xác nhận đã nhận hàng |
| UC-FAR-03 | Manage Products (xem tồn) | Có | D1 | Dùng để chứng minh tồn kho đã giảm |
| UC-FAR-06 | Process Order | Có | D2–D5 | Xác nhận → Sẵn sàng giao → Đang giao (giao mô phỏng) |
| UC-RC-05 | Review Product | Có | E4, E6 | Gửi được, hiện "Đã đánh giá" và "Sửa đánh giá" |
| UC-RC-06 | Submit Complaint | Một phần | E5 | Chỉ mở form, chưa gửi |

## 3. Những điểm khớp đặc tả (kiểm chứng được từ video)

| # | Quy tắc / bước | Bằng chứng trong video | Kết quả |
|---|---|---|---|
| 1 | GBR-22: Marketplace chỉ hiện sản phẩm đã duyệt, đang bán | 5 sản phẩm, đúng 5 sản phẩm Approved và Published trong DB | Khớp |
| 2 | UC-RC-01: thêm lại cùng sản phẩm thì gộp dòng (ST-PUR-004) | Giỏ có 1 dòng Cam 2 kg = 110.000 đ sau khi thêm lần hai | Khớp |
| 3 | GBR-13: lấy lô hết hạn sớm nhất (FEFO) | Đơn ghi lô BATCH-HY-004, lô duy nhất còn hàng | Khớp (chỉ có 1 lô nên chưa chứng minh được thứ tự) |
| 4 | BR-CO-01: báo giá có hiệu lực 5 phút | "Giá giữ đến 20:52", sau khi tính lại thành "20:53" | Khớp |
| 5 | UC-RC-02 B3: đổi thông tin thì tính lại bước 4–7 | Bấm "Địa chỉ mới" thì phí giao về "Nhập địa chỉ", nút đặt hàng tắt; chọn lại địa chỉ và đổi hình thức giao thì tính lại, dự kiến giao đổi 8/12 → 6/12 | Khớp |
| 6 | BR-RP-01 đến BR-RP-03: điểm giảm tối đa 50% (tiền hàng − voucher), 1 điểm = 1.000 đ, không giảm phí giao | 450 điểm bị chặn, tối đa 27 điểm (50% × 55.000 = 27.500); 27 điểm → −27.000 đ; phí giao giữ 15.700 đ | Khớp |
| 7 | MSG-CO-03 | "Điểm thưởng vượt số dư hoặc mức giảm cho phép. Đơn này dùng tối đa 27 điểm." | Khớp nội dung |
| 8 | UC-RC-02 bước 9: hộp xác nhận ghi số tiền, người nhận, địa chỉ, phương thức thanh toán | Hộp "Xác nhận đặt đơn bán lẻ" ghi đủ 4 thông tin, có nút "Kiểm tra lại" | Khớp |
| 9 | §6.1.1 (R3): chỉ có SePay, mã VietQR | Phần thanh toán chỉ có "Chuyển khoản ngân hàng (SePay)"; trang QR có logo VietQR và Napas 247 | Khớp |
| 10 | GBR-16: giữ hàng 15 phút sau khi đặt | Đồng hồ "Thời gian giữ hàng 14:56" ngay khi mở trang thanh toán | Khớp |
| 11 | UC-RC-03: tiền về đúng nội dung thì tự xác nhận | Khoảng 45 giây sau khi hiện QR, trang báo thanh toán thành công; đơn ghi "SePay · Đã thanh toán" | Khớp |
| 12 | GBR-14/15: mỗi farm một đơn người bán; giữ và trừ tồn | Farmer thấy đơn `…5173b-1` thuộc đơn tổng `…5173b`; tồn 990 → 989 kg; "Đã có phân bổ hàng hợp lệ" | Khớp |

## 4. Lỗi và điểm cần xem lại

### 4.1 Lỗi phát hiện qua video (đã đối chiếu với code)

| # | Mức | Cảnh | Mô tả | Nguyên nhân trong code | Đề xuất sửa | Trạng thái |
|---|---|---|---|---|---|---|
| D1 | Trung bình | B6 | Voucher AGRISUSTAIN10K (đơn từ 50.000 đ) báo **"Chưa đủ giá trị đơn tối thiểu"** dù đơn 55.000 đ. Lý do thật: `retail1` đã dùng voucher này ở đơn ORD-RET-2026-001, mà mỗi khách chỉ được dùng 1 lần (PerCustomerLimit = 1). Khách bị báo sai lý do | Server chỉ trả một cờ `eligible` gộp hai điều kiện (`CheckoutService.cs:75`: đủ đơn tối thiểu **và** còn lượt). Client luôn hiện cùng một câu cho mọi trường hợp không hợp lệ (`checkout.html:895`) | Server trả thêm lý do (chưa đủ đơn tối thiểu / đã hết lượt). Client hiện câu tương ứng, ví dụ "Bạn đã dùng hết lượt của voucher này". Thêm 1 unit test | Đã sửa |
| D2 | Thấp | B7 | Nút **"Dùng hết"** điền toàn bộ số dư (450 điểm) chứ không điền mức tối đa đơn được dùng, nên bấm vào là báo lỗi MSG-CO-03 ngay | `useAllPoints()` lấy `availablePoints` (`checkout.html:911-916`) | Điền min(số dư, số điểm tối đa của đơn), hoặc đổi tên nút cho đúng ý nghĩa | Đã sửa |
| D3 | Thấp | C2 | Trang thanh toán thành công vẫn hiện nhãn **"⏳ Chờ thanh toán"** ở đầu trang | Nhãn `header-order-badge` (`payment.html:32`) chỉ được đổi khi đơn hết hạn (`payment.html:451-456`), không đổi khi thanh toán thành công | Đổi nhãn thành "Đã thanh toán" khi nhận được trạng thái Paid | Đã sửa |
| D4 | Thấp | C3 | Ô tìm kiếm Lịch sử mua hàng gợi ý **"Mã đơn (#ORD-...)"**, trong khi đơn bán lẻ có mã **"RC-…"** | Placeholder cố định ở `orders.html:42` | Sửa gợi ý thành "Mã đơn (RC-… / ORD-…) hoặc tên sản phẩm" | Đã sửa |
| D5 | Thấp | C1–E6 | Mã đơn dài 35 ký tự (`RC-` + 32 ký tự hex), khó đọc khi khách gọi hỗ trợ; nội dung chuyển khoản chỉ dùng 16 ký tự đầu | Mã đơn sinh từ GUID | Xem xét thêm mã hiển thị ngắn. Không bắt buộc cho bản demo | Chưa sửa |
| D6 | Thấp | A5 | Ảnh của mục nhật ký canh tác trên trang truy xuất không tải được (hiện chữ thay cho ảnh) | Chưa kiểm tra nguồn ảnh; có thể do ảnh lưu trên CDN ngoài (Report 5.3 từng ghi CDN trả lỗi 503) | Kiểm tra đường dẫn ảnh của nhật ký canh tác trong dữ liệu demo | Chưa sửa |

### 4.2 Điểm cần xác nhận với đặc tả

| # | Cảnh | Quan sát | Cần làm |
|---|---|---|---|
| Q1 | B5 | "Giao tiêu chuẩn" và "Giao nhanh nông sản" cùng phí 15.700 đ, chỉ khác ngày dự kiến giao | Kiểm tra Goship (môi trường test) có trả cùng giá cho hai dịch vụ không. Nếu đúng là do Goship thì ghi chú khi demo |
| Q2 | E2 | Khách bấm "Đã nhận được hàng" khi đơn còn **Đang vận chuyển** (chưa có trạng thái Đã giao). Code cho phép xác nhận ở trạng thái Shipping hoặc Delivered (`OrderTrackingService.cs:111`) | Đối chiếu UC-RC-04 trong Report 3: nếu đặc tả chỉ cho xác nhận sau khi Đã giao thì phải sửa code hoặc sửa đặc tả |
| Q3 | D5 | Farmer dùng "Bắt đầu giao mô phỏng"; "Mã vận đơn" để trống | Ghi rõ trong Report 3 và khi trình bày rằng giao hàng là mô phỏng, chưa tạo vận đơn Goship thật (hạn chế đã biết) |

### 4.3 Kết quả sửa D1–D4 (05/12/2026)

| # | Đã sửa | File thay đổi | Kiểm chứng |
|---|---|---|---|
| D1 | Server trả thêm lý do không chọn được voucher (`IneligibleReason`): `USAGE_LIMIT` khi khách đã hết lượt, `MIN_ORDER` khi chưa đủ đơn tối thiểu. Nếu vừa hết lượt vừa chưa đủ đơn thì báo hết lượt, vì mua thêm cũng không dùng được. Client hiện câu theo lý do: "Bạn đã dùng hết lượt của voucher này" / "Chưa đủ giá trị đơn tối thiểu" | `CheckoutContextDto.cs`, `CheckoutService.cs` (hàm `VoucherOption`), `checkout.html` | Unit test #48, #49. Trên trình duyệt với `retail1`: AGRISUSTAIN10K hiện "Bạn đã dùng hết lượt của voucher này"; AGRISUSTAIN20K (đơn từ 100.000 đ) hiện "Chưa đủ giá trị đơn tối thiểu" |
| D2 | Mỗi báo giá trả thêm `MaxPoints` = min(số dư, mức tối đa 50% của tiền hàng sau voucher). Nút "Dùng hết" điền số này thay cho toàn bộ số dư. Nếu chưa có báo giá cho voucher đang chọn thì báo giá với 0 điểm trước rồi điền mức tối đa. `MaxPoints` chỉ để hiển thị, không ảnh hưởng việc đặt đơn | `CheckoutQuoteDto.cs`, `CheckoutService.cs` (khối tính điểm), `checkout.html` (`useAllPoints`) | Unit test #50 (3 trường hợp: không voucher, có voucher, số dư thấp hơn mức tối đa). Trên trình duyệt: đơn 1 kg Cam 55.000 đ, số dư 423 điểm, bấm "Dùng hết" thì điền **27 điểm**, giảm 27.000 đ, tổng 43.700 đ, không báo lỗi. Đã thử cả trường hợp chưa có báo giá |
| D3 | Khi trang thanh toán nhận trạng thái đã thanh toán, nhãn đầu trang đổi thành "✓ Đã thanh toán · Mã đơn #…" (nền xanh) | `payment.html` (`onPaymentSuccess`) | Mở trang thanh toán của đơn đã xác nhận ORD-PRE-2026-001: nhãn hiện "✓ Đã thanh toán · Mã đơn #ORD-PRE-2026-001" |
| D4 | Gợi ý ô tìm kiếm đổi thành "Mã đơn (RC-... hoặc ORD-...) hoặc tên sản phẩm". Tìm kiếm phía server vốn đã khớp mọi mã đơn nên không phải sửa logic | `orders.html`; sửa chú thích trong `OrderTrackingRepository.cs` | Trên trình duyệt: gợi ý mới hiện đúng; tìm "RC-" ra đơn RC-15d21c… |

**Kết quả test**
- Unit test checkout: 54/54 đạt (gồm 3 test mới #48–#50, tổng 6 trường hợp).
- Toàn bộ unit test: 1293/1319 đạt. 26 test lỗi đều ở module khác (Farm, Offtake, B2B), không liên quan checkout.
- Integration test (LocalDB) cho checkout/đơn hàng: 77/83 đạt. 6 test lỗi ở webhook SePay và chứng chỉ sản phẩm. **Đã chạy lại 6 test này trên code chưa sửa: vẫn lỗi y hệt**, nên đây là lỗi có sẵn, không do lần sửa này.

**Chưa làm và lý do**
- **Video chưa cập nhật:** cảnh B6, B7, C2, C3 trong video vẫn là giao diện cũ. Cần quay lại 4 cảnh này (hoặc quay chung với video bổ sung ngoại lệ ở mục 7) thì video mới khớp code.
- **D3 chưa thử với một lần thanh toán SePay thật:** chỉ thử bằng cách mở trang thanh toán của một đơn đã xác nhận (trang nhận trạng thái thành công qua cùng đoạn code kiểm tra định kỳ). Muốn chắc chắn thì kiểm tra lại khi quay video bổ sung.
- **D5, D6 chưa sửa:** D5 là đề xuất thiết kế (mã đơn ngắn), cần nhóm quyết định. D6 cần kiểm tra nguồn ảnh trong dữ liệu demo, không nằm trong yêu cầu lần này.
- **26 unit test và 6 integration test đang lỗi sẵn** chưa được xử lý, vì thuộc module khác và có từ trước lần sửa này. Nên báo cho người phụ trách các module đó.
- **Chưa commit:** các thay đổi đang nằm trong thư mục làm việc của nhánh `Huy`.

## 5. Độ phủ so với Report 5.3 (sheet WF-Retail-Purchase)

**Case được thể hiện trong video (12 case):** ST-PUR-001, 002, 003, 004, 005, 006 (phần địa chỉ, phí giao, điểm), 007, 008, 009, 020, 043, 045.

**Case quan trọng chưa có trong video:**

| Nhóm | Case | Lý do nên demo |
|---|---|---|
| Tách đơn theo farm | ST-PUR-050 | Đặc tả nhấn mạnh mỗi farm một kiện, một phí giao |
| Voucher hợp lệ và không hợp lệ | ST-PUR-006 (phần voucher), 044 | Video chỉ thấy voucher không chọn được |
| Thay đổi trước khi đặt | ST-PUR-022 (MSG118), 049 (MSG88) | 049 là lỗi đã sửa, nên cho thầy thấy |
| Báo giá hết hạn | ST-PUR-021 (MSG-CO-04) | Lỗi đã sửa |
| Bấm đặt hai lần | ST-PUR-023 | Chứng minh chỉ tạo một đơn |
| Không thanh toán trong 15 phút | ST-PUR-026 | Chứng minh hệ thống nhả hàng, voucher và điểm |
| Giỏ hàng | ST-PUR-015 (MSG87), 033–034 (xóa dòng) | Ngoại lệ cơ bản của giỏ |

**Nhắc lại từ lần kiểm tra trước:** trong Report 5.3 có 11 case ghi "Passed" nhưng ghi chú là "Not run". Số liệu đúng là **46 Passed, 1 Failed (ST-PUR-035), 11 Not run trên 58 case**. Cần sửa trước khi gửi số liệu cho thầy.

## 6. Nhận xét

**Điểm tốt**
- Luồng được demo trọn vẹn, nối được bốn nhóm chức năng: mua hàng, thanh toán, xử lý đơn và hậu mãi (nhận hàng, đánh giá, khiếu nại).
- Thanh toán SePay chạy thật: QR đúng số tiền và nội dung, đơn tự xác nhận khi tiền về.
- Số liệu nhất quán giữa khách, Farmer và DB (tiền, tồn kho, lô hàng, trạng thái).
- Giao diện checkout rõ ràng: tách kiện theo farm, ghi thời hạn báo giá, hộp xác nhận đầy đủ thông tin.
- Hành trình đơn ghi đủ mốc thời gian, cả phía khách và phía Farmer.

**Điểm cần cải thiện**
- Thông báo voucher sai lý do (D1) dễ gây hiểu nhầm khi demo trước hội đồng. *(Đã sửa 05/12/2026.)*
- Một số nhãn giao diện chưa đồng bộ với trạng thái hoặc mã đơn thật (D3, D4). *(Đã sửa 05/12/2026.)*
- Video mới cho thấy đường đi thuận lợi; hội đồng thường hỏi các trường hợp ngoại lệ (giá đổi, hết hàng, hết hạn, trả tiền thiếu).
- Đơn demo chỉ có một farm nên chưa thấy điểm đặc trưng là tách đơn và phí giao theo từng farm.

## 7. Kế hoạch tiếp theo đề xuất

| # | Việc | Người làm | Hạn |
|---|---|---|---|
| 1 | Sửa D1 (thông báo voucher theo lý do) và thêm test | ______ | **Xong 05/12** |
| 2 | Sửa D2, D3, D4 (nút "Dùng hết", nhãn trang thanh toán, gợi ý ô tìm kiếm) | ______ | **Xong 05/12** |
| 3 | Xác nhận Q1–Q3 với đặc tả; sửa Report 3 hoặc code nếu lệch | ______ | ___/12 |
| 4 | Quay lại cảnh B6, B7, C2, C3 sau khi sửa D1–D4, và quay video bổ sung 3–4 phút cho các ngoại lệ ở mục 5 (đơn 2 farm, voucher, MSG118, MSG88, MSG-CO-04, bấm hai lần, hết 15 phút) | ______ | ___/12 |
| 5 | Sửa Report 5.3: 11 case "Not run", cập nhật ST-PUR-021 và 049 thành Passed, ST-PUR-035 | ______ | ___/12 |
| 6 | Gửi thầy: video, kịch bản, báo cáo review này, plan cập nhật | ______ | ___/12 |
