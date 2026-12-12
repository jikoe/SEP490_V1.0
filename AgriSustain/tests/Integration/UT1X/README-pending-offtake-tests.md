# Pending integration cases: WB-05, WB-07, FIN-10

Executed on 12 December 2026 against SQL Server `localhost` using disposable
`AgriSustain_CommerceTests_<GUID>` databases. Application database and bank accounts
are not modified. Bank lookup is a test gateway and never initiates a transfer.

The expectations come from `Report-5.2_Integration Test (4).xlsx`.

| Workbook ID | Result | Evidence |
| --- | --- | --- |
| IT-WB05-05 | Passed | All four invalid variants return 400/MSG48 without saving contracts, versions, confirmations, milestones or notifications. Expected aligned with RP3 7.3 AF1, which does not prescribe an API field-error bag. |
| IT-WB05-06 | Passed | RetailCustomer and buyer with Pending company approval get 403, without SQL writes. |
| IT-WB05-07 | Passed | Chrome opens the real proposal page. Cancel sends no write request and leaves SQL counts unchanged. Confirm sends 201; SQL stores exactly the submitted terms and the buyer confirmation. |
| IT-WB05-08 | Passed | Failure injected after EF SQL writes and before transaction commit rolls back all partial records. The scoped middleware fix returns HTTP 500/code MSG49 without exception details; the same-request retry succeeds with 201. |
| IT-WB07-05 | Passed | GET returns correct milestone and all five invoice metadata fields without SQL writes. Expected aligned with RP3 11.3.2: Download PDF refers to the contract; invoice download URLs are not specified. |
| IT-WB07-07 | Passed | Simulated SQL command read timeout returns friendly 500/MSG126, without exception details. The same authenticated client successfully retries the detail request. |
| IT-FIN10-06 | Passed | No matching debit moves the ticket to NeedsReconciliation. Reopening restores exactly the saved transfer plan, including OCR reference and QR URL. |
| IT-FIN10-07 | Passed | Reconcile a late SePay deposit on a cancelled contract with a note. SQL stores one buyer refund with that note and keeps the contract Cancelled. Repeating confirmation returns 409 and creates no second refund. |

After-fix run: **8 executed, 8 Passed, 0 Failed, 0 Skipped**.
Related existing offtake tests: **17/17 Passed** after the code change.
See `tests/TestResults/PendingIT-20261212/pending-it-after-fix.trx`,
`existing-offtake-after-fix.trx` and
`WB05-07-before-cancel.png` in the same results directory.

The first run retained all original workbook expectations and recorded 5 Passed,
3 Failed in `pending-it-final.trx`. RP3 was then checked directly on Drive:
7.3 AF1 / MSG48 does not prescribe an API error-bag format, 11.3.2 describes invoice
metadata and contract PDF, and MSG49 covers proposal submission failure. Only
those two unsupported test expectations were corrected. The application's
unexpected proposal-send failure now uses MSG49, retaining HTTP 500, logging and
rollback. The client shows the corresponding friendly proposal-send failure.
The original failure log is retained. This run does not retest the other 722 cases.
Only WB05-05, WB05-08 and WB07-05 are updated in the shared Drive workbook for this
authorized edit; the other five previously Pending rows are unchanged there.

## Running

Select an isolated SQL Server with CREATE DATABASE permission, as documented in
`tests/README-Commerce.md`. Set `AGRISUSTAIN_TEST_SQL_SERVER` (or the existing
test connection variable). For the browser case, Node and Playwright must be
available. `AGRISUSTAIN_TEST_NODE` can specify the Node executable and
`AGRISUSTAIN_TEST_PLAYWRIGHT` can specify the installed Playwright package folder.
Chrome is the default browser channel; override it with
`AGRISUSTAIN_TEST_BROWSER_CHANNEL` if needed.

```powershell
dotnet test tests/Integration/AgriSustain.IntegrationTests.csproj --filter 'FullyQualifiedName~IT_WB05_|FullyQualifiedName~IT_WB07_|FullyQualifiedName~IT_FIN10_' --logger 'trx;LogFileName=pending-it-final.trx' --results-directory tests/TestResults/PendingIT-20261212
```

The browser test serves the actual Client files from a temporary loopback server
and forwards contract API requests to the real controller/service/repository SQL
test host. Authentication is seeded through the test-only scheme. The business
profile prerequisite is projected from the seeded SQL profile by the bridge.
Browser date is fixed to the SQL fixture's date. Neither login nor profile API
behavior is within this case's coverage.
