// Run with Node + Playwright and a local Chromium. Only loads local client assets.
// Fake identity and API responses isolate view behavior from SQL, SMTP and banks.
const {chromium}=require("playwright");
const assert=require("node:assert/strict");
const path=require("node:path");
const fs=require("node:fs");
const client=path.resolve(__dirname,"../../../Client");
async function run(){
 const browser=await chromium.launch(process.env.CHROME_PATH?{executablePath:process.env.CHROME_PATH}:{});
 try {
 const page=await browser.newPage();
 page.setDefaultTimeout(2500);
 const errors=[];
 page.on('pageerror',e=>errors.push(e.message));
 await page.route("**/*",route=>{
   const url=new URL(route.request().url());
   const file=path.resolve(client,"."+url.pathname);
   if(url.hostname!=="fixture.test"||!file.startsWith(client+path.sep))return route.abort();
   if(url.pathname.endsWith("/components.js"))return route.fulfill({contentType:"application/javascript",body:`
    Auth.requireAuth=()=>true;
    window.calls=[];
    API.request=async (path,options={})=>{
     calls.push([path,options.method||"GET"]);
     const p=new URL(path,location.origin), filters=Object.fromEntries(p.searchParams);
     if(window.offline)return {success:false,status:500,error:"Fixture read failure"};
     const data=path.includes("/finance/farmer-payouts/42")?{
       id:42,code:"FPO42",recipient:{bankCode:"TEST",accountNumber:"12345",accountHolder:"Test Farm",verificationStatus:"Verified"},
       farmer:"Farm 7",gross:10000,net:9400,commission:500,deduction:100,version:"a".repeat(64),history:[],
       sources:[{id:11,reference:"INV42",gross:10000}],status:"Pending",canProcess:true,canReject:true}:
       path.includes("/harvest-batches/42")?{harvestBatchId:42,batchCode:"MANGO42",productId:7,productName:"Mango",unit:"kg",
       qrEligible:true,logCount:1,actualHarvestDate:"2026-01-01",harvestDate:"2026-01-01",expirationDate:"2026-01-15",availableQuantity:9,harvestYield:10,
       commitments:[],seasonName:"Jan",farmName:"Farm",qrIdentity:"QR42",traceabilityUrl:"https://fixture.test/trace/42",
       qrPng:document.createElement("canvas").toDataURL()}:
       path.endsWith("/context")?{farmerName:"Farm 7",recipient:{bankName:"Demo",accountNumber:"0123",accountHolder:"Farm 7"},sources:[
       {id:11,reference:"COMP11",channel:"PreOrder",isPreOrderCompensation:true,eligible:true,gross:10000,commission:500,deduction:100,net:9400},
       {id:12,reference:"CON12",channel:"Contract",eligible:false,holdReason:"Hợp đồng chưa hoàn thành"}]}:
       path.endsWith("/preview")?{canCreate:true,expectedBalance:"demo",gross:10000,commission:500,deduction:100,net:9400}:
       path.endsWith("/farmers")?[{id:7,name:"Farm 7"}]:
       path.endsWith("/options")?{products:[{productId:7,productName:"Mango",unit:"kg"}],today:"2026-01-02",orchards:[],seasons:[],activities:["Gieo trồng","Tưới nước"]}:
       {filters,seasons:[{id:7,name:"Farm 7"}],items:[],total:0,chart:[],dateBasis:"EventDate",currency:"VND",
        generatedAt:"2026-01-02T01:00:00Z",totals:{sales:12000,receipts:9000,eligible:7000,held:2000,commission:0,refunds:0,deposits:0,payout:0}};
     return {success:true,data};
    };`});
   return fs.existsSync(file)&&fs.statSync(file).isFile()?route.fulfill({path:file}):route.abort();
 });
 const q=s=>page.locator(s);
 const calls=()=>page.evaluate(()=>window.calls);
 const last=async()=>new URL((await calls()).at(-1)[0],"https://fixture.test").searchParams;
 const open=async name=>{await page.goto("https://fixture.test/"+name.replace(/(?=\?|$)/,".html"));assert.deepEqual(errors,[])};
 const click=async id=>q(id).first().evaluate(e=>e.click());
 const ok=id=>{assert.deepEqual(errors,[]);console.log("PASS",id)};
 await open("Farmer/revenue");
 const initial=await last();
 assert.equal(Date.parse(initial.get("to"))-Date.parse(initial.get("from")),29*86400000);
 assert.equal(initial.get("page"),"1");
 assert.match(await q("#salesMetric").innerText(),/12.000/);
 ok("FAR-09-008");
 for(const channel of ["Retail","Wholesale","PreOrder","Contract"]){
   await q("#revenueChannel").selectOption(channel);
   await click("#applyRevenue");
   assert.equal((await last()).get("channel"),channel);
   assert.equal(await q("#historyChannel").inputValue(),channel);
   assert.ok((await q("#revenueChannel option:checked").innerText()).trim());
 }
 ok("FAR-09-009");
 for(const [id,value] of [["Season","7"],["Stage","Goods"],["Status","Eligible"]])
   await q("#revenue"+id).selectOption(value);
 await click("#applyRevenue");
 const params=await last();
 assert.deepEqual(["season","paymentStage","settlementState"].map(k=>params.get(k)),["7","Goods","Eligible"]);
 await click('[data-screen-go="transactions"]');
 assert.equal(await q("#historySeason").inputValue(),"7");
 assert.equal(await q("#historyStatus").inputValue(),"Eligible");
 await click("#resetHistory");
 assert.equal((await last()).toString(),initial.toString());
 await click('[data-screen-go="dashboard"]');
 await q("#revenueChannel").selectOption("Retail");
 await click("#applyRevenue");
 await click("#resetRevenue");
 assert.equal((await last()).toString(),initial.toString());
 assert.match(await q("#salesMetric").textContent(),/12.000/);
 await click('[data-screen-go="transactions"]');
 ok("FAR-09-010/012");
 await page.evaluate(()=>{window.fetch=async()=>new Response("",{status:503})});
 await click("#exportRevenue");
 assert.equal(await q("#feedback.bad").count(),1);
 assert.ok(await q("#exportRevenue").isEnabled());
 ok("FAR-09-018");
 const before=(await calls()).length;
 await q("#historyFrom").evaluate(e=>e.value="2099-01-01");
 await click("#applyHistory");
 assert.equal((await calls()).length,before);
 assert.ok(await q(".field-error").count());
 assert.match(await q("#salesMetric").textContent(),/12.000/);
 ok("FAR-09-014");
 await page.evaluate(()=>window.offline=true);
 await click("#resetHistory");
 assert.equal(await q("#salesMetric").textContent(),"—");
 assert.ok(await q("#exportRevenue").isDisabled());
 assert.ok(await q("#feedback.bad").count());
 ok("FAR-09-020");
 await open("Farmer/revenue");
 await click('[data-screen-go="requests"]');
 await click('[data-screen-go="request-create"]');
 assert.ok(await q('[data-source="12"]').isDisabled());
 assert.match(await q("#requestSourceRows").textContent(),/Hợp đồng chưa hoàn thành/);
 assert.ok(await q('[data-source="11"]').isEnabled());
 await click("#submitRequest");
 assert.ok(await q(".field-error").count());
 assert.ok(!(await calls()).some(([,m])=>m==="POST"));
 await q('[data-source="11"]').check();
 assert.match(await q("#requestNet").textContent(),/9.400/);
 await click("#submitRequest");
 await q("#confirmCancel").click();
 assert.ok(!(await calls()).some(([p,m])=>m==="POST"&&!p.endsWith("/preview")));
 ok("FAR-09-021/022/023/026");
 await open("FinanceStaff/farmer-payouts");
 await q("#payoutSearch").fill("FPO123");
 await q("#payoutFarmerFilter").selectOption("7");
 await q("#payoutStatusFilter").selectOption("Pending");
 await q("#payoutFrom").fill("2026-01-01");
 await q("#payoutTo").fill("2026-01-02");
 await click("#applyPayoutFilter");
 assert.deepEqual(Object.fromEntries(await last()),{page:"1",keyword:"FPO123",farmerId:"7",status:"Pending",from:"2026-01-01",to:"2026-01-02"});
 assert.ok(await q("#payoutEmpty").isVisible());
 assert.equal(await q("#feedback.bad").count(),0);
 await page.evaluate(()=>window.offline=true);
 await click("#resetPayoutFilter");
 assert.equal(await q("#feedback.bad").count(),1);
 ok("FIN-04-007/008");
 await open("FinanceStaff/farmer-payouts?requestId=42");
 assert.match(await q("#savedRecipient").textContent(),/12345/);
 assert.match(await q("#savedNet").textContent(),/9.400/);
 assert.match(await q("#sourceRows").textContent(),/INV42/);
 await click("#processPayout");
 assert.match(await q("#confirmText").textContent(),/12345/);
 await q("#confirmCancel").click();
 assert.ok(await q("#qrPaymentBox").isHidden());
 assert.ok((await calls()).every(([,method])=>method==="GET"));
 ok("FIN-04-010/011");
 await click("#rejectRequest");
 for (const [reason,expected] of [["   ",/lý do từ chối/],["a".repeat(501),/500/]]){
   await q("#rejectReason").evaluate((e,s)=>{e.value=s;e.dispatchEvent(new Event("input",{bubbles:true}))},reason);
   await click("#confirmReject");
   assert.match(await q("#rejectReason-field-error").textContent(),expected);
   assert.ok((await calls()).every(([,method])=>method==="GET"));
 }
 await q("#closeReject").click();
 ok("FIN-04-015/016");
 await open("Farmer/farming-logs");
 assert.ok(await q("#rows .empty-state").count());
 await click("#newLog");
 assert.ok(await q("#logdescription").isVisible());
 assert.ok(await q("#logactivity").isEnabled());
 assert.ok(await q("#logexecution").evaluate(e=>e.required));
 ok("FAR-02-UI-001");
 await click('#logForm [type="submit"]');
 assert.ok(!(await calls()).some(([,method])=>method!=="GET"));
 assert.ok(await q("#logForm :invalid").count());
 ok("FAR-02-UI-002");
 await q("#logdescription").fill("Unsaved draft");
 await click('#logForm [data-go="list"]');
 await click("#newLog");
 assert.equal(await q("#logdescription").inputValue(),"");
 assert.ok(!(await calls()).some(([,method])=>method!=="GET"));
 ok("FAR-02-UI-003");
 await click('#logForm [data-go="list"]');
 await q("#filterStatus").selectOption("Tưới nước");
 await q("#filters").evaluate(e=>e.requestSubmit());
 assert.equal((await last()).get("activity"),"Tưới nước");
 assert.ok(await q("#rows .empty-state").isVisible());
 ok("FAR-02-UI-004");
 await page.evaluate(()=>window.offline=true);
 await q("#filters").evaluate(e=>e.requestSubmit());
 assert.ok(await q("#feedback").isVisible());
 assert.doesNotMatch(await q("#feedback").textContent(),/Fixture read failure/);
 await page.evaluate(()=>window.offline=false);
 await q("#filters").evaluate(e=>e.requestSubmit());
 assert.ok(await q("#rows .empty-state").isVisible());
 ok("FAR-02-UI-005");
 for(const [name,id] of [["crop-seasons","01"],["harvest-batches","04"],["complaints","10"]]){
   await open("Farmer/"+name);
   if(id!=="10")await q("#keyword").fill("unmatched");
   await q("#filters").evaluate(e=>e.requestSubmit());
   if(id!=="10")assert.equal((await last()).get("keyword"),"unmatched");
   assert.equal((await q("#rows").textContent()).trim(),await page.evaluate(k=>k==="10"?Messages.farmerComplaint.empty:Messages.farm.MSG124,id));
   await page.evaluate(()=>window.offline=true);
   await q("#filters").evaluate(e=>e.requestSubmit());
   assert.ok(await q("#feedback").isVisible());
   await page.evaluate(()=>window.offline=false);
   await q("#filters").evaluate(e=>e.requestSubmit());
   assert.ok((await q("#rows").textContent()).trim());
   ok("FAR-"+id+" empty/error/retry");
 }
 await open("Farmer/harvest-batches?id=42");
 await click("#generateQr");
 assert.equal(await q("#qrStatus").textContent(),"QR42");
 assert.equal(await q("#qrLookup").getAttribute("href"),"https://fixture.test/trace/42");
 const download=page.waitForEvent("download",{timeout:3500});
 await click("#downloadQr");
 const file=await download;
 assert.equal(file.suggestedFilename(),"MANGO42.png");
 const png=fs.readFileSync(await file.path());
 assert.equal(png.subarray(1,4).toString(),"PNG");
 assert.equal(png.readUInt32BE(16),1300);
 assert.equal(png.readUInt32BE(20),510);
 await page.evaluate(()=>{window.print=()=>window.printed=true});
 await click("#printQr");
 assert.ok(await page.evaluate(()=>window.printed));
 assert.equal(await q("#qrStatus").textContent(),"QR42");
 assert.ok((await calls()).every(([,method])=>method==="GET"));
 ok("FAR-04-UI-002/003/004 label metadata, download, print invocation");
 }finally{await browser.close()}
}
run().catch(e=>{console.error(e);process.exitCode=1});
