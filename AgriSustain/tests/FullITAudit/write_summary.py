from pathlib import Path
import json,collections,xml.etree.ElementTree as ET

root=Path(__file__).parent
rows=json.loads((root/'case-evidence-matrix.json').read_text(encoding='utf-8'))
run=json.loads((root/'run-results.json').read_text(encoding='utf-8'))
cats=collections.Counter(r['auditCategory'] for r in rows)
ns={'t':'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}
trx=Path('tests/TestResults/FullITAudit-20261212/integration-full-audit.trx')
counters=ET.parse(trx).find('.//t:Counters',ns).attrib
labels={
 'NAMED_TEST_PASSED_NEEDS_SCOPE_REVIEW':'Note ghi đúng tên test, test đó đã chạy Pass; chưa suy ra toàn bộ mô tả UI/SQL của dòng đều được bao phủ',
 'LABEL_MAPPING_PASSED_NEEDS_SCOPE_REVIEW':'Ghép được bằng nhãn UC/số case trong source và test Pass; cần kiểm tra nội dung ánh xạ',
 'REFERENCED_SOURCE_NOT_FOUND':'Note dẫn file/hàm không tìm thấy trong checkout hiện tại',
 'NO_REPRODUCIBLE_CASE_MAPPING':'Chưa có ánh xạ có thể tái chạy từ dòng báo cáo tới test hiện có',
 'MAPPED_TEST_FAILS_NOW':'Note dẫn đúng bài test nhưng bài đó đang Fail',
 'WORKBOOK_PENDING_NOT_CHANGED':'Báo cáo đang Pending; giữ nguyên'}
lines=['# Rà soát kết quả Integration Test – 12/12/2026','',
 '## Kết luận','',
 '**Chưa đủ căn cứ xác nhận toàn bộ 725 dòng Passed trong Report 5.2.** Có một dòng Passed ánh xạ trực tiếp tới bài test đang Fail, 114 dòng có tham chiếu source không tìm thấy và 137 dòng chưa có ánh xạ tái chạy. Đây là kết luận về khả năng kiểm chứng hiện tại, không phải kết luận ai đã cố tình ghi giả kết quả trong quá khứ.','',
 '## Nguồn và phạm vi','',
 '- Báo cáo lấy trực tiếp từ file đang dùng trên Drive: [Report 5.2](https://docs.google.com/spreadsheets/d/1JHDbRJy3-qDswxf_Z3LmBF6pxpT4PyiM/edit). Snapshot: 730 dòng test, 725 Passed, 5 Pending; 55 UC trên 58 sheet.',
 '- Code kiểm tra là checkout hiện tại của project, nhánh dun. Chỉ thêm công cụ rà soát; không sửa code nghiệp vụ hoặc dữ liệu test để làm kết quả xanh.',
 '- Chạy toàn bộ project Integration, SQL Server localhost với các database test riêng theo fixture. Chrome dùng cho case browser đã có trong project. Không dùng các kết quả Unit Test thay cho Integration Test.',
 '- Không sửa trạng thái trên Drive trong lượt rà soát này. Các tên file không tìm thấy có thể nằm trên máy/nhánh khác; cần cung cấp source và log để xác minh.','',
 '## Kết quả thực thi','',
 f'- Toàn bộ Integration project: **{counters["total"]} lượt chạy; {counters["passed"]} Passed; {counters["failed"]} Failed; 0 Skipped**. Thời gian khoảng 3 phút 27 giây.',
 '- Chạy riêng lại ba bài Fail: 3/3 vẫn Fail. Không phải chỉ thất bại trong lượt chạy chung.',
 '- 589 lượt chạy không tương đương 589 dòng Excel. Một theory có nhiều bộ dữ liệu; một method cũng có thể được dùng làm bằng chứng cho nhiều dòng.','',
 '### Ba bài đang Fail','',
 '| Test | Quan sát thực tế | Liên hệ workbook |',
 '| --- | --- | --- |',
 '| ContractPaymentApiTests.Confirm_TerminatedContract_ReadOnly | Kỳ vọng 409 CONTRACT_READ_ONLY nhưng API trả 200 và ghi nhận 100.000 đồng. | IT-FIN06-07 tại UC-FIN-06, dòng 19 đang ghi Passed. RP3 16.8 AF5 cũng quy định read-only; cần xem lại toàn bộ quy tắc thanh toán sau chấm dứt trước khi sửa. |',
 '| SupportFinancePromotionApiTests.Refunds_TerminationRefund_ListedWithContractSource | Không tìm được refund đã seed trong danh sách; Single(predicate) thất bại. | Test bổ sung nhãn FIN-03 #16 trong code, chưa có dòng #16 tương ứng trong sheet FIN-03 hiện chỉ có 15 case. |',
 '| SupportFinancePromotionApiTests.Refunds_TerminationRefund_RemindsWholesaleBuyer | Endpoint nhắc tài khoản trả 404 REFUND_NOT_FOUND thay vì 200. | Test bổ sung nhãn FIN-03 #17 trong code, chưa có dòng #17 tương ứng. Cần kiểm tra sự tách luồng hoàn cọc sang UC-FIN-10. |','',
 '## Đối chiếu từng dòng báo cáo','',
 '| Nhóm | Số dòng |', '| --- | ---: |']
for k in labels:lines.append(f'| {labels[k]} | {cats[k]} |')
lines += ['',
 '**403 + 70 dòng có test Pass chưa có nghĩa đã xác nhận toàn bộ kỳ vọng của 473 dòng đó.** Bảng chi tiết ghi rõ cách ghép; các tuyên bố về giao diện/trình duyệt không được chứng minh chỉ bằng API hoặc SQL. Việc rà bằng tên/nhãn không thay cho đọc từng assertion và kiểm tra các variant.','',
 '### Ví dụ cần xem lại ngay','',
 '- ITC-AUTH06-001 dẫn ChangePasswordIntegrationTests.cs / ChangePasswordForm_MasksFieldsAndMaintainsImmutabilityOnInspection; không tìm thấy file hoặc method đó trong mã test hiện tại.',
 '- ITC-MKT01-001 dẫn MarketplaceBrowseSqlTests.cs / BrowseCatalog_PublicGuest_ReturnsOnlyApprovedAndPublishedProducts; không tìm thấy source đã nêu.',
 '- IT-AUTH-04-01 ghi “Verified E2E” gồm sessionStorage và redirect, nhưng chưa có test browser hoặc log manual tương ứng trong nguồn đang rà.',
 '- UC-RC-03-04 ghi đã kiểm clipboard trình duyệt. Bài test API/SQL không thể xác nhận thao tác clipboard nếu không thực thi giao diện. Chưa xác minh được bằng chứng này.',
 '- Một số dòng FAR/FIN ghi Manual integration. Không có script tự động không chứng minh chúng chưa từng chạy manual; nhưng note và tester đơn thuần không đủ để tái kiểm chứng.','',
 '## Các nhóm thiếu source được dẫn trong Note','',
 '| UC | Số dòng | Case ID |','| --- | ---: | --- |']
for uc in dict.fromkeys(r['sheet'] for r in rows):
    a=[r for r in rows if r['sheet']==uc and r['auditCategory']=='REFERENCED_SOURCE_NOT_FOUND']
    if a:lines.append(f'| {uc} | {len(a)} | '+', '.join(r['id'] for r in a)+' |')
lines += ['', '## Các nhóm chưa có ánh xạ tái chạy','', '| UC | Số dòng |', '| --- | ---: |']
for uc in dict.fromkeys(r['sheet'] for r in rows):
    a=[r for r in rows if r['sheet']==uc and r['auditCategory']=='NO_REPRODUCIBLE_CASE_MAPPING']
    if a:lines.append(f'| {uc} | {len(a)} |')
lines += ['', '## Mã test bị trùng','', '| Mã | Vị trí |', '| --- | --- |']
for caseid,n in collections.Counter(r['id'] for r in rows).items():
    if n>1:lines.append(f'| {caseid} | '+', '.join(f'{r["sheet"]}!A{r["row"]}' for r in rows if r['id']==caseid)+' |')
lines += ['', '## Cách xử lý','',
 '1. Không dùng các từ “Verified”, tên tester hoặc trạng thái Passed làm bằng chứng duy nhất.',
 '2. Với dòng dẫn source không tồn tại: tìm đúng branch/file gốc và log của lần chạy; nếu không có, đánh dấu Not verified/Pending thay vì giữ Passed có căn cứ chưa rõ.',
 '3. Với dòng manual/UI: cung cấp checklist thực thi, dữ liệu, actual result, thời gian và bằng chứng phù hợp, hoặc thực thi lại trên trình duyệt. Không thay bằng kết quả Unit/API.',
 '4. Với dòng ghép theo tên/nhãn: đối chiếu từng điều kiện, expected result và variant với assertion trước khi xác nhận đủ phạm vi.',
 '5. Với ba bài Fail: giữ log hiện tại, đối chiếu đặc tả và thiết kế rồi mới quyết định sửa code hoặc cập nhật test lỗi thời. Không sửa để chỉ đạt màu xanh.',
 '6. Chuẩn hóa mã trùng và bổ sung hai test FIN-03 chưa nằm trong báo cáo nếu chúng còn đúng phạm vi.',
 '', '## Tệp kiểm chứng','',
 '- [Ma trận toàn bộ 730 dòng](case-evidence-matrix.csv): giữ nguyên trạng thái workbook, nêu mapping, kết quả thực chạy, file/hàm thiếu và cảnh báo phạm vi UI.',
 '- [Log chạy toàn bộ](../TestResults/FullITAudit-20261212/integration-full-audit.trx).',
 '- [Log chạy riêng ba bài Fail](../TestResults/FullITAudit-20261212/failures-isolated-recheck.trx).',
 '- Các JSON đi kèm lưu snapshot từng case, source inventory và mapping phục vụ đối chiếu, không phải bằng chứng thay thế cho log chạy.',
 '', 'Lệnh đã chạy:', '', '```powershell',
 'dotnet test tests/Integration/AgriSustain.IntegrationTests.csproj --no-restore --logger "trx;LogFileName=integration-full-audit.trx" --results-directory tests/TestResults/FullITAudit-20261212',
 '```','']
(root/'README.md').write_text('\n'.join(lines),encoding='utf-8')
print(root/'README.md')
