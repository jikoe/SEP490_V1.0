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
     if(window.offline)return {success:false,status:0};
     if(path.startsWith("/farmer/revenue/payment-requests")){
       if(path.endsWith("/context"))return {success:true,data:{farmerName:"Farm 7",recipient:{bankName:"Demo",accountNumber:"0123",accountHolder:"Farm 7"},sources:[
         {id:11,reference:"COMP11",channel:"PreOrder",eligible:true,gross:10000,commission:500,deduction:100,net:9400},
         {id:12,reference:"CON12",channel:"Contract",eligible:false,holdReason:"Hợp đồng chưa hoàn thành"},
         {id:13,reference:"PAID13",channel:"Retail",eligible:false,holdReason:"Đã chi trả"}]}};
       if(path.endsWith("/preview"))return {success:true,data:{canCreate:!window.zero,expectedBalance:"demo",gross:10000,commission:500,deduction:window.zero?9500:100,net:window.zero?0:9400,sources:[{id:11,eligible:true}]}};
       if(options.method==="POST"){
         (window.attempts??=[]).push(options.body);
         if(attempts.length===1)return {success:false,status:500,error:"Không thể lưu khoản chi trả hoặc kết quả đối soát. Nếu đã chuyển khoản, hãy kiểm tra giao dịch cũ, không chuyển lại."};
         return {success:true,data:{id:1,message:Messages.payout.notificationFailed}};
       }
       const items=["Pending","Rejected","Processed"].map((payoutStatus,i)=>({id:i+1,code:"REQ"+i,payoutStatus,netAmount:9400,at:"2026-01-02"}));
       if(path.includes("?"))return {success:true,data:{items,total:3}};
       const row=items[Number(path.split("/").pop())-1];
       return {success:true,data:{...row,status:row.payoutStatus,recipient:{accountNumber:"12345",bankCode:"TEST",accountHolder:"Farm 7"},
         gross:10000,commission:500,deduction:100,net:9400,sources:[{reference:"REF-"+row.code,gross:10000}],
         history:[{occurredAt:row.at,action:row.payoutStatus,reason:"EVENT-"+row.code}],
         bankTransferRef:row.id===3?"BANK-003":null,rejectionReason:row.id===2?"Sai thông tin":null}};
     }
     if(path.startsWith("/farmer/revenue/transaction/"))return {success:true,data:{id:"id3",reference:"row3",channel:"Contract",stage:"Goods",state:"Held",deductions:1500,holdReason:"Đang đối soát",transferReference:"REF-039",season:"Mango"}};
     if(path.startsWith("/farmer/revenue?")){
       const channels=["Retail","Wholesale","PreOrder","Contract"];
       const items=channels.map((channel,i)=>({channel,id:"id"+i,reference:"row"+i,season:i===1?null:"Mango",stage:i===2?"Deposit":"Goods",state:i===3?"Held":"Eligible",sales:(i+1)*1000,receipts:0,payout:0}))
       .filter(r=>!window.empty&&(!filters.unlinkedSeason||r.season===null)&&(!filters.season||r.season==="Mango")&&(!filters.paymentStage||r.stage===filters.paymentStage)&&(!filters.settlementState||r.state===filters.settlementState)&&(!filters.channel||filters.channel===r.channel));
       return {success:true,data:{items,chart:items,total:items.length,filters,dateBasis:"EventDate",currency:"VND",generatedAt:"2026-01-01",seasons:[{id:7,name:"Mango"}],totals:{sales:items.reduce((n,r)=>n+r.sales,0)},message:items.length?"":Messages.business.emptyRevenue}};
     }
     if(path.includes("/finance/farmer-payouts?")&&filters.keyword){
      return {success:true,data:{total:1,items:[{id:42,code:"FPO42",farmer:"Farm 7",payoutStatus:"Pending",netAmount:10000}]}};
     }
     const data=path.includes("/finance/farmer-payouts/42")?{
       id:42,code:"FPO42",recipient:{bankCode:"TEST",accountNumber:"12345",accountHolder:"Test Farm",verificationStatus:"Verified"},
       farmer:"Farm 7",gross:10000,net:9400,commission:500,deduction:100,version:"a".repeat(64),history:[],
       sources:[{id:11,reference:"INV42",gross:10000}],status:"Failed",canProcess:false,canReject:false}:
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
 const initialFilter=Object.fromEntries(await last());
 for(const prefix of ["revenue","history"]){
   if(prefix==="history")await click('[data-screen-go="transactions"]');
   await q("#"+prefix+"Season").selectOption("unlinked");
   await click(prefix==="history"?"#applyHistory":"#applyRevenue");
   assert.equal((await last()).get("unlinkedSeason"),"true");
   assert.ok(!(await last()).get("season"));
   assert.equal(await q("#revenueRows tr").count(),1);
   assert.match(await q("#revenueRows").textContent(),/row1/);
   assert.equal((await q("#salesMetric").textContent()).replace(/\D/g,""),"2000");
   await click(prefix==="history"?"#resetHistory":"#resetRevenue");
   const criteria=[["Season","7"],["Stage","Goods"],["Status","Eligible"]];
   for(const [idx,amount] of [8000,7000,6000,1000].entries()){
     for(const [key,value] of idx===3?criteria:[criteria[idx]])await q("#"+prefix+key).selectOption(value);
     await click(prefix==="history"?"#applyHistory":"#applyRevenue");
     assert.equal(await q("#revenueRows tr").count(),idx===3?1:3);
     assert.equal((await q("#salesMetric").textContent()).replace(/\D/g,""),String(amount));
     assert.equal(await q('#revenueChart rect:not([height="0"])').count(),idx===3?1:3);
     const before=await calls();
     await q("#"+prefix+"From").evaluate(e=>e.value="2099-01-01");
     await click(prefix==="history"?"#applyHistory":"#applyRevenue");
     assert.deepEqual(await calls(),before);
     assert.ok((await q(".field-error").allTextContents()).includes(await page.evaluate(()=>Messages.business.invalidDates)));
     assert.equal((await q("#salesMetric").textContent()).replace(/\D/g,""),String(amount));
     await click(prefix==="history"?"#resetHistory":"#resetRevenue");
     assert.deepEqual(Object.fromEntries(await last()),initialFilter);
   }
 }
 ok("FAR-09-003/010");
 await open("Farmer/revenue");
 for(const prefix of ["revenue","history"]){
  if(prefix==="history") await click('[data-screen-go="transactions"]');
  for(const [i,v] of ["Retail","Wholesale","PreOrder","Contract"].entries()){
   await q("#"+prefix+"Channel").selectOption(v);
   await click(prefix==="history"?"#applyHistory":"#applyRevenue");
   assert.equal((await last()).get("channel"),v);
   assert.equal(await q("#revenueChannel").inputValue(),v);
   assert.equal(await q("#historyChannel").inputValue(),v);
   assert.equal(await q("#revenueRows tr").count(),1);
   assert.ok((await q("#revenueRows").textContent()).includes("row"+i));
   assert.equal((await q("#salesMetric").textContent()).replace(/\D/g,""),String((i+1)*1000));
   assert.equal(await q('#revenueChart rect:not([height="0"])').count(),1);
  }
 }
 await click('[data-screen-go="dashboard"]');
 assert.equal(await q("#revenueChannel").inputValue(),"Contract");
 assert.match(await q("#salesMetric").textContent(),/4.000/);
 ok("FAR-09-009/011");
 await page.evaluate(()=>window.empty=true);
 await click("#applyRevenue");
 assert.equal(await q("#feedbackText").textContent(),await page.evaluate(()=>Messages.business.emptyRevenue));
 assert.equal(await q("#revenueRows tr").count(),0);
 assert.equal(await q('#revenueChart rect:not([height="0"])').count(),0);
 assert.equal((await q("#salesMetric").textContent()).replace(/\D/g,""),"0");
 ok("FAR-09-019");
 await page.evaluate(()=>window.offline=true);
 await click("#applyRevenue");
 assert.equal(await q("#feedbackText").textContent(),await page.evaluate(()=>Messages.business.loadFailed));
 assert.ok(await q("#exportRevenue").isDisabled());
 assert.equal(await q("#salesMetric").textContent(),"—");
 ok("FAR-09-020");
 await open("Farmer/revenue");
 await click('[data-screen-go="transactions"]');
 await page.evaluate(()=>{
   window.fetch=async url=>{window.exportURL=url;return new Response("demo")};
   HTMLAnchorElement.prototype.click=function(){window.downloadName=this.download};
 });
 for(const format of ["xlsx","csv"]){
   await q("#exportFormat").selectOption(format);
   await click("#exportRevenue");
   await page.waitForFunction(ext=>window.downloadName?.endsWith("."+ext),format);
   assert.equal(await page.evaluate(()=>new URL(window.exportURL,location.href).searchParams.get("format")),format);
   assert.equal(await q("#feedbackText").textContent(),await page.evaluate(()=>Messages.business.exported));
   assert.ok(await q("#exportRevenue").isEnabled());
   ok("FAR-09-Export-"+format);
 }
 await page.evaluate(()=>{window.fetch=async()=>new Response("",{status:503})});
 const before=await calls();
 await click("#exportRevenue");
 assert.equal(await q("#feedbackText").textContent(),await page.evaluate(()=>Messages.business.exportFailed));
 assert.match(await q("#salesMetric").textContent(),/10.000/);
 assert.deepEqual(await calls(),before);
 ok("FAR-09-018");
 await open("FinanceStaff/farmer-payouts");
 assert.equal(await q("#feedbackText").textContent(),await page.evaluate(()=>Messages.payout.empty));
 await page.evaluate(()=>window.offline=true);
 await click("#applyPayoutFilter");
 assert.equal(await q("#feedbackText").textContent(),await page.evaluate(()=>Messages.payout.loadFailed));
 assert.equal(await q("#payoutRows tr").count(),0);
 ok("FIN-04-008");
 await open("FinanceStaff/farmer-payouts?requestId=42");
 assert.equal(await q("#failureText").textContent(),await page.evaluate(()=>Messages.payout.failed));
 assert.ok(await q("#processPayout").isDisabled());
 assert.ok(await q("#qrPaymentBox").isHidden());
 assert.ok((await calls()).every(([,m])=>m==="GET"));
 ok("FIN-04-027");
 await open("Farmer/revenue");
 await click('[data-screen-go="transactions"]');
 await click('[data-transaction="id3"]');
 for(const value of ["REF-039","Đang đối soát","Mango","row3","1.500"])assert.ok((await q("#revenueDetail").innerText()).includes(value),value);
 await click('#screen-detail [data-screen-go="transactions"]');
 assert.ok(await q("#screen-transactions").isVisible());
 assert.ok((await calls()).every(([,m])=>m==="GET"));
 ok("FAR-09-015");
 for(const screen of ["dashboard","transactions"]){
   await open("Farmer/revenue");
   if(screen==="transactions")await click('[data-screen-go="transactions"]');
   await click('#screen-'+screen+' [data-screen-go="requests"]');
   await click('[data-screen-go="request-create"]');
   assert.ok(await q('[data-source="11"]').isEnabled());
   for(const id of [12,13])assert.ok(await q('[data-source="'+id+'"]').isDisabled());
   assert.match(await q("#requestSourceRows").innerText(),/Hợp đồng chưa hoàn thành/);
   assert.match(await q("#requestSourceRows").innerText(),/Đã chi trả/);
   for(const v of ["0123","Demo","Farm 7"])assert.ok((await q("#requestRecipient").innerText()).includes(v));
   await page.evaluate(()=>window.zero=true);
   await q('[data-source="11"]').check();
   assert.ok(await q("#submitRequest").isDisabled());
   await q('[data-source="11"]').uncheck();
   await page.evaluate(()=>window.zero=false);
   await q('[data-source="11"]').check();
   for(const [key,value] of Object.entries({Gross:10000,Fee:500,Deduction:100,Net:9400}))
     assert.equal(Number((await q("#request"+key).textContent()).replace(/\D/g,"")),value);
   assert.ok(await q("#submitRequest").isEnabled());
   await click("#submitRequest");
   await click("#confirmOk");
   assert.match(await q("#feedbackText").textContent(),/Không thể lưu khoản chi trả/);
   await click("#submitRequest");
   await click("#confirmOk");
   const attempts=await page.evaluate(()=>window.attempts);
   assert.equal(attempts.length,2);
   assert.ok(attempts[0].requestKey);
   assert.deepEqual(attempts[0],attempts[1]);
   assert.deepEqual(attempts[1].selectedSourceIds,[11]);
   assert.equal(await q("#requestDetailCode").innerText(),"REQ0");
   assert.equal(await q("#feedbackText").textContent(),await page.evaluate(()=>Messages.payout.notificationFailed));
 }
 ok("FAR-09-021/022/027");
 for(const i of [1,2,3]){
   await open("Farmer/revenue");
   await click('[data-screen-go="requests"]');
   const row=q("#requestRows tr").nth(i-1);
   const label=await row.locator("td").nth(2).innerText();
   assert.ok(label.trim());
   await click('[data-request="'+i+'"]');
   assert.equal(await q("#requestDetailState").innerText(),label);
   assert.equal(await q("#requestDetailCode").innerText(),"REQ"+(i-1));
   assert.ok((await q("#requestHistory").innerText()).includes("EVENT-REQ"+(i-1)));
   const body=await q("#requestDetails").innerText();
   assert.ok(body.includes("REF-REQ"+(i-1)));
   assert.equal(body.includes("BANK-003"),i===3);
   assert.equal(body.includes("Sai thông tin"),i===2);
   assert.match(await q("#requestDetailSummary").innerText(),/9.400/);
   assert.ok((await calls()).every(([,method])=>method==="GET"));
 }
 ok("FAR-09-030");
 await open("Farmer/crop-seasons");
 await q("#keyword").fill("NO_MATCH_9462");
 await q("#filters").evaluate(e=>e.requestSubmit());
 assert.equal((await last()).get("keyword"),"NO_MATCH_9462");
 assert.ok((await q("#rows .empty-state").textContent()).trim());
 await page.evaluate(()=>window.offline=true);
 await q("#filters").evaluate(e=>e.requestSubmit());
 assert.ok(await q("#feedback").isVisible());
 await page.evaluate(()=>window.offline=false);
 await q("#filters").evaluate(e=>e.requestSubmit());
 assert.equal((await last()).get("keyword"),"NO_MATCH_9462");
 assert.ok(await q("#rows .empty-state").isVisible());
 ok("FAR-01-UI-004/005");
 }finally{await browser.close()}
}
run().catch(e=>{console.error(e);process.exitCode=1});
