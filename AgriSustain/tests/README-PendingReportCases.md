# Verified pending report cases

These tests cover the formerly pending rows in Reports 5.1 and 5.2 for AUTH-06,
MKT-01/02, FIN-01/02/10, RC-05/06/07 and WB-05/07.

The SQL fixtures always create and clean up a unique `AgriSustain_*Tests_<GUID>`
database. They never use the application's database catalog. Gateway, email and
shipping adapters are test edges; no real payment or email is sent.

Run the integration project with `AGRISUSTAIN_TEST_SQL_SERVER=localhost` (or a
dedicated configured test connection). Use the `UseCase` traits and include the
OfftakeSqlTests, OfftakeDisputeSqlTests and OrderFeedbackStorageTests classes.
The new Pending* classes exercise real HTTP controllers, services, EF repositories
and SQL, including one-shot query failures, post-save/pre-commit rollback,
storage cleanup, privacy boundaries, calendar cutoffs and idempotent retry.

`Browser/PendingReportBrowserTests.mjs` runs production HTML and JavaScript in
headless Chrome with an isolated browser context and local fixture API edges.
Run it from the workspace root with Node.js, Playwright and Google Chrome:

```powershell
npm install --no-save --prefix AgriSustain/tests/Browser playwright
node AgriSustain/tests/Browser/PendingReportBrowserTests.mjs
```

Results default to `outputs/browser-tests`; override with
`AGRISUSTAIN_BROWSER_RESULTS_DIR`. Set `AGRISUSTAIN_CHROME_PATH` to use a
specific Chrome executable. Playwright can also be supplied through `NODE_PATH`.
It verifies password masking/toggles, cancellation without write requests, and
the reviewed proposal payload. SQL submission/confirmation persistence is tested
separately by xUnit; this is not a single browser-to-SQL E2E run.

Report expectations were aligned with current code where explicitly requested:
public product detail omits contacts for both guest and authenticated viewers;
inactive Finance accounts receive 401; generic save failures use SERVER_ERROR;
traceability intentionally records QR scan telemetry; fee drill-down groups by
seller order. The workbooks retain code-alignment notes so these changes are
visible rather than silently treating the former expectations as verified.

After syncing the latest main, shortage settlement also requires an approved
delivery proposal and explicit confirmation of outside settlement. The same
proposal and reason replay successfully without a second invoice or commit;
a changed reason is rejected. The unit fixture includes the approval audit.

The isolated proposal email unit test checks delivery-result state transitions
and preservation of the committed proposal. Actual SQL outbox claims and retry
delivery remain covered by OfftakeSqlTests.VerifyEmailRetryAsync.
