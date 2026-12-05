# Báo cáo thực hiện kết quả duyệt: 11 UC

**Căn cứ:** kết quả duyệt ngày 03/12/2026 (38 Duyệt, 10 Khác, 2 Từ chối) cho file `Danh-sach-can-duyet-11-UC`.
**Code:** nhánh `Huy` trên máy, đã fast-forward lên `main` (`c5d22b7`). Mọi thay đổi chưa commit, chưa push.
**Report 3:** đã sửa trực tiếp trên Google Docs, link giữ nguyên.
**Report 5.1–5.4:** chưa sửa được trên Drive (lý do ở mục 3). Mục 3 liệt kê chi tiết cần sửa gì, ở sheet nào, dòng nào, cột nào.

## 1. Tóm tắt theo từng mục

| Mục | Quyết định | Kết quả | Ghi chú |
|---|---|---|---|
| G1 | Khác: dùng "System Administrator" | **Xong** | Report 3: đổi 110 chỗ "Administrator" thành "System Administrator"; 16 chỗ vốn đã đúng |
| G2 | Duyệt | **Xong** | Viết lại Postconditions của UC-ADM-03 và UC-ADM-05 |
| G3 | Khác: không có Round 2/3 thì xóa | **Chưa** (Report 5) | Cách xóa ở mục 3.5 |
| G4 | Duyệt | **Chưa** (Report 5.2) | Câu cần thêm ở mục 3.2 |
| G5 | Duyệt | **Xong** | Thêm `ConnectionStrings__MyCnn` (LocalDB) vào `.env` trên máy. `.env` không được commit |
| G6 | Duyệt | **Xong** | Sửa lỗi chữ tiếng Việt trong `tests/Integration/UseCaseApi/ApiHost.cs`; 2 test hết lỗi |
| G7 | Duyệt | **Xong** | `Huy` được fast-forward lên `main` (không cần merge vì `Huy` là tổ tiên của `main`) |
| A1 | Duyệt (sửa tài liệu) | **Xong** | BR-UM-06 ghi rõ access token bị chặn trong vòng 10 giây |
| A2 | Duyệt | **Xong** | Report 3: thêm MSG-UM-15, MSG-UM-16 và sửa AF Step 4. Code: sửa câu cho tài khoản staff trong `users.html` |
| A3 | Khác: `huynvhe181603@fpt.edu.vn` | **Xong một phần** | Đã điền `Support__Email` trong `.env`. TC-SEC-004 (Report 5.4) chưa sửa, xem mục 3.4 |
| A4 | Từ chối | Không làm | |
| A5 | Duyệt | **Xong** | Validator tính 500 ký tự sau khi bỏ khoảng trắng; thêm unit test #52 |
| A6 | Duyệt | **Chưa** (Report 5.1) | Mục 3.1 |
| C1 | Duyệt | **Xong** | AF Delete của UC-ADM-05 nhắc BR-CAT-05 |
| C2 | Duyệt | **Chưa** (Report 5.1) | Mục 3.1 |
| C3 | Khác: b (giữ nguyên, ghi hạn chế) | **Xong** | BR-CAT-01 thêm ghi chú hạn chế về collation |
| C4 | Từ chối | Không làm | |
| R1 | Duyệt | **Xong** | §4.2 đổi thành "Checkout and Place Retail Order" |
| R2 | Duyệt | **Xong** | Thêm quy tắc **BR-CO-01** (báo giá có hiệu lực 5 phút); bước 7 dẫn BR-CO-01 |
| R3 | Duyệt | **Xong** | §6.1.1: chỉ còn SePay; mã VietQR hiện ở màn thanh toán |
| R4 | Duyệt | **Xong** | GBR-16: giữ hàng 15 phút sau khi đặt |
| R5 | Duyệt | **Xong** | AF bước 11: đóng hộp xác nhận, hiện MSG-CO-04 |
| R6 | Duyệt | **Xong** | GBR-13 (FEFO, giá bán hợp lệ), DBR-32 (cùng báo giá trả đơn cũ), BR-RP-01 và **MSG-CO-06** (chưa cấu hình điểm) |
| R7 | Duyệt | **Đã chạy lại, cả 2 pass**; Report 5.3 chưa cập nhật | Mục 3.3 |
| P1–P3 | Duyệt | **Xong** | Code: thu hồi refresh token, gỡ khóa tạm, gửi email báo đổi mật khẩu. Report 3: BR-OTP-03 và bước 7 của UC-AUTH-07 |
| P4 | Duyệt | **Test đã có trong code**; Report 5.1/5.2 chưa cập nhật | Mục 3.1, 3.2 |
| O1 | Khác: a (ghi hạn chế) | **Xong** | Description của UC-AUTH-08 ghi OTP lưu trong bộ nhớ là hạn chế đã biết |
| O2 | Duyệt | **Xong** | UC-AUTH-08: OTP chỉ để xác minh email, không phải yếu tố đăng nhập |
| S1 | Khác: giải thích chi tiết | **Giải thích ở mục 5.1** | |
| S2 | Duyệt | **Xong** | Preconditions của UC-CS-01 dẫn sang UC-CS-02 |
| S3 | Duyệt | **Chưa chạy lại** | Mục 4 |
| F1, F2, F3 | Khác: giải thích chi tiết | **Giải thích ở mục 5.2–5.4** | F3 phát hiện thêm một lỗi thật, xem N2 |
| F4 | Duyệt | **Test đã có trong code**; Report 5.2 chưa cập nhật | IT-FIN03-16, IT-FIN03-17 |
| V1, V2 | Duyệt | **Xong** | BR-PV-01 (giới hạn tên, mô tả), BR-PV-04 (dung sai 1 phút), BR-PV-06 (trạng thái tính khi đọc) |
| V3 | Duyệt | **Test đã có sẵn** (`SqlUseCaseTests`); Report 5.1 chưa cập nhật | Mục 3.1 |
| D1, D2 | Duyệt | **Xong** | BR-DB-02 (tính cả Rejected), bước 3 của UC-ADM-01 (tối đa 200 dòng) |
| D3 | Khác: giải thích chi tiết | **Giải thích ở mục 5.5** | |
| D4 | Duyệt | **Test đã có trong code**; Report 5.2 chưa cập nhật | IT-ADM01-06 |
| T1 | Duyệt | **Xong** | BR-ST-01 thêm giới hạn 3.650 ngày, dưới 10 tỷ, số nguyên VNĐ |
| T2 | Duyệt | **Test đã có trong code**; Report 5.2 chưa cập nhật | IT-ADM09-05 |
| E1 | Duyệt | **Xong** | Thêm **MSG-FEE-01**; bước 7 của UC-FIN-05 dẫn MSG-FEE-01 |
| E2 | Duyệt | **Xong** | Bước 9 của UC-FIN-05 ghi trạng thái tính theo ngày hiệu lực |
| E3 | Duyệt | **Đã kiểm tra, giữ nguyên** | Nghị định 117/2025: hàng hóa chịu GTGT 1%, TNCN 0,5% (cá nhân cư trú), khớp BR-FEE-06 |
| X1 | Duyệt | **Đã xác minh: không phải do `.env`** | Nguyên nhân thật và đề xuất sửa ở N1 |

## 2. Những gì đã thay đổi

### 2.1 Code (chưa commit)

| File | Thay đổi | Mục |
|---|---|---|
| `AgriSustain/Application/Validators/Administration/AccountActionValidator.cs` | Giới hạn 500 ký tự tính trên lý do đã bỏ khoảng trắng | A5 |
| `AgriSustain/Application/Services/Authentication/PasswordResetService.cs` | Sau khi đặt lại: gỡ khóa tạm và bộ đếm sai, đưa email "mật khẩu đã thay đổi" vào hàng đợi (loại `AccountStatusEmail`, JOB-09 gửi), thu hồi mọi refresh token | P1–P3 |
| `AgriSustain/Application/Interfaces/IUserRepository.cs`, `AgriSustain/Infrastructure/Repositories/UserRepository.cs` | Thêm `AddNotification` | P2 |
| `AgriSustain/Client/Administrator/users.html` | Câu thông báo cho tài khoản staff (MSG-UM-16) nói rõ vẫn Mở khóa được khi đang bị khóa tạm | A2 |
| `tests/Integration/UseCaseApi/ApiHost.cs` | Sửa lỗi mã hóa tiếng Việt | G6 |
| `tests/Unit/...` (4 file giả lập `IUserRepository`) | Thêm `AddNotification` cho khớp interface | P2 |
| `AgriSustain/.env` (chỉ trên máy) | `ConnectionStrings__MyCnn` (LocalDB), `Support__Email=huynvhe181603@fpt.edu.vn`. Bản sao lưu: `C:\Users\HUYNG_~1\AppData\Local\Temp\claude\c64699f8d7638cb6\081e6d4e-01dd-41d8-a594-19717bb9c169\scratchpad\env.backup` | G5, A3 |

**Test mới (đều pass)**

| Mã | File | Kiểm tra |
|---|---|---|
| `[UC-ADM-03 #52]` (UTC-ADM03-52) | `tests/Unit/Administration/AdministrationServiceTests.cs` | Lý do 500 ký tự sau khi bỏ khoảng trắng hợp lệ; 501 thì không |
| UTC-AUTH07-021 … 024 | `tests/Unit/Authentication/PasswordResetServiceTests.cs` | Thu hồi refresh token; email báo đổi mật khẩu không chứa mật khẩu; gỡ khóa tạm; đặt lại bị từ chối thì không làm gì |
| IT-AUTH07-14 | `tests/Integration/UseCaseApi/AuthOtpApiTests.cs` | Như trên, kiểm tra trên SQL |
| IT-ADM01-06 | `tests/Integration/SqlUseCaseTests.cs` | Công thức KPI với số liệu mẫu: giao thành công 66,7%, hủy 40% (tính cả Rejected) |
| IT-ADM09-05 | `tests/Integration/UseCaseApi/DashboardTierFeeApiTests.cs` | Sửa gói đã có người mua: gói đổi, gói đang dùng giữ nguyên điều khoản cũ |
| IT-FIN03-16, IT-FIN03-17 | `tests/Integration/UseCaseApi/SupportFinancePromotionApiTests.cs` | Hoàn tiền chấm dứt hợp đồng hiện trong danh sách Refund Processing kèm số hợp đồng và WholesaleBuyer; nhắc tài khoản gửi tới WholesaleBuyer, tối đa 1 lần/24 giờ |

**Kết quả chạy toàn bộ (03/12/2026)**
- Unit: 1287/1313 pass. 26 test lỗi đã lỗi từ trước khi sửa, thuộc UC-FAR-08, UC-WB-03/05/06, UC-FAR-01; không có test nào của 11 UC.
- Integration: 480/500 pass, giảm từ 23 xuống 20 lỗi.
  - 5 lỗi SePay là do test chưa cập nhật (N1).
  - 15 lỗi còn lại thuộc UC-FAR-02/03/04/08 và Commerce, ngoài 11 UC.

### 2.2 Report 3 (đã sửa trên Google Docs)

| Loại | Nội dung |
|---|---|
| Dòng mới trong bảng message | 315 **MSG-UM-15**, 316 **MSG-UM-16**, 317 **MSG-FEE-01**, 318 **MSG-CO-06** (cuối bảng, đánh số tiếp theo) |
| Dòng mới trong bảng quy tắc | **BR-CO-01** Order summary validity (cuối bảng) |
| Sửa câu | G1, G2, A1, A2, C1, C3, R1, R2, R3, R4, R5, R6, P1–P3, O1, O2, S2, V1, V2, D1, D2, T1, E1, E2 (mỗi câu khớp đúng 1 chỗ) |

Đã đọc lại sau khi sửa: không còn "System System Administrator", không còn "Administrator" đứng một mình, các dòng mới và câu mới đều đúng chỗ. **Chưa kiểm tra bằng mắt bản hiển thị** (định dạng của các dòng mới trong bảng). Bạn nên mở tài liệu xem lại cuối bảng message và cuối bảng quy tắc.

## 3. Report 5.x: cần sửa thủ công

**Lý do chưa sửa được:** Report 5.1–5.4 là file `.xlsx` thường trên Drive (không phải Google Sheets). Drive báo `canEdit: false` với connector, vì connector chỉ sửa được file do chính nó tạo. Không có connector nào sửa nội dung `.xlsx` tại chỗ.

**Cách làm khuyến nghị:** tải file về, sửa bằng Excel, rồi trên Drive chọn **Quản lý phiên bản → Tải phiên bản mới lên** để giữ nguyên link.

Quy ước bên dưới: "Dòng" và "Cột" là địa chỉ ô trong Excel. Ngày test ghi 03/12/2026. Tester ghi `xUnit runner` cho test tự động, `Claude` cho test chạy tay.

### 3.1 Report-5.1_Unit Test.xlsx

**Sheet UC-ADM-03** (A6, A5)

| Dòng | Cột | Hiện tại | Sửa thành |
|---|---|---|---|
| 66 | A | "Proposed 07/11/2026 – test cases required by the SRS but not automated yet…" | "Proposed 07/11/2026 – automated and passed 03/12/2026" |
| 67 (UTC-ADM03-48) | F / G / H / P | Pending / trống / trống / trống | Passed / 03/12/2026 / xUnit runner / `tests/Unit/Administration/AdministrationServiceTests.cs:331 · [UC-ADM-03 #48] A reason of only spaces is blank (MSG-UM-05) and nothing starts` |
| 68 (UTC-ADM03-49) | F / G / H / P | như trên | Passed / 03/12/2026 / xUnit runner / `…AdministrationServiceTests.cs:343 · [UC-ADM-03 #49] Optional Unlock reason keeps the 500/501 limit` |
| 69 (UTC-ADM03-50) | F / G / H / P | như trên | Passed / 03/12/2026 / xUnit runner / `…AdministrationServiceTests.cs:355 · [UC-ADM-03 #50] Administrator cannot unlock or reactivate their own account` |
| 70 (UTC-ADM03-51) | F / G / H / P | như trên | Passed / 03/12/2026 / xUnit runner / `…AdministrationServiceTests.cs:367 · [UC-ADM-03 #51] A KYC-Rejected Farmer has no account action` |
| 71 (**dòng mới**) | A–Q | — | A `UTC-ADM03-52` · B `Validator instantiated; no repository involved.` · C `Action="suspend"; Reason = 3 spaces + 500 (then 501) characters + 3 spaces; Confirmed=true` · D `500 characters after trimming → IsValid = true; 501 → IsValid = false with MSG-UM-05 on Reason (BR-UM-04 counts the trimmed reason).` · E `Boundary` · F `Passed` · G `03/12/2026` · H `xUnit runner` · P `tests/Unit/Administration/AdministrationServiceTests.cs · [UC-ADM-03 #52] The 500-character limit applies to the trimmed reason (BR-UM-04)` · Q `BVA – reason max after trim (BR-UM-04, MSG-UM-05)` |
| 3, 5, 9 | B–D | Công thức dùng vùng `E13:E70` / `F13:F70` | Mở rộng thành `E13:E71` / `F13:F71` |

Sau khi sửa: Number of TCs 52; Round 1 = 52 Passed, 0 Pending; Testing Type = 13 / 29 / 10.

**Sheet UC-ADM-05** (C2)

| Dòng | Cột | Hiện tại | Sửa thành |
|---|---|---|---|
| 44 (UTC-ADM05-26) | F / G / H / P | Pending | Passed / 03/12/2026 / xUnit runner / `tests/Unit/Administration/AdministrationServiceTests.cs:612 · [UC-ADM-05 #26] Activate an inactive category (MSG-CAT-01)` |
| 45 (UTC-ADM05-27) | F / G / H / P | Pending | Passed / 03/12/2026 / xUnit runner / `tests/Integration/SqlUseCaseTests.cs:138 · [UC-ADM-05 #27] The deactivate confirmation counts the published products (MSG-CAT-03) (SQL level)` |
| 46 (UTC-ADM05-28) | F / G / H / P | Pending | Passed / 03/12/2026 / xUnit runner / `tests/Integration/SqlUseCaseTests.cs:157 · [UC-ADM-05 #28] Delete counts a published product whatever its moderation; an unpublished one only archives (SQL level)` |
| 5 | C | `0` gõ tay | `=COUNTIF(F13:F46,"Failed")` |
| 5 | D | `0` gõ tay | `=COUNTIF(F13:F46,"Pending")` |
| 6 | B | `=COUNTIF(#REF!,"Passed")` (lỗi) | Xóa cả dòng theo G3 (mục 3.5) |

Sau khi sửa: Round 1 = 28 Passed, 0 Failed, 0 Pending.

**Sheet UC-PS-01** (V3)

| Dòng | Cột | Hiện tại | Sửa thành |
|---|---|---|---|
| 37 | A | "Proposed 07/11/2026 – required by the SRS but not automated yet…" | "Proposed 07/11/2026 – automated at SQL level, passed 03/12/2026" |
| 38 (UTC-PS01-24) | F / G / H / P | Pending | Passed / 03/12/2026 / xUnit runner / `tests/Integration/SqlUseCaseTests.cs:319 · [UC-PS-01 BR-PV-01] A code of a deleted voucher is never reused (SQL level: the code is found in the voucher audit history)` |

**Sheet UC-AUTH-07** (P4): thêm 4 dòng mới, dòng 35–38, cùng định dạng với dòng 34.

| Dòng | A | B (Pre-conditions) | C (Input) | D (Expected) | E | P |
|---|---|---|---|---|---|---|
| 35 | UTC-AUTH07-021 | Verified reset session; refresh-token service fake. | ResetPasswordAsync(token, "NewPass123") | Success; RevokeAllForUserAsync called once for user 7 (BR-OTP-03). | Normal | `tests/Unit/Authentication/PasswordResetServiceTests.cs · ResetPassword_Valid_RevokesAllSessions` |
| 36 | UTC-AUTH07-022 | Verified reset session. | ResetPasswordAsync(token, "NewPass123") | One notification: Email, Pending, type AccountStatusEmail, contains the account email, does not contain the new password; saved once. | Normal | `…PasswordResetServiceTests.cs · ResetPassword_Valid_QueuesPasswordChangedEmail` |
| 37 | UTC-AUTH07-023 | FailedLoginCount = 5; LockedUntil 10 minutes ahead; verified reset session. | ResetPasswordAsync(token, "NewPass123") | LockedUntil = null; FailedLoginCount = 0 (BR-UM-09). | Normal | `…PasswordResetServiceTests.cs · ResetPassword_Valid_ClearsTemporaryLock` |
| 38 | UTC-AUTH07-024 | Verified reset session. | ResetPasswordAsync("ABCDEF", "NewPass123") (forged token) | Failure; no refresh token revoked; no email queued. | Abnormal | `…PasswordResetServiceTests.cs · ResetPassword_Refused_KeepsSessions` |

Các dòng 35–38: F `Passed`, G `03/12/2026`, H `xUnit runner`. Mở rộng công thức dòng 3, 5, 9 từ `A12:A34` / `F12:F34` / `E12:E34` thành `…38`. Sau khi sửa: 24 TC, 24 Passed, loại 5 / 12 / 7.

**Sheet Test_Statistics:** các số tự cập nhật bằng công thức. Kiểm tra lại các dòng sau:

| Dòng | Kỳ vọng sau khi sửa |
|---|---|
| UC-AUTH-07 | Passed 24, Untested 0, N 5, A 12, B 7, Total 24 |
| UC-ADM-03 | Passed 52, Untested 0, N 13, A 29, B 10, Total 52 |
| UC-ADM-05 | Passed 28, Untested 0, Total 28 |
| UC-PS-01 | Passed 24, Untested 0, Total 24 |
| Sub total | Passed 1120, Untested 10, Total 1131 |

Nếu số không đổi, nghĩa là công thức trên Test_Statistics có vùng cố định: mở rộng vùng cho UC-ADM-03 và UC-AUTH-07.

**Sheet Cover:** thêm một dòng vào Record of change: `03/12/2026 | 1.0 | Update after Committee review | A, M | UC-ADM-03 #48–#52, UC-ADM-05 #26–#28, UC-PS-01 #24 set to Passed with xUnit evidence; UC-AUTH-07 #021–#024 added (password reset revokes sessions, clears the lock, emails the owner); Round 2/3 columns removed. | Report 3 BR-UM-04, BR-OTP-03`.

### 3.2 Report-5.2_Integration Test.xlsx

**Sheet Test_Cases, dòng 4 (Test Environment Setup Description)** (G4): thêm vào cuối đoạn:
"SQL and HTTP integration tests need the environment variable `AGRISUSTAIN_TEST_SQL_SERVER` (for example `(localdb)\MSSQLLocalDB`) or `AGRISUSTAIN_TEST_SQL_CONNECTION`. Without it these tests are reported as Skipped, not Failed. Each test creates its own database named `AgriSustain_UcTests_<guid>`."

Cùng sheet, cột Description: sửa số case của UC-AUTH-07 từ 13 thành 14, UC-ADM-01 từ 5 thành 6, UC-ADM-09 từ 4 thành 5, UC-FIN-03 từ 15 thành 17.

**Dòng mới trong các sheet UC** (cùng định dạng với dòng ngay trên; F `Passed`, G `03/12/2026`, H `xUnit runner`)

| Sheet / dòng | A | B (Pre-conditions) | C (Procedure) | D (Expected) | E | P (xUnit evidence) |
|---|---|---|---|---|---|---|
| UC-AUTH-07 / 28 | IT-AUTH07-14 | Reset user with FailedLoginCount 5, lock 10 minutes ahead and one active refresh token; valid reset token. | 1. POST /api/auth/reset-password with NewPass123. 2. Read Users, RefreshTokens and Notifications. | 200 (MSG11); LockedUntil NULL, FailedLoginCount 0; every refresh token of the user has RevokedAt; one Email notification of type AccountStatusEmail (payload password-reset) that does not contain the password. | Normal | `tests/Integration/UseCaseApi/AuthOtpApiTests.cs · ResetPassword_Valid_RevokesSessionsClearsLockQueuesEmail` |
| UC-ADM-01 / 19 | IT-ADM01-06 | Isolated SQL database; six orders: 2 Delivered, 1 DeliveryFailed, 1 Cancelled, 1 Rejected in the period, 1 Delivered three days earlier. | 1. Call PlatformDashboardRepository.OrderStatsAsync for the period. | OrderStats (5 created, 3 final, 2 delivered, 66.7 %, 2 cancelled, 40 %); Rejected counts as a cancellation; the older order is excluded (BR-DB-02). | Normal | `tests/Integration/SqlUseCaseTests.cs · PlatformDashboard_KpiFormulas_SampleData` |
| UC-ADM-09 / 18 | IT-ADM09-05 | Tier with an Active subscription (snapshot 100 000 ₫, 30 days, no limit, no benefits). | 1. PUT /api/admin/subscription-tiers/{id} with 250 000 ₫, 60 days, limit 10, both benefits. 2. Read the tier and the subscription. | 200; the tier has the new values; the subscription keeps 100 000 ₫, 30 days, no limit, no benefits and its end date (BR-ST-03). | Normal | `tests/Integration/UseCaseApi/DashboardTierFeeApiTests.cs · Tier_EditAfterPurchase_SubscriptionKeepsSnapshot` |
| UC-FIN-03 / 29 | IT-FIN03-16 | Contract terminated by agreement; deposit payment 500 000 ₫; Pending termination refund 300 000 ₫ without a receiving account. | 1. GET /api/finance/refunds as Finance Staff. | The refund is listed with sourceType ContractTermination, the contract number as order code, the WholesaleBuyer as buyer, hasReceivingAccount = false. | Normal | `tests/Integration/UseCaseApi/SupportFinancePromotionApiTests.cs · Refunds_TerminationRefund_ListedWithContractSource` |
| UC-FIN-03 / 30 | IT-FIN03-17 | Same termination refund. | 1. POST remind-account. 2. POST remind-account again at once. | First 200 with an email and an in-app notice to the WholesaleBuyer naming the contract; second 409 REFUND_REMINDER_TOO_SOON (BR-RF-08). | Abnormal | `…SupportFinancePromotionApiTests.cs · Refunds_TerminationRefund_RemindsWholesaleBuyer` |

Mở rộng các công thức dòng 4 và 6 của từng sheet cho bao phủ dòng mới: UC-AUTH-07 `A12:A27`/`F12:F27` → `…28`; UC-ADM-01 `E12:E18`/`F12:F18` → `…19`; UC-ADM-09 `E12:E17`/`F12:F17` → `…18`; UC-FIN-03 `E12:E28`/`F12:F28` → `…30`.

**Sheet Cover:** thêm dòng Record of change: `03/12/2026 | 1.0 | Update after Committee review | A, M | IT-AUTH07-14, IT-ADM01-06, IT-ADM09-05, IT-FIN03-16/17 added; test environment variable documented; Round 2/3 columns removed.`

### 3.3 Report-5.3_System Test_FRs.xlsx

**Sheet WF-Retail-Purchase** (R7)

| Dòng | Cột | Hiện tại | Sửa thành |
|---|---|---|---|
| 35 (ST-PUR-021) | F / G / H | Failed / … | Passed / 03/12/2026 / Claude |
| 35 | O (Note) | "MSG-CO-04 shown after >5 min… BUT the confirm dialog stays open…" | "03/12/2026 retest on main c5d22b7: MSG-CO-04 shown, the confirm dialog closes, a new summary is quoted, no order created. The 5-minute wait was simulated by setting the quote's ExpiresAt in the past." |
| 67 (ST-PUR-049) | F / G / H | Failed / … | Passed / 03/12/2026 / Claude |
| 67 | O (Note) | "16/11/2026 (Claude): … dialog stays open…" | "03/12/2026 retest on main c5d22b7: product hidden after quoting; MSG88 shown, the dialog closes, the customer is sent back to the cart with the item deselected; no order or reservation created." |
| 6 | B / C | 55 / 3 (gõ tay) | 57 / 1 (ST-PUR-035 thuộc UC-RC-01 vẫn Failed) |

Nếu sheet thống kê của 5.3 có dòng WF-Retail-Purchase, sửa Passed thành 57, Failed thành 1.

**Sheet Order_Refund** (S3): chưa chạy lại, xem mục 4. Khi chạy lại xong thì cập nhật cột F/G/H/O.

**Sheet Cover:** thêm dòng Record of change: `03/12/2026 | Retest ST-PUR-021 and ST-PUR-049 on main c5d22b7: both Passed; Round 2/3 columns removed.`

### 3.4 Report-5.4_System Test_NFRs.xlsx

| Sheet / dòng | Cột | Hiện tại | Sửa thành |
|---|---|---|---|
| Security / 5 (TC-SEC-004) | F (Then) | "…instructing user to contact support@agrisustain.vn" | "…instructing user to contact huynvhe181603@fpt.edu.vn (the configured Support__Email)" |
| Security / 5 | J (Notes) | "Validates active account check middleware" | "Validates active account check middleware; the support address comes from configuration Support__Email (A3, 03/12/2026)" |

### 3.5 Xóa Round 2 / Round 3 (G3)

Không UC nào chạy Round 2 hay Round 3 (mọi ô đều Pending hoặc trống), nên xóa theo quyết định G3.

| File | Trong mỗi sheet UC / workflow | Xóa dòng | Xóa cột |
|---|---|---|---|
| 5.1 (49 sheet UC) | Khối tóm tắt và bảng test | 6 (Round 2), 7 (Round 3) | I–N (Round 2, Test date, Tester, Round 3, Test date, Tester) |
| 5.2 (49 sheet UC) | Như trên | 7 (Round 2), 8 (Round 3) | I–N |
| 5.3 (6 sheet workflow) | Như trên | 7 (Round 2), 8 (Round 3) | I–M (Round 2, Test date, Tester, Test date, Tester) |
| 5.4 | Không có cột Round | — | — |

Cách nhanh trong Excel: bấm sheet UC đầu tiên, giữ Shift bấm sheet UC cuối để nhóm các sheet; chọn dòng 6:7 (hoặc 7:8), Delete; chọn cột I:N (hoặc I:M), Delete; bỏ nhóm sheet. **Không nhóm sheet Cover, Test_Cases, Test_Statistics.** Excel tự điều chỉnh các công thức của Round 1 và Testing Type.

Xóa trước khi thêm các dòng mới ở 3.1–3.3 thì địa chỉ cột trong bảng trên đổi: Defect IDs sang cột I, Note sang J, Technique/Method sang K (5.1, 5.2). Ở 5.3, Defect IDs sang I, Note sang J. Số dòng ở 3.1–3.3 cũng giảm 2.

## 4. S3: chạy lại system test Order_Refund

**Chưa chạy lại.** Sheet có 75 case thủ công trải trên 4 vai trò: Retail Customer, Farmer, Customer Support, Finance Staff. Nhiều case cần đổi thời gian hệ thống, tải lên ảnh và video, và chạy worker hết hạn bằng chứng. Phần này cần chạy trên giao diện, không làm kịp trong lượt này.

**Vì sao phải chạy lại:** từ bản 27/11 (khi 75/75 Passed), `main` đã thay đổi:
- `CustomerComplaintService` (mới, khoảng 237 dòng);
- `FarmerComplaintService` (khoảng 366 dòng);
- `ComplaintResolutionService` (62 dòng);
- `CustomerComplaintValidator`, `FarmerComplaintEvidenceRules` (mới);
- `RefundProcessingService` (6 dòng).

**Phần đã kiểm tra tự động:** integration test của UC-CS-01, UC-FIN-03, UC-RC-06, UC-RC-07, UC-FAR-10 đều pass trên `main`.

**Thứ tự đề xuất khi chạy lại** (có thể chia cho nhóm):

| Ưu tiên | Case | Nội dung | Lý do |
|---|---|---|---|
| 1 | ST-FR-RF-001 – 008 | Luồng chính: hoàn toàn bộ, hoàn một phần, hai farm, cửa sổ 48 giờ, bằng chứng, từ chối | Chạm cả 4 service đã đổi |
| 1 | ST-FR-RF-015 – 026 | Gửi khiếu nại: sở hữu đơn, mốc 48 giờ, ảnh/video, số lượng, tạm giữ payout | `CustomerComplaintService` và validator mới |
| 1 | ST-FR-RF-028 – 046 | Yêu cầu bằng chứng, hạn chót, tự động quyết định | `FarmerComplaintService` thay đổi nhiều |
| 2 | ST-FR-RF-047 – 057 | Quyết định của Customer Support, trần hoàn tiền | `ComplaintResolutionService` |
| 2 | ST-FR-RF-068 – 072 | Phản hồi của Retail Customer, báo giao thất bại | |
| 3 | ST-FR-RF-009 – 014, 058 – 067, 073 – 075 | Tài khoản nhận và chuyển tiền của Finance | Thay đổi nhỏ |

Điều kiện chạy: dùng cấu hình `api-localdb` và `client-dev` trong `.claude/launch.json` (G5 đã xong); tài khoản demo trong file seed (retail1, farmer1…, mật khẩu 123456).

## 5. Giải thích chi tiết các mục "Khác"

### 5.1 S1: Ý 1 của Hội đồng, khách từ chối nhận hàng lỗi

**Hội đồng nói gì:** khi demo luồng khiếu nại, hệ thống chưa xử lý trường hợp khách nhận hàng thấy lỗi và từ chối nhận ngay. Khiếu nại hiện chỉ xử lý sau khi khách đã nhận hàng.

**Hiện trạng**

| Nơi | Có gì | Thiếu gì |
|---|---|---|
| Report 3, UC-RC-06 + GBR-24 | Khiếu nại chỉ gửi được khi seller order đã **Delivered** và trong 48 giờ | Không có bước từ chối khi đang giao |
| Report 3, UC-RC-04 + GBR-33 | GBR-33 nói khách là người xác nhận đã nhận | UC-RC-04 không có bước "Đã nhận hàng" / "Từ chối nhận" |
| Code `OrderTrackingService` | Khách bấm "Đã nhận hàng" được khi đơn đang giao hoặc Delivered | Không có hành động "Từ chối nhận" |
| Code `OrderFulfillmentService.ReportDelivery` | Farmer báo "Giao thất bại" hoặc "Hàng hoàn"; hệ thống tạo ticket DeliveryIssue cho Customer Support | Đây là Farmer báo, không phải khách từ chối; khách không có bằng chứng của mình |
| BR-CS-06 | Không trả hàng, không cộng lại tồn kho | Chưa nói gì về hàng bị từ chối nhận |

**Hai phương án**

**Phương án A: UC mới UC-RC-08 Confirm or Refuse Delivery** (phương án trong báo cáo nhận xét trước)
1. Khi seller order đang Shipping/In Transit, màn Track Order có 2 nút "Đã nhận hàng" và "Từ chối nhận hàng".
2. Từ chối: khách chọn lý do (dập/hỏng, sai sản phẩm, thiếu số lượng, đổi ý, khác), chụp 1–4 ảnh. Seller order chuyển **DeliveryRefused**, hệ thống tự tạo khiếu nại loại "Refused at delivery" cho Customer Support, không cần chờ Delivered, đồng thời tạm giữ payout.
3. Farmer xác nhận đã nhận lại hàng trong UC-FAR-06; quá 48 giờ không xác nhận thì coi như đã nhận.
4. Customer Support quyết định trong UC-CS-01:
   - lỗi người bán: hoàn 100% gồm phí ship;
   - lý do của khách: hoàn tiền hàng, trừ phí ship hai chiều.
5. Không tự cộng lại tồn kho; Farmer tự điều chỉnh có lý do (UC-FAR-04 AF4).
6. Job mới: khách không bấm gì sau 3 ngày thì tự chuyển Delivered.

**Phương án B: mở rộng UC-RC-06, không thêm UC**
1. Cho phép gửi khiếu nại ngay khi seller order đang Shipping/In Transit, với lý do mới "Từ chối nhận hàng".
2. Gửi khiếu nại loại này thì seller order chuyển DeliveryRefused; mọi bước sau dùng nguyên luồng khiếu nại hiện có (bằng chứng, Customer Support quyết định, Finance hoàn tiền).
3. Thêm nút "Đã nhận hàng" vào đặc tả UC-RC-04 (code đã có).

**So sánh**

| | A | B |
|---|---|---|
| Report 3 | 1 UC mới + sửa 6 UC + 4 BR mới + message + màn hình | Sửa UC-RC-04, UC-RC-06, UC-CS-01, GBR-24, GBR-33, BR-CS-06 |
| Code | Endpoint mới, trạng thái mới, 2 nút, job tự xác nhận, xác nhận nhận lại hàng | Mở điều kiện thời điểm khiếu nại, thêm 1 lý do, đổi trạng thái seller order |
| Test | Unit + integration + system mới cho cả luồng | Sửa và thêm vài case trong bộ test khiếu nại |
| Trả lời Hội đồng | Rõ nhất: có hẳn bước nhận/từ chối | Đủ trả lời: khiếu nại được ngay lúc nhận hàng |
| Công sức ước tính | Khoảng 3–4 ngày công | Khoảng 1–1,5 ngày công |

**Đề xuất:** chọn **B** nếu thời gian còn ít trước bảo vệ lại, chọn **A** nếu muốn trình bày như một chức năng riêng. Cả hai đều giữ BR-CS-06: không tự cộng lại tồn kho.

**Cần bạn chọn:** A hay B; có tính phí ship hai chiều khi lý do là của khách không; có cần job tự xác nhận nhận hàng không.

### 5.2 F1: Nguồn hoàn tiền của UC-FIN-03

**Hiện trạng trong code `main`:** màn Refund Processing nhận **3 nguồn** (bộ lọc ở `RefundRepository.cs:52`, nhãn nguồn `RefundSources`):

| Nguồn | Tạo ở đâu | Người nhận tiền | Hiện ở FIN-03? |
|---|---|---|---|
| Complaint | Customer Support duyệt hoàn tiền (UC-CS-01) | RetailCustomer | Có |
| ContractTermination | Chấm dứt theo thỏa thuận (UC-WB-06/FAR-08) hoặc Customer Support duyệt chấm dứt do vi phạm (UC-CS-02) | WholesaleBuyer (hoàn cọc/tạm ứng) | Có |
| FarmerRejection | Farmer từ chối đơn đã thanh toán (UC-FAR-06 AF1) | Người mua | **Chỉ đơn không phải bán lẻ** (đơn sỉ, pre-order). Đơn bán lẻ chuyển sang UC-FIN-09 (hoàn bằng QR) |

**Report 3 hiện ghi:** Description và Normal Flow chỉ nói "approved complaint refund to the RetailCustomer". AF bước 3 lại nhắc WholesaleBuyer và "rejected seller order" mà không giải thích. Vì vậy tài liệu đang mâu thuẫn với chính nó và với code.

**Đề xuất sửa Report 3** (văn bản để dán vào, chờ bạn duyệt):
- **Description:** "Finance Staff transfers an approved refund outside the platform and records the transfer. A refund request comes from a complaint decision (UC-CS-01), a contract termination settlement (UC-WB-06, UC-FAR-08 or UC-CS-02), or a Farmer's rejection of a paid wholesale or pre-order order. Refunds for rejected retail orders are processed in UC-FIN-09."
- **Bước 4:** "System displays the refund source (complaint decision, contract termination or Farmer rejection) with its reference (complaint ticket, contract number or seller order), the authorized amount, the customer-confirmed receiving account, RefundCode and transfer history."
- **Bước 9:** tách theo nguồn: complaint thì đóng khiếu nại và cập nhật seller order; termination thì ghi nhận khoản hoàn vào quyết toán hợp đồng (xem F3); Farmer rejection thì cập nhật seller order.
- **AF bước 3 (nhắc tài khoản):** giữ nguyên, vì code đã đúng (người nhận là RetailCustomer hoặc WholesaleBuyer tùy nguồn).

### 5.3 F2: Ý 1 và ý 8 tạo thêm nguồn hoàn tiền

| Tình huống | Nguồn trong FIN-03 | Cần đổi FIN-03? |
|---|---|---|
| Từ chối nhận hàng (S1), phương án A hoặc B | Vẫn là **Complaint**, vì Customer Support quyết định qua UC-CS-01, chỉ khác lý do khiếu nại | **Không** cần nguồn mới. Chỉ cần hiện lý do "Từ chối nhận hàng" trong chi tiết và xử lý phí ship theo quyết định |
| Hoàn cọc pre-order khi đợt bị hủy, mất mùa hoặc thiếu hàng (ý 8) | Nguồn mới **PreOrderCancellation** | **Có**, nhưng chỉ khi nhóm làm UC-FAR-12 và UC-WB-04. Hiện pre-order chưa có trong code nên chưa phát sinh |

**Đề xuất:** chưa sửa FIN-03 cho F2. Khi chốt S1 thì thêm một câu vào bước 4 về lý do "Refused at delivery". Khi làm pre-order thì thêm nguồn thứ tư vào Description và bộ lọc.

### 5.4 F3: Sau khi hoàn tiền chấm dứt hợp đồng thì sao

**Kiểm tra code `main` cho thấy một lỗi thật**, không chỉ là thiếu câu chữ:

1. Khi Customer Support duyệt chấm dứt có khoản phải trả cho **Farmer** (cọc chuyển cho Farmer) hoặc có **khoản bổ sung**, `OfftakeReviewService.cs:165` đặt `ContractTerminationReview.FinanceStatus = "Pending"`.
2. **Không có chỗ nào trong code đổi `FinanceStatus` khỏi "Pending".** Payout (UC-FIN-04) không nhận khoản này, và FIN-03 chỉ xử lý tiền hoàn cho người mua.
3. `FarmerOfftakeContractService.cs:1105` dùng `FinanceStatus == "Pending"` để báo "đang chờ tài chính" (MSG162). Vì vậy hợp đồng đó **báo chờ tài chính mãi mãi**, và khoản tiền của Farmer không bao giờ được trả.
4. Với khoản **hoàn cho WholesaleBuyer** thì không lỗi: trạng thái "chờ" dựa vào RefundTransaction, và khi FIN-03 ghi nhận thành công thì hết "chờ".

**Đề xuất:**
- **Code:** khoản trả cho Farmer khi chấm dứt được đưa vào payout của Farmer (UC-FIN-04) như một dòng payout riêng. Khi payout đó Paid thì đặt `FinanceStatus = "Completed"`. Khi FIN-03 hoàn thành khoản hoàn chấm dứt cho WholesaleBuyer thì cũng kiểm tra và đóng `FinanceStatus` nếu không còn khoản nào chờ.
- **Report 3:** thêm vào bước 9 của UC-FIN-03 câu "For a contract-termination refund, the system records the refunded amount in the termination settlement and, when no settlement payment remains, marks the termination finance status Completed". Thêm vào UC-FIN-04 một AF cho khoản quyết toán chấm dứt trả cho Farmer.
- Đây là việc mới, xem **N2**.

### 5.5 D3: Hàng đợi việc chờ trên dashboard (UC-ADM-01)

**Hiện trạng:** BR-DB-03 và code có 4 hàng đợi: KYC (VO-01), sản phẩm chờ duyệt (CM-01), khiếu nại chưa quyết định (CS-01), hoàn tiền chờ chuyển (FIN-03).

**Thiếu và lệch**

| # | Vấn đề | Chi tiết |
|---|---|---|
| 1 | Thiếu việc của **chính System Administrator** | Chính sách phí chờ duyệt (UC-FIN-05 bước 8, màn `fee-approvals.html`) không hiện trên dashboard. System Administrator chỉ biết qua thông báo |
| 2 | Thiếu yêu cầu **chấm dứt hợp đồng chờ Customer Support** | UC-CS-02 mới có hàng đợi riêng nhưng dashboard không đếm |
| 3 | Hoàn tiền của **UC-FIN-09** bị gán sai | Hàng đợi hoàn tiền lấy mọi RefundTransaction đang mở (`PlatformDashboardRepository.cs:200`), kể cả khoản hoàn do Farmer từ chối đơn lẻ, nhưng ghi người xử lý là UC-FIN-03. Đúng ra là UC-FIN-09 |
| 4 | Hoàn tiền chấm dứt hợp đồng **không có tên người gửi** | Cột "Submitted By" lấy từ người mua của đơn; khoản hoàn chấm dứt không có đơn nên để trống. Đúng ra là WholesaleBuyer của hợp đồng |

**Đề xuất:**
- **Code:** thêm 2 loại việc vào `PlatformDashboardService.s_owners`:
  - "FeeApproval" (System Administrator, UC-FIN-05): chính sách phí ở PendingApproval, thời gian chờ tính từ lúc gửi duyệt;
  - "Termination" (Customer Support, UC-CS-02): yêu cầu chấm dứt do vi phạm đang Pending.

  Ngoài ra gán đúng UC-FIN-09 cho hoàn tiền do Farmer từ chối đơn lẻ, và lấy tên WholesaleBuyer cho hoàn tiền chấm dứt.
- **Report 3:** BR-DB-03 thêm 2 nguồn trên, tách hoàn tiền thành FIN-03 và FIN-09. Bảng màn hình §III Platform Dashboard thêm 2 loại vào bộ lọc Pending-work type.
- **Test:** thêm 1 integration test cho mỗi loại việc mới.
- Công sức ước tính khoảng nửa ngày công. Xem **N3**.

## 6. Việc mới cần bạn duyệt

| # | Vấn đề | Đề xuất |
|---|---|---|
| N1 | 5 integration test SePay (gồm IT-PS01-15) lỗi do test chưa cập nhật. (a) 4 test thanh toán vào gửi ngày giao dịch cố định "2026-11-02", trong khi `main` thêm quy tắc chỉ ghép thanh toán xảy ra sau khi tạo đơn và trước hạn giữ hàng (`BankTransferReconciler`). (b) Test chuyển tiền ra lỗi 401 vì test host không đăng ký `FinanceFarmerPayoutService`; bản chạy thật có đăng ký (`Program.cs:377`) | Sửa test: dùng giờ hiện tại của đồng hồ test cho `transactionDate`, và đăng ký `FinanceFarmerPayoutService` trong `CommerceDatabase`. Không sửa code sản phẩm |
| N2 | `ContractTerminationReview.FinanceStatus` không bao giờ được đóng; khoản quyết toán trả cho Farmer khi chấm dứt không được trả (mục 5.4) | Làm theo đề xuất ở 5.4: code payout + đóng trạng thái, sửa UC-FIN-03 bước 9 và UC-FIN-04, thêm test |
| N3 | Dashboard thiếu hàng đợi duyệt phí và chấm dứt hợp đồng; gán sai UC cho hoàn tiền FIN-09; thiếu tên người gửi cho hoàn tiền chấm dứt (mục 5.5) | Làm theo đề xuất ở 5.5 |
| N4 | F1: viết lại Description, bước 4, bước 9 của UC-FIN-03 theo 3 nguồn hoàn tiền (mục 5.2) | Dán văn bản đề xuất ở 5.2 vào Report 3 |
| N5 | S1: chọn phương án A hay B (mục 5.1) | Đề xuất B nếu cần nhanh |

## 7. Những gì chưa làm và lý do

| Việc | Lý do |
|---|---|
| Sửa Report 5.1–5.4 | Connector không có quyền sửa file `.xlsx` này (`canEdit: false`); chi tiết cần sửa ở mục 3 |
| Chạy lại 75 case Order_Refund (S3) | Cần chạy tay trên giao diện với 4 vai trò, đổi giờ hệ thống, tải ảnh/video; khối lượng lớn. Thứ tự ưu tiên ở mục 4 |
| Kiểm tra bằng mắt định dạng các dòng mới trong Report 3 | Không xuất PDF để xem; nên mở tài liệu xem cuối bảng message và bảng quy tắc |
| Commit và push | Chưa được yêu cầu. Nhánh `Huy` trên máy đã ở `main` + thay đổi chưa commit; `origin/Huy` vẫn ở `b7b7018` |
| Khôi phục các file trong stash GitHub Desktop | Để bạn tự chuyển nhánh trong GitHub Desktop, tránh xung đột |
