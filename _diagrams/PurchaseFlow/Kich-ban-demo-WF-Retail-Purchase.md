# Kịch bản quay demo: WF-Retail-Purchase (Khách lẻ mua hàng)

Kịch bản này được viết lại **theo đúng video** `Meet_ghep_2026-12-05.mp4`. Mỗi cảnh ghi thời điểm trong video, thao tác và kết quả hiện trên màn hình. Ảnh minh họa của từng cảnh nằm trong thư mục `anh-video/`.

## 1. Thông tin chung

| Mục | Nội dung |
|---|---|
| Video | `Meet_ghep_2026-12-05.mp4`, dài 5 phút 15 giây, 1920×1080 |
| Hình thức | Chia sẻ màn hình trên Google Meet; video đã được ghép và cắt |
| Thời gian quay | 05/12/2026, từ 20:46 đến 20:59 (theo đồng hồ Meet). Đoạn 20:49–20:58 (Farmer chuẩn bị) đã bị cắt |
| Người trình bày | Nguyễn Văn Huy |
| Luồng | Tìm sản phẩm → Xem chi tiết và truy xuất → Giỏ hàng → Checkout → Thanh toán SePay → Farmer xử lý đơn → Khách nhận hàng → Đánh giá → Mở form khiếu nại |
| UC xuất hiện | UC-MKT-01, UC-MKT-02, UC-TRC-01, UC-RC-01, UC-RC-02, UC-RC-03, UC-FAR-03 (xem tồn kho), UC-FAR-06, UC-RC-04, UC-RC-05, UC-RC-06 (chỉ mở form) |

### 1.1 Tài khoản và dữ liệu dùng trong video

| Vai trò | Tài khoản | Tên hiển thị |
|---|---|---|
| Retail Customer | `retail1@agrisustain.vn` | Đỗ Mai Phương |
| Farmer | `farmer4` | Phạm Văn Cam (Hưng Yên), Vườn Cây Ăn Quả Đặc Sản Hưng Yên |

| Dữ liệu | Giá trị |
|---|---|
| Sản phẩm | Cam Vinh Hưng Yên Canh Tác Hữu Cơ, 55.000 đ/kg, giá sỉ 40.000 đ/kg từ 100 kg |
| Lô hàng | BATCH-HY-004, 990 kg, thu hoạch 10/07/2026, hạn 10/07/2027, chứng nhận VietGAP VG-2026-0004 |
| Địa chỉ giao | Số 12 Nguyễn Trãi, Phường Thượng Đình, Quận Thanh Xuân, Hà Nội; SĐT 0934000001 |
| Điểm thưởng | 450 điểm |
| Đơn tạo ra | `RC-15d21c123f274d87a3b98420b6a5173b`, 43.700 đ |

### 1.2 Trạng thái cần có trước khi quay (để quay lại giống video)

- [ ] Giỏ hàng của `retail1` đã có sẵn **1 kg Cam Vinh** (icon giỏ hiện số 1).
- [ ] `retail1` có địa chỉ đã lưu ở trên và có 450 điểm.
- [ ] Cam Vinh đang bán, tồn 990 kg.
- [ ] Mở sẵn hai tài khoản: `retail1` (khách) và `farmer4` (nông trại), mỗi tài khoản một cửa sổ, hoặc đăng xuất rồi đăng nhập lại như trong video.
- [ ] SePay nhận được tiền về máy (chạy ngrok để chuyển khoản thật), hoặc chuẩn bị lệnh gửi webhook giả lập.

---

## 2. Phân cảnh theo video

### Phần A. Khách tìm và xem sản phẩm (00:00 – 01:20)

| Cảnh | Thời điểm | Thao tác | Kết quả trên màn hình | UC / TC |
|---|---|---|---|---|
| A1 | 00:00–00:20 | Đăng nhập `retail1`, mở trang chủ Marketplace, cuộn xem danh sách | Trang "Nông Sản Việt" có danh mục, bộ lọc (khoảng giá, địa phương, chứng nhận, đánh giá), 5 sản phẩm đã duyệt, mỗi thẻ có giá, farm, tỉnh, chứng nhận, số sao. Giỏ hàng hiện số 1 | UC-MKT-01 · ST-PUR-001 |
| A2 | 00:21–00:30 | Gõ "cam" vào ô tìm kiếm | Hiện chip "Từ khóa: cam" và kết quả "1 sản phẩm": Cam Vinh Hưng Yên | UC-MKT-01 · ST-PUR-001 |
| A3 | 00:30–00:35 | Xóa từ khóa, quay lại danh sách đầy đủ | Danh sách 5 sản phẩm | UC-MKT-01 |
| A4 | 00:35–00:48 | Mở chi tiết Cam Vinh, cuộn xuống phần thông tin | Giá 55.000 đ/kg, nguồn gốc Hưng Yên, chứng nhận VietGAP, còn 990 kg, giá sỉ 40.000 đ/kg từ 100 kg, ô số lượng, nút "Thêm vào giỏ hàng". Bên dưới có mô tả, chứng nhận VG-2026-0004, thông số, lô BATCH-HY-004 và link "Xem truy xuất" | UC-MKT-02 · ST-PUR-002 |
| A5 | 00:49–01:05 | Bấm "Xem truy xuất" | Trang truy xuất: "Đã tìm thấy thông tin nguồn gốc", mã lô, nông trại, ngày thu hoạch, vùng sản xuất, "Hồ sơ truy xuất đã được xác minh", nhật ký canh tác, chứng chỉ VietGAP còn hiệu lực, thông tin người trồng | UC-TRC-01 |
| A6 | 01:05–01:20 | Quay lại trang chi tiết, để số lượng 1, bấm **"Thêm vào giỏ hàng"** | Nút chuyển trạng thái đang xử lý, sản phẩm được thêm vào giỏ | UC-MKT-02 · ST-PUR-003 |

### Phần B. Giỏ hàng và checkout (01:22 – 02:48)

| Cảnh | Thời điểm | Thao tác | Kết quả trên màn hình | UC / TC |
|---|---|---|---|---|
| B1 | 01:22–01:30 | Mở **Giỏ hàng** | Một dòng Cam Vinh **2 kg = 110.000 đ** (1 kg có sẵn cộng 1 kg vừa thêm được gộp vào cùng dòng), nhóm theo farm, ghi "Thêm vào giỏ chưa giữ hàng"; tóm tắt: 1 sản phẩm đã chọn, tạm tính 110.000 đ | UC-RC-01 · ST-PUR-004 |
| B2 | 01:31–01:37 | Bấm "−" để giảm còn 1 kg, bấm **"Tiến hành thanh toán"** | Mở trang checkout với dòng đã chọn | UC-RC-01 · ST-PUR-005 |
| B3 | 01:38–01:50 | Trang checkout tự điền địa chỉ đã lưu | Tóm tắt: tiền hàng 55.000 đ, phí giao (1 kiện, Goship) 15.700 đ, **tổng 70.700 đ**; "Giá giữ đến 20:52" (báo giá 5 phút); nút "Đặt hàng · 70.700 đ" | UC-RC-02 · ST-PUR-006 |
| B4 | 01:50–01:56 | Bấm **"+ Địa chỉ mới"** | Form địa chỉ trống, phí giao chuyển thành "Nhập địa chỉ", nút "Đặt hàng" bị tắt, có nhắc "Điền đủ người nhận, số điện thoại và địa chỉ…" | UC-RC-02 · ST-PUR-043 |
| B5 | 01:56–02:06 | Chọn lại địa chỉ đã lưu, đổi sang **"Giao nhanh nông sản"**, cuộn xuống phần kiện hàng và thanh toán | Báo giá được tính lại ("Giá giữ đến 20:53"), giao nhanh 15.700 đ, dự kiến giao đổi từ 8/12 thành 6/12. Phần thanh toán chỉ có "Chuyển khoản ngân hàng (SePay) – Tự động duyệt" và ô ghi chú | UC-RC-02 · ST-PUR-043 |
| B6 | 02:27–02:34 | Mở danh sách **voucher** | Hai voucher AGRISUSTAIN10K (đơn từ 50.000 đ) và AGRISUSTAIN20K (đơn từ 100.000 đ) đều báo "Chưa đủ giá trị đơn tối thiểu" (xem mục 3, lỗi D1). Không chọn voucher | UC-RC-02 |
| B7 | 02:35–02:42 | Nhập **450 điểm** | Thông báo MSG-CO-03 "Điểm thưởng vượt số dư hoặc mức giảm cho phép. Đơn này dùng tối đa 27 điểm."; tổng tiền về "—", nút "Đặt hàng" tắt | UC-RC-02 · ST-PUR-020 |
| B8 | 02:42–02:46 | Sửa thành **27 điểm** | Giảm điểm −27.000 đ, phí giao giữ nguyên 15.700 đ, **tổng 43.700 đ** = 55.000 + 15.700 − 27.000 | UC-RC-02 · ST-PUR-045 |
| B9 | 02:46–02:48 | Bấm **"Đặt hàng · 43.700 đ"**, rồi xác nhận | Hộp "Xác nhận đặt đơn bán lẻ: Đặt đơn 43.700 ₫ giao đến Đỗ Mai Phương (0934000001), địa chỉ …, thanh toán qua SePay, và giữ hàng để thanh toán?" với hai nút "Kiểm tra lại" và nút xác nhận (đổi thành "Đang đặt hàng…") | UC-RC-02 · ST-PUR-007 |

### Phần C. Thanh toán và theo dõi đơn (02:49 – 03:50)

| Cảnh | Thời điểm | Thao tác | Kết quả trên màn hình | UC / TC |
|---|---|---|---|---|
| C1 | 02:49–03:33 | Trang thanh toán mở ra; chuyển khoản theo mã QR | Nhãn "Chờ thanh toán · Mã đơn RC-15d21c…5173b", đồng hồ giữ hàng **14:56** đếm ngược; QR MB (Napas 247, VietQR); MB Bank, chủ tài khoản CONG TY CP NONG SAN VIET, số tài khoản 0000499456980, số tiền 43.700 đ, nội dung bắt buộc **RC15D21C123F274D87**, mỗi dòng có nút "Sao chép" | UC-RC-03 · ST-PUR-007 |
| C2 | 03:34–03:37 | Chờ SePay xác nhận | Khoảng 45 giây sau khi hiện QR: "Thành công! Thanh toán thành công!…", "Đã thanh toán thành công!", số tiền 43.700 đ, thời gian 20:49 05/12/2026; nút "Xem chi tiết đơn hàng" và "Tiếp tục mua hàng"; tự chuyển sang trang Đơn hàng | UC-RC-03 · ST-PUR-008 |
| C3 | 03:38–03:42 | Trang **Lịch sử mua hàng** | Đơn RC-15d21c… "Chờ xác nhận", 43.700 đ, ở đầu danh sách; có tab Tất cả / Hoàn thành / Đã hủy và ô tìm kiếm | UC-RC-04 · ST-PUR-009 |
| C4 | 03:42–03:50 | Bấm "Xem chi tiết" | Trạng thái Chờ xác nhận, "SePay · Đã thanh toán", dự kiến giao 20:48 06/12/2026, lô BATCH-HY-004, 1 kg × 55.000 đ; tạm tính 55.000, phí giao 15.700, giảm giá −27.000, tổng 43.700 đ; hành trình 2 mốc (tạo đơn 20:48, thanh toán 20:49); ghi chú khiếu nại trong 48 giờ kể từ lúc giao | UC-RC-04 · ST-PUR-009 |

*(Video cắt đoạn 20:49 → 20:58.)*

### Phần D. Farmer xử lý đơn (03:51 – 04:25)

| Cảnh | Thời điểm | Thao tác | Kết quả trên màn hình | UC / TC |
|---|---|---|---|---|
| D1 | 03:51–03:56 | Đăng nhập `farmer4`, mở **Quản lý sản phẩm** | Cam Vinh tồn **989 kg** (990 − 1 kg vừa bán), Đã duyệt, Đang hiển thị | UC-FAR-03 · ST-PUR-009 |
| D2 | 03:57–04:05 | Mở **Xử lý đơn hàng** | Đơn của nông trại `RC-15d21c…5173b-1` (đơn tổng RC-15d21c…), khách Đỗ Mai Phương, "Đã xác minh thanh toán", 43.700 đ, trạng thái Chờ xác nhận; bấm "Xem và xử lý" | UC-FAR-06 |
| D3 | 04:05–04:12 | Bấm **"Xác nhận đơn"** | Chi tiết đơn ghi "Đã xác minh thanh toán · Đã có phân bổ hàng hợp lệ"; trạng thái thành **Đang chuẩn bị** (20:58, confirm) | UC-FAR-06 |
| D4 | 04:12–04:18 | Bấm **"Đánh dấu sẵn sàng giao"** | Trạng thái **Sẵn sàng giao** (ready) | UC-FAR-06 |
| D5 | 04:18–04:25 | Bấm **"Bắt đầu giao mô phỏng"** | Thông báo "Đã bắt đầu giao hàng mô phỏng…"; trạng thái **Đang giao** (dispatch), "Đã xuất giao hàng"; nút "Từ chối đơn hàng" bị khóa | UC-FAR-06 |

### Phần E. Khách nhận hàng, đánh giá, khiếu nại (04:26 – 05:15)

| Cảnh | Thời điểm | Thao tác | Kết quả trên màn hình | UC / TC |
|---|---|---|---|---|
| E1 | 04:26–04:33 | Farmer đăng xuất; đăng nhập lại `retail1@agrisustain.vn` | Về trang chủ Marketplace | — |
| E2 | 04:34–04:47 | Menu tài khoản → "Đơn hàng của tôi" → "Xem chi tiết" | Trạng thái **Đang vận chuyển**; hành trình 5 mốc (tạo đơn, thanh toán, confirm, ready, dispatch); bấm **"✓ Đã nhận được hàng"** | UC-RC-04 |
| E3 | 04:48–04:52 | Quay lại danh sách | Thông báo "Đã xác nhận nhận hàng. Đơn đã hoàn thành, bạn có thể đánh giá sản phẩm."; trạng thái **Hoàn thành**; xuất hiện nút "Gửi khiếu nại" và "Đánh giá" | UC-RC-04 |
| E4 | 04:52–04:57 | Bấm **"Đánh giá"**, chọn số sao, viết nhận xét, gửi | Trang "Đánh giá sản phẩm" (thông tin sản phẩm, đơn, lưu ý khi đánh giá) → "Đã lưu đánh giá. Đánh giá của bạn đã được gửi thành công." *(Phần chọn sao và gõ nhận xét diễn ra rất nhanh hoặc đã bị cắt trong video)* | UC-RC-05 |
| E5 | 04:57–05:07 | Về danh sách, bấm **"Gửi khiếu nại"** | Nút "Đánh giá" đã ẩn. Form khiếu nại: chọn sản phẩm, lý do (Sản phẩm không đúng mô tả / bị hư hỏng / Giao thiếu hàng / Khác), mô tả, **ảnh và video bắt buộc** (1–4 ảnh, 1 video MP4), lưu ý gửi trong 48 giờ sau khi giao. Chọn "Khác" nhưng **không gửi** (nút "Gửi khiếu nại" vẫn tắt vì chưa đủ thông tin) | UC-RC-06 |
| E6 | 05:08–05:15 | Mở lại chi tiết đơn | Hoàn thành; dòng sản phẩm có "✓ Đã đánh giá"; hành trình 6 mốc, mốc cuối "Người mua xác nhận đã nhận hàng" (20:59); nút "Sửa đánh giá" và "Gửi khiếu nại" | UC-RC-04, UC-RC-05 |

---

## 3. Những điểm cần lưu ý khi quay lại

| # | Cảnh | Vấn đề thấy trong video | Nên làm khi quay lại |
|---|---|---|---|
| 1 | B6 | Voucher 10K báo "Chưa đủ giá trị đơn tối thiểu" dù đơn 55.000 đ ≥ 50.000 đ. Nguyên nhân thật: `retail1` đã dùng voucher này (giới hạn 1 lần/khách), nhưng giao diện hiện sai lý do | Sửa câu thông báo (lỗi D1 trong báo cáo review) hoặc dùng tài khoản chưa dùng voucher và đơn ≥ 100.000 đ để demo voucher hợp lệ |
| 2 | B7 | Nhập 450 điểm bị báo lỗi. Nút "Dùng hết" cũng điền 450 (toàn bộ số dư), không phải mức tối đa cho phép | Nói rõ đây là demo ngoại lệ MSG-CO-03, hoặc sửa nút "Dùng hết" (lỗi D2) |
| 3 | C2 | Đầu trang thanh toán thành công vẫn ghi "⏳ Chờ thanh toán" | Sửa nhãn (lỗi D3) trước khi quay lại |
| 4 | — | Đơn chỉ có 1 sản phẩm của 1 farm, không thấy tách đơn và phí giao theo từng farm | Thêm 1 sản phẩm của farm khác (ví dụ Gạo ST25 của farmer3) |
| 5 | — | Chưa demo các ngoại lệ quan trọng: giá đổi (MSG118), sản phẩm bị ẩn lúc đặt (MSG88), báo giá hết hạn (MSG-CO-04), bấm đặt 2 lần, hết 15 phút giữ hàng | Quay thêm một video ngắn 3–4 phút cho các ngoại lệ |
| 6 | E4 | Không thấy rõ bước chọn sao và gõ nhận xét | Quay chậm lại bước này |

## 4. Lời dẫn gợi ý (đọc kèm khi quay)

1. **A1–A3:** "Khách hàng đăng nhập, xem Marketplace. Chỉ sản phẩm đã duyệt và đang bán mới được hiển thị. Em tìm thử từ khóa 'cam'."
2. **A4–A5:** "Trang chi tiết có giá lẻ, giá sỉ, tồn kho, chứng nhận và lô hàng. Bấm Xem truy xuất để thấy nguồn gốc lô BATCH-HY-004."
3. **B1–B2:** "Thêm cùng sản phẩm thì giỏ hàng gộp vào một dòng, không tạo dòng mới. Em giảm còn 1 kg rồi thanh toán."
4. **B3–B5:** "Phí giao lấy từ Goship theo từng kiện. Báo giá có hiệu lực 5 phút. Đổi địa chỉ hoặc hình thức giao thì hệ thống tính lại."
5. **B7–B8:** "Điểm chỉ giảm tối đa 50% tiền hàng sau voucher và không giảm phí giao. Nhập quá thì hệ thống báo số điểm tối đa, ở đây là 27 điểm."
6. **B9–C2:** "Xác nhận đặt hàng thì hệ thống giữ hàng 15 phút và tạo mã QR SePay. Khi tiền về, SePay báo cho hệ thống và đơn tự chuyển sang đã thanh toán."
7. **D1–D5:** "Phía nông trại, tồn kho đã giảm từ 990 còn 989 kg. Farmer xác nhận đơn, đánh dấu sẵn sàng giao rồi bắt đầu giao."
8. **E2–E6:** "Khách xác nhận đã nhận hàng, đơn hoàn thành. Lúc này khách được đánh giá sản phẩm và gửi khiếu nại trong 48 giờ, kèm ảnh và video bắt buộc."

## 5. Ảnh minh họa theo cảnh

| Cảnh | Ảnh |
|---|---|
| A1 | ![](anh-video/01-trang-chu.jpg) |
| A2 | ![](anh-video/02-tim-kiem-cam.jpg) |
| A4 | ![](anh-video/03-chi-tiet-san-pham.jpg) |
| A5 | ![](anh-video/04-truy-xuat-nguon-goc.jpg) |
| B1 | ![](anh-video/05-gio-hang.jpg) |
| B3 | ![](anh-video/06-checkout-bao-gia.jpg) |
| B6 | ![](anh-video/07-voucher.jpg) |
| B7 | ![](anh-video/08-diem-vuot-muc.jpg) |
| B8 | ![](anh-video/09-tong-43700.jpg) |
| B9 | ![](anh-video/10-hop-xac-nhan.jpg) |
| C1 | ![](anh-video/11-trang-thanh-toan-qr.jpg) |
| C2 | ![](anh-video/12-thanh-toan-thanh-cong.jpg) |
| C3 | ![](anh-video/13-lich-su-mua-hang.jpg) |
| C4 | ![](anh-video/14-chi-tiet-don-khach.jpg) |
| D1 | ![](anh-video/15-farmer-ton-kho-989.jpg) |
| D2 | ![](anh-video/16-farmer-danh-sach-don.jpg) |
| D5 | ![](anh-video/17-farmer-dang-giao.jpg) |
| E2 | ![](anh-video/18-khach-da-nhan-hang.jpg) |
| E3 | ![](anh-video/19-don-hoan-thanh.jpg) |
| E4 | ![](anh-video/20-da-luu-danh-gia.jpg) |
| E5 | ![](anh-video/21-form-khieu-nai.jpg) |
| E6 | ![](anh-video/22-chi-tiet-cuoi.jpg) |
