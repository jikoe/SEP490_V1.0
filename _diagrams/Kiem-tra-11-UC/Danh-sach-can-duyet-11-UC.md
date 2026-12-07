# Danh sách cần duyệt: 11 UC

**Cách dùng file này**
- Mỗi dòng là một việc **chưa làm**, chờ bạn quyết định.
- Ghi quyết định vào cột **"Duyệt"**: `OK` (làm theo đề xuất), `Không`, hoặc ghi lựa chọn khác.
- Sau khi bạn duyệt, mình mới sửa Report 3, Report 5, code hoặc cấu hình.

**Nguồn đối chiếu**
- Report 3: bản Drive sửa lần cuối 02/12/2026.
- Report 5.1, 5.2: bản 29/11. Report 5.3: bản 27/11. Report 5.4: bản 25/11.
- Code: nhánh `main`, commit `c5d22b7`. Dùng một bản checkout riêng trong scratchpad; nhánh đang làm việc của bạn (`Huy`) không bị đổi.
- Nguồn ngoài: liệt kê ở mục 5.

**Lưu ý về nhánh:** lúc 21:58 ngày 03/12, thư mục dự án được chuyển từ `main` sang `Huy` (`b7b7018`, cũ hơn `main`). GitHub Desktop đã tự cất các file chưa commit vào stash:
- stash "On Huy": `Tong-hop-UC-theo-nhan-xet-hoi-dong.md/.html/.docx`, `Hoan-hang-va-dong-kiem.md`.
- stash "On main": `Kiem-tra-11-UC/00-Tong-quan.md`, `01-UC-ADM-03.md`.

Các file này **không mất**. Chuyển lại nhánh tương ứng trong GitHub Desktop thì sẽ được khôi phục. File `00-Tong-quan.md` đang có trên nhánh `Huy` là file rỗng.

Ký hiệu loại việc: **TL** = sửa tài liệu (Report 3), **TEST** = sửa Report 5 hoặc thêm test, **CODE** = sửa code, **CFG** = cấu hình, **QĐ** = quyết định nghiệp vụ.

## 1. Tóm tắt theo UC

| UC | Có trong nhận xét? | Code so với đặc tả | Test trong code (chạy 03/12) | Số việc cần duyệt |
|---|---|---|---|---|
| UC-ADM-03 Manage User Account Status | Không | Khớp; 1 lệch nhỏ (BR-UM-06) | Unit + Integration pass | 6 |
| UC-ADM-05 Manage Product Categories | Không | Khớp | Unit + Integration pass | 4 |
| UC-RC-02 Checkout and Place Retail Order | **Có** (ý 10; ý 8 gián tiếp) | Các lỗi code trước đây đã sửa trên `main`; tài liệu còn 5 điểm | Unit + Integration pass | 7 |
| UC-AUTH-07 Reset Password | Không | Khớp đặc tả; thiếu 2 biện pháp an toàn mà OWASP khuyến nghị | Pass trên `main` (lỗi trên `Huy`, G7) | 4 |
| UC-AUTH-08 Verify Email OTP | Không | Khớp; OTP chỉ lưu trong bộ nhớ | Pass trên `main` (lỗi trên `Huy`, G7) | 2 |
| UC-CS-01 Resolve Complaint | **Có** (ý 1, ý 6) | Ý 6 đã làm (UC-CS-02 mới); ý 1 chưa làm | Unit + Integration pass | 3 |
| UC-FIN-03 Process Refund | **Có** (ý 1, 6, 8) | Code đã nhận hoàn tiền từ chấm dứt hợp đồng; đặc tả chưa ghi | Unit + Integration pass | 4 |
| UC-PS-01 Manage Platform Vouchers | Không | Khớp; 2 quy tắc chỉ có trong code | Unit pass; 1 integration lỗi, nghi do môi trường (X1) | 3 |
| UC-ADM-01 View Platform Dashboard | Không | Khớp; 2 điểm lệch nhỏ; thiếu hàng đợi việc của chính Administrator | Unit + Integration pass | 4 |
| UC-ADM-09 Manage Subscription Tiers | Không | Khớp; 3 giới hạn chỉ có trong code | Unit + Integration pass | 2 |
| UC-FIN-05 Manage Platform Fees | Không | Khớp; 1 message chỉ có trong code | Unit pass; 1 integration lỗi do hỏng mã hóa dữ liệu test (G6) | 3 |

**Tổng cộng: 50 việc cần duyệt.** Gồm 42 việc theo UC ở trên, 7 việc chung (G1–G7) và 1 việc về test môi trường (X1, mục 3).

**Áp dụng cho cả 11 UC (ý 10 của Hội đồng):** Primary Actor viết lúc "System Administrator", lúc "Administrator" (ADM-01, 03, 05, 09). Nhiều Postconditions chỉ mô tả luồng chính.

## 2. Danh sách cần duyệt

### 2.0 Chung cho nhiều UC

| # | Loại | Vấn đề | Đề xuất | Duyệt |
|---|---|---|---|---|
| G1 | TL | Primary Actor của UC-ADM-01, 03, 05, 09 và §III.4.1.1 ghi "System Administrator"; §4.2, BR và các màn hình khác ghi "Administrator" | Thống nhất thành "Administrator" | |
| G2 | TL | Postconditions của UC-ADM-03 và UC-ADM-05 chỉ mô tả trường hợp Suspend / Create | Viết đủ các kết quả (Suspend, Reactivate, Unlock; Create, Edit, Activate/Deactivate, Delete/Archive) và trường hợp thất bại | |
| G3 | TEST | Round 2 và Round 3 của Report 5.1 và 5.2 đều để Pending cho mọi UC | Xác nhận nhóm có chạy Round 2/3 không. Nếu không thì ghi "N/A" và lý do để Hội đồng không hỏi | |
| G4 | TEST | Report 5.2 không ghi biến `AGRISUSTAIN_TEST_SQL_SERVER`. Không đặt biến này thì các integration test SQL/HTTP bị **Skip** chứ không báo lỗi | Thêm vào phần môi trường test của Report 5.2 và README test | |
| G5 | CFG | `appsettings.Development.json` trỏ tới `Server=localhost`, `sa`/`123`, nhưng máy này chỉ có LocalDB. API không chạy được để test màn hình | Đổi chuỗi kết nối local sang `(localdb)\MSSQLLocalDB` (chỉ máy này, không commit), hoặc cài SQL Server | |
| G6 | CODE | Trên `main`, file `tests/Integration/UseCaseApi/ApiHost.cs` bị lỗi mã hóa tiếng Việt từ lần merge gần nhất (ví dụ "Hà Nội" thành "HĂ  Ná»™i", "Cải bó xôi" thành "Cáº£i bĂ³ xĂ´i"). Đây là file duy nhất bị lỗi trong repo | Khôi phục các chuỗi tiếng Việt về UTF-8 đúng (lấy lại từ bản trên nhánh `Huy`) | |
| G7 | TEST | Trên nhánh `Huy`, toàn bộ integration test HTTP của UC-AUTH-07/08 (và test MSG-UM-11 của UC-ADM-03) trả lỗi 500, vì test host thiếu đăng ký `IRefreshTokenService`. `main` đã sửa | Không cần sửa nếu nhóm lấy `main` làm bản chính; nếu tiếp tục làm trên `Huy` thì cần merge `main` vào | |

### 2.1 UC-ADM-03 Manage User Account Status

Chi tiết trong `01-UC-ADM-03.md`, đang nằm ở stash "On main".

| # | Loại | Vấn đề | Đề xuất | Duyệt |
|---|---|---|---|---|
| A1 | TL | BR-UM-06 ghi tạm ngưng chặn phiên "immediately", nhưng access token chỉ bị chặn sau tối đa **10 giây** (cache, `Program.cs:335-345`) | Sửa BR-UM-06 thành "trong vòng 10 giây" (hoặc sửa code xóa cache khi tạm ngưng) | |
| A2 | TL | Màn hình có 2 thông báo không nằm trong danh sách message: tài khoản của chính mình; tài khoản staff/Admin chỉ xem | Thêm MSG-UM-15, MSG-UM-16 vào Report 3; sửa câu cho staff để nói rõ vẫn Mở khóa được khi đang bị khóa | |
| A3 | CFG/TEST | TC-SEC-004 ghi địa chỉ hỗ trợ `support@agrisustain.vn`, nhưng `Support__Email` trong `.env` để trống, nên hệ thống dùng địa chỉ gửi Gmail | Bạn cho biết địa chỉ thật, mình điền cấu hình hoặc sửa TC | |
| A4 | TEST | Report 5.3 không có system test cho UC-ADM-03 | Thêm workflow khoảng 6 TC: tạm ngưng → đăng nhập bị chặn → phiên cũ bị từ chối → kích hoạt lại → khóa 5 lần sai → Admin mở khóa | |
| A5 | CODE | BR-UM-04 tính độ dài 500 ký tự **sau khi trim**, nhưng validator tính trước khi trim | Sửa 1 dòng trong `AccountActionValidator` và thêm 1 unit test | |
| A6 | TEST | Report 5.1: UTC-ADM03-48 đến 51 vẫn ghi Pending, dù test đã có trong code và pass | Cập nhật Round 1 = Passed, ngày 03/12/2026 | |

### 2.2 UC-ADM-05 Manage Product Categories

| # | Loại | Vấn đề | Đề xuất | Duyệt |
|---|---|---|---|---|
| C1 | TL | Luồng của UC không nhắc BR-CAT-05: lưu trữ danh mục thì kết thúc chính sách phí theo danh mục đó (code đã làm: `EndCategoryFeePoliciesAsync`) | Thêm tham chiếu BR-CAT-05 vào AF Delete | |
| C2 | TEST | Report 5.1: phần thống kê ghi Round 1 = 25 Passed / 0 Pending, nhưng 3 dòng UTC-ADM05-26 đến 28 ghi Pending. #26 đã có unit test; #27, #28 đã có trong integration test (`SqlUseCaseTests`) và đều pass | Cập nhật 3 dòng thành Passed (ghi #27, #28 là kiểm tra mức SQL) và sửa ô thống kê | |
| C3 | QĐ/CODE | BR-CAT-01 yêu cầu sắp xếp tên theo bảng chữ cái, nhưng cột `CategoryName` dùng collation `SQL_Latin1_General_CP1_CI_AS`, không đúng thứ tự tiếng Việt (ví dụ chữ "Đ" có thể bị xếp sai chỗ) | (a) Đổi collation cột sang `Vietnamese_CI_AS`; (b) giữ nguyên và ghi là hạn chế. Đề xuất **(b)** vì danh mục ít, rủi ro thấp | |
| C4 | TEST | Report 5.3 không có system test cho UC-ADM-05 | (a) Thêm 3–4 TC: tạo → Farmer chọn được → ngừng hoạt động → Farmer không chọn được; (b) giữ nguyên | |

### 2.3 UC-RC-02 Checkout and Place Retail Order (có trong nhận xét)

**Vấn đề theo nhận xét Hội đồng**
- Ý 10: UC có hai tên khác nhau trong cùng tài liệu.
- Ý 8 (pre-order): checkout đang chủ động loại dòng pre-order (`CheckoutService.cs:375`). Điều này chỉ cần sửa nếu nhóm mở pre-order cho khách lẻ; đề xuất trước đây là chỉ cho WholesaleBuyer.

**Đã sửa trên `main`:** đóng hộp xác nhận khi báo giá hết hạn hoặc giá/phí thay đổi; đưa khách về giỏ hàng khi gặp MSG88 (`checkout.html:1296-1304`). Đây là nguyên nhân hai case Failed ST-PUR-021 và ST-PUR-049 trong Report 5.3.

| # | Loại | Vấn đề | Đề xuất | Duyệt |
|---|---|---|---|---|
| R1 | TL | §4.2 ghi "Place Retail Order"; §II.6.2 và Screen List ghi "Checkout and Place Retail Order" | Thống nhất thành "Checkout and Place Retail Order" | |
| R2 | TL | Bước 7 dẫn "(GBR-17)" cho thời hạn của bảng tóm tắt, nhưng GBR-17 là quy tắc voucher. Không có BR nào ghi thời hạn 5 phút mà code đang dùng | Thêm BR mới "báo giá có hiệu lực 5 phút" và sửa tham chiếu | |
| R3 | TL | §6.1.1 ghi phương thức thanh toán "SePay (default) and VietQR"; code và UC-RC-03 chỉ có SePay (VietQR chỉ là định dạng mã QR) | Sửa thành "Chuyển khoản ngân hàng qua SePay (mã VietQR)" | |
| R4 | TL | GBR-16 và Postconditions không ghi thời hạn giữ hàng 15 phút (chỉ UC-RC-03 nhắc tới) | Ghi "15 phút sau khi đặt" vào GBR-16 | |
| R5 | TL | AF bước 11 (MSG-CO-04) không ghi hộp xác nhận có đóng hay không; code `main` đã đóng | Thêm "đóng hộp xác nhận, hiện MSG-CO-04, tính lại bước 4–7" | |
| R6 | TL | Code có 4 hành vi chưa có trong đặc tả: lấy hàng theo FEFO; giá bán phải > 0 và ≤ giá gốc; lỗi `POINT_POLICY_UNAVAILABLE`; cùng báo giá nhưng key mới vẫn trả đơn cũ (chi tiết trong `PurchaseFlow/Doi-chieu-UC-RC-02-dac-ta-va-code.md`) | Bổ sung vào GBR-13, DBR-23, DBR-32 và danh sách message | |
| R7 | TEST | Report 5.3: ST-PUR-021 và ST-PUR-049 vẫn ghi Failed dù code `main` đã sửa | Chạy lại 2 case trên `main` rồi cập nhật kết quả. Cần làm G5 trước để chạy được giao diện | |

### 2.4 UC-AUTH-07 Reset Password

| # | Loại | Vấn đề | Đề xuất | Duyệt |
|---|---|---|---|---|
| P1 | QĐ/CODE | Đặt lại mật khẩu xong, các phiên đăng nhập cũ (refresh token) **không bị thu hồi** (`PasswordResetService.cs:205-222`). OWASP khuyến nghị buộc đăng nhập lại sau khi đổi mật khẩu. Report 3 không nói gì | Thu hồi mọi refresh token của tài khoản sau khi đặt lại; thêm vào BR-OTP-03 và một test | |
| P2 | QĐ/CODE | Không gửi email báo "mật khẩu đã được thay đổi". OWASP khuyến nghị gửi thông báo này (không kèm mật khẩu) | Thêm email thông báo; ghi vào UC-AUTH-07 bước 7 | |
| P3 | QĐ | Đặt lại mật khẩu không xóa khóa tạm thời do đăng nhập sai (BR-UM-09). Người dùng vừa đặt lại vẫn phải chờ hết 15 phút | (a) Xóa khóa tạm sau khi đặt lại thành công; (b) giữ nguyên và ghi rõ vào UC. Đề xuất **(a)** | |
| P4 | TEST | Report 5.2 có 13 TC cho UC-AUTH-07 nhưng chưa có TC nào cho P1–P3 (nếu P1–P3 được duyệt) | Thêm TC tương ứng khi làm P1–P3. Integration test hiện có pass trên `main` (lỗi trên `Huy` xem G7) | |

### 2.5 UC-AUTH-08 Verify Email OTP

| # | Loại | Vấn đề | Đề xuất | Duyệt |
|---|---|---|---|---|
| O1 | QĐ/TL | Mã OTP và phiên đặt lại mật khẩu chỉ lưu **trong bộ nhớ** (`InMemoryOtpChallengeStore`, đăng ký trong `Program.cs:184`). Khởi động lại API là mất hết mã đang chờ, và không chạy được nhiều instance. Report 3 không ghi | (a) Ghi vào Report 3 như một hạn chế đã biết (đủ cho đồ án); (b) chuyển sang lưu trong DB. Đề xuất **(a)** | |
| O2 | TL | NIST SP 800-63B không coi email là kênh xác thực ngoài băng (out-of-band). AgriSustain chỉ dùng OTP email để **xác minh quyền sở hữu email**, không dùng làm yếu tố đăng nhập | Thêm một câu vào UC-AUTH-08 để phân biệt, tránh bị hỏi | |

### 2.6 UC-CS-01 Resolve Complaint (có trong nhận xét)

**Đã làm sau nhận xét:** Report 3 đã có UC-WB-06 Terminate Offtake Contract và UC-CS-02 Resolve Contract Termination Request. Code `main` có `OfftakeTerminationService`, `OfftakeReviewService` và bảng `ContractTerminationReview` (ý 6).

**Chưa làm:** ý 1, khách từ chối nhận hàng lỗi ngay khi giao. Report 3 và code đều không có trạng thái hay luồng "từ chối nhận".

| # | Loại | Vấn đề | Đề xuất | Duyệt |
|---|---|---|---|---|
| S1 | QĐ | Ý 1 chưa được xử lý ở đâu cả | Làm theo phương án đã đề xuất trong báo cáo nhận xét: UC-RC-08 Confirm or Refuse Delivery; khiếu nại loại "Refused at delivery" vào UC-CS-01 không cần chờ Delivered; hoàn 100% khi lỗi người bán, trừ phí ship hai chiều khi lý do của khách; không tự cộng lại tồn kho | |
| S2 | TL | UC-CS-01 và UC-CS-02 cùng actor Customer Support, nhưng UC-CS-01 không nói rõ ranh giới với UC-CS-02 | Thêm một câu vào Preconditions của UC-CS-01: yêu cầu chấm dứt hợp đồng B2B được xử lý ở UC-CS-02 | |
| S3 | TEST | Report 5.3 sheet Order_Refund 75/75 Passed, nhưng là bản 27/11, trước khi `main` thay đổi `ComplaintResolutionService` và thêm `CustomerComplaintService` | Chạy lại Order_Refund trên `main` (cần G5) | |

### 2.7 UC-FIN-03 Process Refund (có trong nhận xét)

| # | Loại | Vấn đề | Đề xuất | Duyệt |
|---|---|---|---|---|
| F1 | TL | Description và Normal Flow chỉ nói "complaint refund to the RetailCustomer". Trên `main`, Refund Processing còn nhận hoàn tiền từ chấm dứt hợp đồng B2B (cọc/tạm ứng cho WholesaleBuyer, `RefundRepository.cs`, `OfftakeTermination.cs`). AF bước 3 lại nhắc WholesaleBuyer và "rejected seller order" (thuộc UC-FIN-09) | Viết lại Description và bước 4: nguồn hoàn tiền gồm (1) quyết định khiếu nại UC-CS-01, (2) quyết định chấm dứt UC-CS-02 hoặc chấm dứt theo thỏa thuận UC-WB-06; bỏ "rejected seller order" vì thuộc UC-FIN-09 | |
| F2 | QĐ | Ý 1 (từ chối nhận) và ý 8 (hoàn cọc pre-order) sẽ tạo thêm nguồn hoàn tiền mới cho UC này | Chờ quyết định S1 và quyết định pre-order (UC-FAR-12, UC-WB-04) | |
| F3 | TL | Bước 9 đóng "linked complaint" nhưng không nói gì với yêu cầu chấm dứt hợp đồng khi hoàn tiền xong | Thêm: hoàn tiền chấm dứt thành công thì cập nhật trạng thái quyết toán của yêu cầu chấm dứt (`FinanceStatus`) | |
| F4 | TEST | 5.1 (20 TC) và 5.2 (15 TC) chưa có TC nào cho hoàn tiền từ chấm dứt hợp đồng | Thêm TC cho nguồn hoàn tiền B2B | |

### 2.8 UC-PS-01 Manage Platform Vouchers

| # | Loại | Vấn đề | Đề xuất | Duyệt |
|---|---|---|---|---|
| V1 | TL | Code giới hạn tên voucher ≤ 150 ký tự, mô tả ≤ 500 ký tự (`SaveVoucherRequestValidator`); BR-PV không ghi | Bổ sung vào BR-PV-01 hoặc §III màn hình voucher | |
| V2 | TL | BR-PV-04 cấm ngày bắt đầu trong quá khứ; code cho phép lệch **1 phút** (tránh lỗi do thời gian gửi request). BR-PV-06 ghi Expired/Exhausted "set by the system, scheduled", nhưng code tính trạng thái khi đọc dữ liệu, không có job | Ghi rõ dung sai 1 phút; sửa BR-PV-06 thành "trạng thái được tính theo thời gian và số lượt khi hiển thị" | |
| V3 | TEST | UTC-PS01-24 (mã voucher đã xóa không được dùng lại) vẫn Pending, chưa có test tự động. Code đã xử lý bằng cách tìm mã cũ trong lịch sử audit (`VoucherRepository.cs:108-128`) | Viết thêm 1 unit test cho #24 | |

### 2.9 UC-ADM-01 View Platform Dashboard and Pending Work

| # | Loại | Vấn đề | Đề xuất | Duyệt |
|---|---|---|---|---|
| D1 | TL | BR-DB-02 định nghĩa tỷ lệ hủy là seller order "Cancelled"; code tính cả "Rejected" (Farmer từ chối) (`PlatformDashboardRepository.cs:16`) | Sửa BR-DB-02: Cancelled hoặc Rejected | |
| D2 | TL | Bước 3 ghi "without pagination"; code chỉ trả tối đa **200** dòng việc chờ, phần tóm tắt vẫn đếm đủ | Ghi giới hạn 200 dòng vào bước 3 | |
| D3 | QĐ/CODE | BR-DB-03 chỉ có 4 hàng đợi (KYC, sản phẩm, khiếu nại, hoàn tiền). Không có hàng đợi của **chính Administrator** (duyệt chính sách phí, UC-FIN-05 bước 8, màn `fee-approvals.html`), cũng không có yêu cầu chấm dứt hợp đồng chờ Customer Support (UC-CS-02) và hoàn tiền bị từ chối đơn chờ Finance (UC-FIN-09) | Thêm 3 hàng đợi này vào dashboard và BR-DB-03 | |
| D4 | TEST | Report 5.3 không có system test cho UC-ADM-01; 5.1 chỉ có 9 TC, 5.2 có 5 TC | (a) Thêm TC cho công thức KPI có số liệu mẫu; (b) giữ nguyên | |

### 2.10 UC-ADM-09 Manage Subscription Tiers

| # | Loại | Vấn đề | Đề xuất | Duyệt |
|---|---|---|---|---|
| T1 | TL | Code có 3 giới hạn mà BR-ST-01 không ghi: thời hạn ≤ **3650 ngày**; giá < **10 tỷ đồng**; giá phải là **số nguyên VNĐ** (`SubscriptionTierValidator`) | Bổ sung 3 giới hạn này vào BR-ST-01 | |
| T2 | TEST | Report 5.2 chỉ có 4 TC; chưa có TC kiểm tra "gói đang có người mua giữ nguyên điều khoản khi sửa gói" (BR-ST-03) ở mức SQL | Thêm 1 integration test cho BR-ST-03 | |

### 2.11 UC-FIN-05 Manage Platform Fees

| # | Loại | Vấn đề | Đề xuất | Duyệt |
|---|---|---|---|---|
| E1 | TL | Code dùng message `MSG-FEE-01` khi "Lưu nháp"; Report 3 không có message này | Thêm MSG-FEE-01 vào danh sách message | |
| E2 | TL | Bước 9 ghi hệ thống "tự động chuyển" Scheduled → Active và bản cũ → Expired; code tính trạng thái theo ngày hiệu lực khi đọc (`PlatformFees.cs:105-116`), không có job | Sửa câu chữ bước 9 cho đúng cách làm | |
| E3 | TL/QĐ | BR-FEE-06 ghi thuế khấu trừ "VAT 1% + PIT 0.5%, Decree 117/2025/ND-CP". Nghị định 117/2025 có hiệu lực từ 01/07/2025 và quy định sàn có chức năng thanh toán phải khấu trừ thuế theo tỷ lệ trên doanh thu (Điều 5 khoản 2). Mình **chưa xác nhận được** con số 1% / 0,5% từ văn bản gốc, và có nguồn nói đã có văn bản sửa đổi năm 2026 | Nhóm đối chiếu Điều 5 khoản 2 trên Thư viện Pháp luật trước khi bảo vệ; giữ nguyên nếu đúng | |

## 3. Kết quả chạy test trong code (03/12/2026)

Chạy trên bản checkout `main` (`c5d22b7`), với `AGRISUSTAIN_TEST_SQL_SERVER=(localdb)\MSSQLLocalDB`. Integration test tự tạo database riêng, không động vào DB `AgriSustain`.

| Bộ test | Tổng | Pass | Lỗi | Lỗi thuộc 11 UC |
|---|---|---|---|---|
| Unit (`tests/Unit`) | 1307 | 1281 | 26 | **0**. 26 lỗi thuộc hợp đồng bao tiêu (UC-FAR-08, UC-WB-05/06), đơn sỉ (UC-WB-03) và mùa vụ (UC-FAR-01) |
| Integration (`tests/Integration`) | 495 | 472 | 23 | 2 test, cả hai nhiều khả năng **không phải lỗi nghiệp vụ** (bảng dưới) |

Đếm unit test theo tên trên `main`, tất cả đều pass: ADM-03 40, ADM-05 39, RC-02 56, AUTH-07 14, AUTH-08 40, CS-01 27, FIN-03 20, PS-01 35, ADM-01 9, ADM-09 16, FIN-05 35.

**Integration test lỗi liên quan 11 UC**

| Test | UC | Nguyên nhân | Việc cần duyệt |
|---|---|---|---|
| IT-FIN05-03 "A completed partial refund reverses the refunded share of the fees" | FIN-05, FIN-03 | Test tìm sản phẩm `"Cà chua"`, nhưng dữ liệu mẫu trong `ApiHost.cs` đã bị hỏng mã hóa thành `"CĂ  chua"`, nên `Single(...)` không tìm thấy. **Do lỗi G6, không phải lỗi nghiệp vụ** | Sửa G6 rồi chạy lại |
| IT-PS01-15 "A voucher deactivated while the order awaits payment keeps its discount" | PS-01 (phụ thuộc thanh toán SePay) | Đơn vẫn ở PendingPayment sau webhook SePay. Cùng lúc có 4 test webhook SePay khác cũng lỗi, có test trả 401 Unauthorized. File `.env` trên máy có `Payment__SePay__WebhookApiKey` và số tài khoản thật, và `Program.cs:38` nạp `.env`; nhiều khả năng các giá trị này ghi đè khóa test `sepay-test-key`. **Chưa xác nhận** | X1 bên dưới |
| IT UC-AUTH-03 #02 (ngoài 11 UC) | AUTH-03 | Cũng do lỗi mã hóa G6 (địa chỉ "Hà Nội") | Sửa G6 |

Integration test của UC-AUTH-07 và UC-AUTH-08 **pass trên `main`**. Lỗi 500 ở lần chạy trước chỉ xảy ra trên nhánh `Huy` (G7).

| # | Loại | Vấn đề | Đề xuất | Duyệt |
|---|---|---|---|---|
| X1 | TEST | 5 integration test webhook SePay (gồm IT-PS01-15) lỗi trên máy này, nghi do `.env` cục bộ ghi đè cấu hình test | Chạy lại các test này ở môi trường không có `.env` (hoặc tạm đổi tên `.env`) để xác nhận. Nếu vẫn lỗi thì là lỗi thật trong thay đổi SePay trên `main` (6 file, khoảng 690 dòng) | |

## 4. Đối chiếu Report 5 (tài liệu test)

| UC | 5.1 Unit (TC / Round 1) | 5.2 Integration (TC / Round 1) | 5.3 System | 5.4 NFR |
|---|---|---|---|---|
| UC-ADM-03 | 51 / 47 Passed, 4 Pending (#48–51, đã có test và pass) | 17 / 17 Passed | Không có | TC-SEC-003, TC-SEC-004 |
| UC-ADM-05 | 28 / 25 Passed, 3 Pending (#26–28, đã có test) | 17 / 17 Passed | Không có | Không |
| UC-RC-02 | 52 / 52 Passed | 25 / 25 Passed | WF-Retail-Purchase: 55 Passed, 3 Failed (ST-PUR-021, 049 thuộc RC-02, đã sửa code; ST-PUR-035 thuộc RC-01) | TC-SEC-016 (SePay) |
| UC-AUTH-07 | 20 / 20 Passed | 13 / 13 Passed | Không có workflow riêng | TC-SEC-017, TC-SEC-018 (mật khẩu) |
| UC-AUTH-08 | 22 / 22 Passed | 11 / 11 Passed | Farmer_B2B_KYC: ST-FR-KYC-003 | TC-SEC-014, TC-SEC-015 |
| UC-CS-01 | 26 / 26 Passed | 11 / 11 Passed | Order_Refund: 75 / 75 Passed (bản 27/11) | Không |
| UC-FIN-03 | 20 / 20 Passed | 15 / 15 Passed | Order_Refund | TC-SEC-019 (che số tài khoản) |
| UC-PS-01 | 24 / 23 Passed, 1 Pending (#24, chưa có test) | 16 / 16 Passed | Không có | Không |
| UC-ADM-01 | 9 / 9 Passed | 5 / 5 Passed | Không có | Không |
| UC-ADM-09 | 16 / 16 Passed | 4 / 4 Passed | Không có | Không |
| UC-FIN-05 | 27 / 27 Passed | 4 / 4 Passed | Không có | Không |

## 5. Nguồn tham khảo bên ngoài

| UC | Nguồn | Điểm dùng để đối chiếu |
|---|---|---|
| ADM-03 | OWASP WSTG, Testing for Weak Lock Out Mechanism | Ngưỡng khóa 5–10 lần; Administrator mở khóa thủ công là cách an toàn nhất |
| ADM-03 | Microsoft security baseline; TechTarget | 10 lần / 15 phút; ngưỡng 3–10 lần, khóa 15–30 phút là thông dụng |
| ADM-03, AUTH-07 | NIST SP 800-63B-4 (07/2025) | Bắt buộc giới hạn số lần xác thực sai; nên có cách chống khóa ác ý |
| ADM-03 | Shopee Blog, tài khoản bị khóa | Thông báo khi đăng nhập; có kênh kháng nghị |
| AUTH-07 | OWASP Forgot Password Cheat Sheet | Token dùng một lần; thông báo cho chủ tài khoản khi mật khẩu đổi; buộc xác thực lại sau khi đổi mật khẩu |
| AUTH-08 | NIST SP 800-63B (thảo luận OWASP ASVS #1046) | Email không được dùng làm kênh xác thực ngoài băng; chỉ dùng để xác minh email |
| ADM-09 | Stripe docs; Ghost; Heights | Đổi giá gói chỉ áp dụng cho người đăng ký mới; người cũ giữ giá cũ (khớp BR-ST-03) |
| PS-01 | Shopee (hướng dẫn tạo mã giảm giá cho người bán) | Các trường: loại giảm, mức giảm, đơn tối thiểu, tổng lượt, lượt mỗi người mua (khớp BR-PV-02/03) |
| FIN-05 | Nghị định 117/2025/NĐ-CP (MISA, EY, VCCI) | Sàn có chức năng thanh toán khấu trừ thuế thay hộ kinh doanh từ 01/07/2025, theo tỷ lệ trên doanh thu mỗi giao dịch |
| CS-01, FIN-03 | Shopee Đồng kiểm; Luật BVQLNTD 2023 | Dùng cho phương án ý 1 (đã dẫn trong báo cáo nhận xét) |

Đường dẫn:
- https://owasp.org/www-project-web-security-testing-guide/latest/4-Web_Application_Security_Testing/04-Authentication_Testing/03-Testing_for_Weak_Lock_Out_Mechanism
- https://techcommunity.microsoft.com/blog/microsoft-security-baselines/configuring-account-lockout/701040
- https://www.techtarget.com/searchsecurity/tip/Account-lockout-policy-Setup-and-best-practices-explained
- https://pages.nist.gov/800-63-4/sp800-63b/authenticators
- https://github.com/OWASP/ASVS/issues/1046
- https://cheatsheetseries.owasp.org/cheatsheets/Forgot_Password_Cheat_Sheet.html
- https://shopee.vn/blog/tai-khoan-shopee-bi-khoa/
- https://docs.stripe.com/billing/subscriptions/change-price
- https://forum.ghost.org/t/grandfathered-pricing-strategy-looking-for-experience-advice/59739
- https://ghn.vn/blogs/tip-ban-hang/bat-mi-cach-tao-ma-giam-gia-tren-shopee-tang-ty-le-chot-don
- https://amis.misa.vn/228691/moi-nghi-dinh-117-2025/
- https://www.ey.com/vi_vn/technical/tax/tax-and-law-updates/tin-nhanh-tu-van-thue-nhan-su-thang-6-nam-2025-nghi-dinh-117-ve-quan-ly-thue-doi-voi-hoat-dong-kinh-doanh-tren-nen-tang-thuong-mai-dien-tu-nen-tang-so
- https://vcci.com.vn/tin-tuc/san-giao-dich-thuong-mai-dien-tu-nop-thue-thay-cho-ho-kinh-doanh-tu-ngay-1-7

## 6. Những gì chưa làm và lý do

| Việc | Lý do |
|---|---|
| Chưa sửa Report 3, Report 5, code hay cấu hình | Mọi thay đổi chờ bạn duyệt |
| Chưa chạy lại system test (Report 5.3) trên giao diện | API không kết nối được DB trên máy này (G5) |
| Chưa đọc Report 4 (thiết kế) | Không nằm trong yêu cầu; file 36 MB |
| Chưa khôi phục các file trong stash GitHub Desktop | Khôi phục trên nhánh `Huy` có thể xung đột khi bạn chuyển nhánh trong GitHub Desktop; nên để bạn tự chuyển nhánh |
