# Rà soát kết quả Integration Test – 12/12/2026

## Kết luận

**Chưa đủ căn cứ xác nhận toàn bộ 725 dòng Passed trong Report 5.2.** Có một dòng Passed ánh xạ trực tiếp tới bài test đang Fail, 114 dòng có tham chiếu source không tìm thấy và 137 dòng chưa có ánh xạ tái chạy. Đây là kết luận về khả năng kiểm chứng hiện tại, không phải kết luận ai đã cố tình ghi giả kết quả trong quá khứ.

## Nguồn và phạm vi

- Báo cáo lấy trực tiếp từ file đang dùng trên Drive: [Report 5.2](https://docs.google.com/spreadsheets/d/1JHDbRJy3-qDswxf_Z3LmBF6pxpT4PyiM/edit). Snapshot: 730 dòng test, 725 Passed, 5 Pending; 55 UC trên 58 sheet.
- Code kiểm tra là checkout hiện tại của project, nhánh dun. Chỉ thêm công cụ rà soát; không sửa code nghiệp vụ hoặc dữ liệu test để làm kết quả xanh.
- Chạy toàn bộ project Integration, SQL Server localhost với các database test riêng theo fixture. Chrome dùng cho case browser đã có trong project. Không dùng các kết quả Unit Test thay cho Integration Test.
- Không sửa trạng thái trên Drive trong lượt rà soát này. Các tên file không tìm thấy có thể nằm trên máy/nhánh khác; cần cung cấp source và log để xác minh.

## Kết quả thực thi

- Toàn bộ Integration project: **589 lượt chạy; 586 Passed; 3 Failed; 0 Skipped**. Thời gian khoảng 3 phút 27 giây.
- Chạy riêng lại ba bài Fail: 3/3 vẫn Fail. Không phải chỉ thất bại trong lượt chạy chung.
- 589 lượt chạy không tương đương 589 dòng Excel. Một theory có nhiều bộ dữ liệu; một method cũng có thể được dùng làm bằng chứng cho nhiều dòng.

### Ba bài đang Fail

| Test | Quan sát thực tế | Liên hệ workbook |
| --- | --- | --- |
| ContractPaymentApiTests.Confirm_TerminatedContract_ReadOnly | Kỳ vọng 409 CONTRACT_READ_ONLY nhưng API trả 200 và ghi nhận 100.000 đồng. | IT-FIN06-07 tại UC-FIN-06, dòng 19 đang ghi Passed. RP3 16.8 AF5 cũng quy định read-only; cần xem lại toàn bộ quy tắc thanh toán sau chấm dứt trước khi sửa. |
| SupportFinancePromotionApiTests.Refunds_TerminationRefund_ListedWithContractSource | Không tìm được refund đã seed trong danh sách; Single(predicate) thất bại. | Test bổ sung nhãn FIN-03 #16 trong code, chưa có dòng #16 tương ứng trong sheet FIN-03 hiện chỉ có 15 case. |
| SupportFinancePromotionApiTests.Refunds_TerminationRefund_RemindsWholesaleBuyer | Endpoint nhắc tài khoản trả 404 REFUND_NOT_FOUND thay vì 200. | Test bổ sung nhãn FIN-03 #17 trong code, chưa có dòng #17 tương ứng. Cần kiểm tra sự tách luồng hoàn cọc sang UC-FIN-10. |

## Đối chiếu từng dòng báo cáo

| Nhóm | Số dòng |
| --- | ---: |
| Note ghi đúng tên test, test đó đã chạy Pass; chưa suy ra toàn bộ mô tả UI/SQL của dòng đều được bao phủ | 403 |
| Ghép được bằng nhãn UC/số case trong source và test Pass; cần kiểm tra nội dung ánh xạ | 70 |
| Note dẫn file/hàm không tìm thấy trong checkout hiện tại | 114 |
| Chưa có ánh xạ có thể tái chạy từ dòng báo cáo tới test hiện có | 137 |
| Note dẫn đúng bài test nhưng bài đó đang Fail | 1 |
| Báo cáo đang Pending; giữ nguyên | 5 |

**403 + 70 dòng có test Pass chưa có nghĩa đã xác nhận toàn bộ kỳ vọng của 473 dòng đó.** Bảng chi tiết ghi rõ cách ghép; các tuyên bố về giao diện/trình duyệt không được chứng minh chỉ bằng API hoặc SQL. Việc rà bằng tên/nhãn không thay cho đọc từng assertion và kiểm tra các variant.

### Ví dụ cần xem lại ngay

- ITC-AUTH06-001 dẫn ChangePasswordIntegrationTests.cs / ChangePasswordForm_MasksFieldsAndMaintainsImmutabilityOnInspection; không tìm thấy file hoặc method đó trong mã test hiện tại.
- ITC-MKT01-001 dẫn MarketplaceBrowseSqlTests.cs / BrowseCatalog_PublicGuest_ReturnsOnlyApprovedAndPublishedProducts; không tìm thấy source đã nêu.
- IT-AUTH-04-01 ghi “Verified E2E” gồm sessionStorage và redirect, nhưng chưa có test browser hoặc log manual tương ứng trong nguồn đang rà.
- UC-RC-03-04 ghi đã kiểm clipboard trình duyệt. Bài test API/SQL không thể xác nhận thao tác clipboard nếu không thực thi giao diện. Chưa xác minh được bằng chứng này.
- Một số dòng FAR/FIN ghi Manual integration. Không có script tự động không chứng minh chúng chưa từng chạy manual; nhưng note và tester đơn thuần không đủ để tái kiểm chứng.

## Các nhóm thiếu source được dẫn trong Note

| UC | Số dòng | Case ID |
| --- | ---: | --- |
| UC-AUTH-06 | 12 | ITC-AUTH06-001, ITC-AUTH06-002, ITC-AUTH06-003, ITC-AUTH06-004, ITC-AUTH06-005, ITC-AUTH06-006, ITC-AUTH06-007, ITC-AUTH06-008, ITC-AUTH06-009, ITC-AUTH06-010, ITC-AUTH06-011, ITC-AUTH06-012 |
| UC-AUTH-07 | 2 | IT-AUTH07-12, IT-AUTH07-13 |
| UC-MKT-01 | 20 | ITC-MKT01-001, ITC-MKT01-002, ITC-MKT01-003, ITC-MKT01-004, ITC-MKT01-005, ITC-MKT01-006, ITC-MKT01-007, ITC-MKT01-008, ITC-MKT01-009, ITC-MKT01-010, ITC-MKT01-011, ITC-MKT01-012, ITC-MKT01-013, ITC-MKT01-014, ITC-MKT01-015, ITC-MKT01-016, ITC-MKT01-017, ITC-MKT01-018, ITC-MKT01-019, ITC-MKT01-020 |
| UC-MKT-02 | 18 | ITC-MKT02-001, ITC-MKT02-002, ITC-MKT02-003, ITC-MKT02-004, ITC-MKT02-005, ITC-MKT02-006, ITC-MKT02-007, ITC-MKT02-008, ITC-MKT02-009, ITC-MKT02-010, ITC-MKT02-011, ITC-MKT02-012, ITC-MKT02-013, ITC-MKT02-014, ITC-MKT02-016, ITC-MKT02-017, ITC-MKT02-018, ITC-MKT02-019 |
| UC-RC-01 | 4 | IT-RC-01-UI-001, IT-RC-01-UI-002, IT-RC-01-UI-003, IT-RC-01-UI-004 |
| UC-RC-02 | 1 | IT-RC02-19 |
| UC-RC-05 | 8 | IT-RC05-01, IT-RC05-02, IT-RC05-03, IT-RC05-04, IT-RC05-05, IT-RC05-06, IT-RC05-07, IT-RC05-08 |
| UC-RC-06 | 6 | IT-RC06-01, IT-RC06-02, IT-RC06-03, IT-RC06-04, IT-RC06-05, IT-RC06-06 |
| UC-RC-07 | 7 | IT-RC07-02, IT-RC07-03, IT-RC07-04, IT-RC07-05, IT-RC07-06, IT-RC07-07, IT-RC07-08 |
| UC-FAR-03 | 4 | IT-FAR-03-UI-001, IT-FAR-03-UI-002, IT-FAR-03-UI-003, IT-FAR-03-UI-004 |
| UC-FAR-06 | 6 | IT-FAR-06-R2-006, IT-FAR-06-REV-004, IT-FAR-06-UI-001, IT-FAR-06-UI-002, IT-FAR-06-UI-003, IT-FAR-06-UI-004 |
| UC-FIN-01 | 8 | IT-FIN01-01, IT-FIN01-02, IT-FIN01-03, IT-FIN01-04, IT-FIN01-05, IT-FIN01-06, IT-FIN01-07, IT-FIN01-08 |
| UC-FIN-02 | 3 | IT-FIN02-08, IT-FIN02-09, IT-FIN02-10 |
| UC-FIN-05 | 3 | IT-FIN05-02, IT-FIN05-03, IT-FIN05-04 |
| UC-ADM-01 | 3 | IT-ADM01-03, IT-ADM01-04, IT-ADM01-05 |
| UC-ADM-03 | 1 | IT-ADM03-14 |
| UC-ADM-05 | 3 | IT-ADM05-15, IT-ADM05-16, IT-ADM05-17 |
| UC-ADM-09 | 3 | IT-ADM09-02, IT-ADM09-03, IT-ADM09-04 |
| UC-PS-01 | 2 | IT-PS01-15, IT-PS01-16 |

## Các nhóm chưa có ánh xạ tái chạy

| UC | Số dòng |
| --- | ---: |
| UC-AUTH-04 | 8 |
| UC-AUTH-05 | 8 |
| UC-RC-03 | 8 |
| UC-RC-09 | 5 |
| UC-WB-02 | 8 |
| UC-WB-03 | 8 |
| UC-FAR-05 | 8 |
| UC-FAR-09 | 27 |
| UC-FIN-04 | 29 |
| UC-FIN-07 | 8 |
| UC-CM-01 | 12 |
| UC-VO-01 | 8 |

## Mã test bị trùng

| Mã | Vị trí |
| --- | --- |
| IT-FAR-01-UI-001 | UC-FAR-01!A26, UC-FAR-02!A29 |
| IT-FAR-01-UI-002 | UC-FAR-01!A27, UC-FAR-02!A30 |
| IT-FAR-01-UI-003 | UC-FAR-01!A28, UC-FAR-02!A31 |
| IT-FAR-01-UI-004 | UC-FAR-01!A29, UC-FAR-02!A32 |
| IT-FAR-01-UI-005 | UC-FAR-01!A30, UC-FAR-02!A33 |
| IT-FAR-06-REV-003 | UC-FAR-06!A27, UC-FAR-06!A34 |

## Cách xử lý

1. Không dùng các từ “Verified”, tên tester hoặc trạng thái Passed làm bằng chứng duy nhất.
2. Với dòng dẫn source không tồn tại: tìm đúng branch/file gốc và log của lần chạy; nếu không có, đánh dấu Not verified/Pending thay vì giữ Passed có căn cứ chưa rõ.
3. Với dòng manual/UI: cung cấp checklist thực thi, dữ liệu, actual result, thời gian và bằng chứng phù hợp, hoặc thực thi lại trên trình duyệt. Không thay bằng kết quả Unit/API.
4. Với dòng ghép theo tên/nhãn: đối chiếu từng điều kiện, expected result và variant với assertion trước khi xác nhận đủ phạm vi.
5. Với ba bài Fail: giữ log hiện tại, đối chiếu đặc tả và thiết kế rồi mới quyết định sửa code hoặc cập nhật test lỗi thời. Không sửa để chỉ đạt màu xanh.
6. Chuẩn hóa mã trùng và bổ sung hai test FIN-03 chưa nằm trong báo cáo nếu chúng còn đúng phạm vi.

## Tệp kiểm chứng

- [Ma trận toàn bộ 730 dòng](case-evidence-matrix.csv): giữ nguyên trạng thái workbook, nêu mapping, kết quả thực chạy, file/hàm thiếu và cảnh báo phạm vi UI.
- [Log chạy toàn bộ](../TestResults/FullITAudit-20261212/integration-full-audit.trx).
- [Log chạy riêng ba bài Fail](../TestResults/FullITAudit-20261212/failures-isolated-recheck.trx).
- Các JSON đi kèm lưu snapshot từng case, source inventory và mapping phục vụ đối chiếu, không phải bằng chứng thay thế cho log chạy.

Lệnh đã chạy:

```powershell
dotnet test tests/Integration/AgriSustain.IntegrationTests.csproj --no-restore --logger "trx;LogFileName=integration-full-audit.trx" --results-directory tests/TestResults/FullITAudit-20261212
```
