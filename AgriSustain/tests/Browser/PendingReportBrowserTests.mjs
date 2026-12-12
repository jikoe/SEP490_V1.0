import fs from 'node:fs/promises';
import path from 'node:path';
import http from 'node:http';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
const { chromium } = createRequire(import.meta.url)('playwright');

const root=path.resolve('AgriSustain/Client');
const out=path.resolve(process.env.AGRISUSTAIN_BROWSER_RESULTS_DIR || 'outputs/browser-tests');
await fs.mkdir(out,{recursive:true});
const writes=[];const results=[];
const auth=`window.Auth={requireAuth:()=>true,getUserInfo:()=>({email:'fixture@example.test'}),getUserRole:()=> 'RetailCustomer',getLandingPageForRole:()=>'/RetailCustomer/index.html'};`;
const api=`window.API={async request(p,o={}){const r=await fetch('/api'+p,{...o,headers:{'Content-Type':'application/json'},body:o.body?JSON.stringify(o.body):undefined});return {success:r.ok,status:r.status,data:await r.json()};},changePassword(b){return this.request('/auth/change-password',{method:'POST',body:b});}};`;
const server=http.createServer(async(req,res)=>{
  try {
    const url=new URL(req.url,'http://localhost');
    if(url.pathname.startsWith('/api/')){
      let body='';for await(const chunk of req)body+=chunk;
      if(req.method!=='GET')writes.push({path:url.pathname,method:req.method,body:body?JSON.parse(body):null});
      let data=url.pathname.includes('/catalog')?{products:[{id:301,farmerId:201,name:'Rice',farmer:'Test farm',category:'Grain',unit:'kg',minimumQuantity:10,availableQuantity:500}],supportEmail:null}
        :url.pathname==='/api/profile/business'?{companyName:'Fixture buyer',representativeName:'Buyer',businessAddress:'Test address',taxCode:'0123456789'}:{id:71,code:'OFTC-BROWSER'};
      res.writeHead(req.method==='GET'?200:201,{'Content-Type':'application/json'});res.end(JSON.stringify(data));return;
    }
    if(url.pathname.endsWith('/js/auth.js')||url.pathname.endsWith('/js/api.js')||url.pathname.endsWith('/js/components.js')){
      res.writeHead(200,{'Content-Type':'text/javascript'});res.end(url.pathname.endsWith('/auth.js')?auth:url.pathname.endsWith('/api.js')?api:'');return;
    }
    if(url.pathname.endsWith('/RetailCustomer/index.html')||url.pathname.endsWith('/WholesaleBuyer/contracts.html')){
      res.writeHead(200,{'Content-Type':'text/html'});res.end('<!doctype html><title>Fixture destination</title><h1>Destination</h1>');return;
    }
    const target=path.resolve(root,'.'+decodeURIComponent(url.pathname));
    if(!target.startsWith(root+path.sep))throw new Error('outside fixture root');
    const bytes=await fs.readFile(target);const ext=path.extname(target);
    res.writeHead(200,{'Content-Type':({'.html':'text/html; charset=utf-8','.js':'text/javascript','.css':'text/css','.svg':'image/svg+xml'})[ext]||'application/octet-stream'});res.end(bytes);
  } catch {res.writeHead(404);res.end('Not found');}
});
await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
const base=`http://127.0.0.1:${server.address().port}`;
let browser;
async function run(ids,test){
  const context=await browser.newContext({viewport:{width:1440,height:1100}});const page=await context.newPage();
  await page.route('**/*',route=>new URL(route.request().url()).origin===base?route.continue():route.abort());
  try{await test(page);for(const caseId of ids)results.push({caseId,status:'Passed'});}
  catch(error){for(const caseId of ids)results.push({caseId,status:'Failed',error:error.message});}
  finally{await context.close();}
}
try{
  browser=await chromium.launch({...(process.env.AGRISUSTAIN_CHROME_PATH
    ? {executablePath:process.env.AGRISUSTAIN_CHROME_PATH} : {channel:'chrome'}),
    headless:true,args:['--disable-background-networking']});
  await run(['ITC-AUTH06-001'],async page=>{
    writes.length=0;await page.goto(base+'/Guest/change-password.html');
    for(const id of ['currentPassword','newPassword','confirmPassword'])assert.equal(await page.locator('#'+id).getAttribute('type'),'password');
    await page.locator('#password-reveal').check();
    for(const id of ['currentPassword','newPassword','confirmPassword'])assert.equal(await page.locator('#'+id).getAttribute('type'),'text');
    await page.locator('#password-reveal').uncheck();
    for(const id of ['currentPassword','newPassword','confirmPassword'])assert.equal(await page.locator('#'+id).getAttribute('type'),'password');
    assert.equal(writes.length,0);await page.screenshot({path:out+'/password-masking.png'});
  });
  await run(['ITC-AUTH06-011'],async page=>{
    writes.length=0;await page.goto(base+'/Guest/change-password.html');
    await page.locator('#currentPassword').fill('OldPass123');await page.locator('#newPassword').fill('FreshPass123');await page.locator('#confirmPassword').fill('FreshPass123');
    await page.locator('#password-back').click();await page.waitForURL('**/RetailCustomer/index.html');assert.equal(writes.length,0);
    await page.goto(base+'/Guest/change-password.html');
    for(const id of ['currentPassword','newPassword','confirmPassword'])assert.equal(await page.locator('#'+id).inputValue(),'');
    assert.equal(writes.length,0);
  });
  await run(['IT-WB05-07'],async page=>{
    writes.length=0;
    const openReview=async()=>{
      await page.goto(base+'/WholesaleBuyer/offtake-proposal.html');
      await page.locator('#catalog-keyword').focus();await page.getByRole('button',{name:'Rice — Test farm (kg)',exact:true}).click();
      await page.locator('[name=quantity]').fill('20');await page.locator('[name=unitPrice]').fill('25000');
      await page.locator('#proposal-next').click();
      const date=days=>new Date(Date.now()+days*86400000).toISOString().slice(0,10);
      await page.locator('[name=validUntil]').fill(date(40));await page.locator('[name=deliveryDate]').fill(date(20));
      await page.locator('#proposal-terms-mode').click();
      await page.locator('[name=articleTitle]').fill('Điều khoản giao hàng');
      await page.locator('[name=articleBody]').fill('Giao đúng sản phẩm và số lượng đã thống nhất.');
      await page.locator('#proposal-next').click();await page.locator('#proposal-review').waitFor({state:'visible'});
      assert.match(await page.locator('#proposal-review').innerText(),/Rice/);
      assert.match(await page.locator('#proposal-review-terms').innerText(),/Giao đúng sản phẩm/);
    };
    await openReview();assert.equal(writes.length,0);await page.locator('#proposal-cancel').click();
    await page.waitForURL('**/WholesaleBuyer/contracts.html');assert.equal(writes.length,0);
    await openReview();await page.screenshot({path:out+'/proposal-review.png'});
    await page.locator('#proposal-next').click();await page.waitForURL('**/contracts.html?submitted=71');
    assert.equal(writes.length,1);assert.equal(writes[0].path,'/api/b2b/contracts');
    const sent=writes[0].body;assert.equal(sent.productId,301);assert.equal(sent.farmerId,201);
    assert.equal(sent.quantity,20);assert.equal(sent.unitPrice,25000);assert.match(sent.deliveryTerms,/Giao đúng sản phẩm/);
    assert.match(sent.requestId,/^[0-9a-f-]{36}$/i);
  });
} finally{
  await browser?.close();await new Promise(resolve=>server.close(resolve));
  await fs.writeFile(out+'/browser-results.json',JSON.stringify({source:'AgriSustain/tests/Browser/PendingReportBrowserTests.mjs',generatedAt:new Date().toISOString(),scope:'Real Chrome with production HTML/modules and fixture API edges; SQL submission is verified separately by xUnit.',results},null,2));
}
console.log(JSON.stringify(results,null,2));
if(results.some(r=>r.status!=='Passed'))process.exitCode=1;
