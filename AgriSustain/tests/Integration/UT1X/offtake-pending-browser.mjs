import { createRequire } from 'node:module';
import { mkdir } from 'node:fs/promises';
import assert from 'node:assert/strict';
const require = createRequire(import.meta.url);
const { chromium } = require(process.env.AGRISUSTAIN_TEST_PLAYWRIGHT || 'playwright');
const [origin, output] = process.argv.slice(2);
await mkdir(output, {recursive:true});
const browser = await chromium.launch({headless:true,channel:process.env.AGRISUSTAIN_TEST_BROWSER_CHANNEL || 'chrome'});
try {
  const context = await browser.newContext({timezoneId:'Asia/Ho_Chi_Minh'});
  await context.addInitScript(() => {
    const token = 'test.' + btoa(JSON.stringify({exp:2147483647,role:'WholesaleBuyer'})) + '.test';
    sessionStorage.setItem('agri_access_token',token);
    sessionStorage.setItem('agri_user_info',JSON.stringify({userId:2,fullName:'Test buyer',role:'WholesaleBuyer'}));
  });
  const page = await context.newPage();
  await page.clock.install({time:new Date('2026-10-27T01:00:00Z')});
  const originalCheckpoint=await (await context.request.get(origin+'/test-checkpoint')).json();
  const writes=[];
  page.on('request',r=>{if(r.url().includes('/api/b2b/contracts') && ['POST','PUT','DELETE','PATCH'].includes(r.method()))writes.push(r);});
  async function review() {
    await page.goto(origin+'/WholesaleBuyer/offtake-proposal.html');
    await page.locator('#proposal-form').waitFor({state:'visible'});
    await page.locator('#catalog-keyword').focus();
    await page.locator('#catalog-results button').first().click();
    await page.locator('[name=quantity]').fill('20');
    await page.locator('[name=unitPrice]').fill('25000');
    await page.locator('#proposal-next').click();
    await page.locator('[name=validFrom]').fill('2026-11-01');
    await page.locator('[name=validUntil]').fill('2026-12-20');
    await page.locator('[name=deliveryDate]').fill('2026-11-20');
    await page.locator('#proposal-next').click();
    await page.locator('#proposal-review').waitFor({state:'visible'});
  }
  await review();
  await page.screenshot({path:output+'/WB05-07-before-cancel.png',fullPage:true});
  await page.locator('#proposal-cancel').click();
  await page.waitForURL('**/WholesaleBuyer/contracts.html');
  assert.equal(writes.length,0,'Cancel must not dispatch a contract write');
  const afterCancel=await (await context.request.get(origin+'/test-checkpoint')).json();
  assert.equal(afterCancel.counts,originalCheckpoint.counts,'Cancel must not change persisted records');
  assert.equal(afterCancel.writes,0,'Cancel must not execute SQL writes');
  const cancelWrites=writes.length;
  await review();
  const responsePromise=page.waitForResponse(r=>r.url().endsWith('/api/b2b/contracts')&&r.request().method()==='POST');
  await page.locator('#proposal-next').click();
  const response=await responsePromise;
  assert.equal(response.status(),201);
  const submitted=response.request().postDataJSON();
  await page.waitForURL('**/WholesaleBuyer/contracts.html?submitted=*');
  const contractId=Number(new URL(page.url()).searchParams.get('submitted'));
  console.log(JSON.stringify({cancelWrites,submitted,contractId}));
} finally {await browser.close();}
