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
    API.getFarmerProductOptions=async()=>({success:true,data:{categories:[],certificates:[],canManage:true}});
    API.getFarmerProducts=async()=>({success:true,data:{items:[],total:0}});
    API.getFarmerProductDetail=async()=>({success:true,data:{id:88,productId:88,productName:"Mango",unit:"kg",unitLocked:true,approvalStatus:"Approved",images:[]}});
    API.createFarmerProduct=API.updateFarmerProduct=async()=>{calls.push(["product","POST"]);return {success:false}};
    API.request=async (path,options={})=>{
     calls.push([path,options.method||"GET"]);
     const p=new URL(path,location.origin), filters=Object.fromEntries(p.searchParams);
     if(window.offline)return {success:false,status:0};
     if(path.startsWith("/farmer/complaints")){
       const dueAt=new Date(Date.now()+48*3600000).toISOString();
       const ticket={id:9,orderCode:"ORDER-9",reason:"Quality",status:"UnderReview",requestStatus:"Pending",dueAt,
         buyerEvidence:[],requests:[{id:10,canRespond:true,instructions:"Evidence #10",status:"Pending",dueAt,requestedAt:new Date().toISOString()}],history:[]};
       return {success:true,data:path.endsWith("/9")?ticket:{items:[ticket],total:1}};
     }
     const season={cropSeasonId:7,seasonName:"Test season",productId:7,productName:"Mango",cropVariety:"Cat Hoa Loc",cultivatedArea:5,plantingDate:"2026-01-01",estimatedHarvestDate:"2026-10-05",estimatedYield:100,yieldUnit:"kg",status:"Planned",harvestBatches:[],recordedHarvestYield:0,commitments:[{source:"CON7",quantity:20,unit:"kg"}],history:[]};
     if(path.startsWith("/farmer/crop-seasons")&&!path.endsWith("/options")){
       if(options.method==="POST")return {success:false,status:400,error:Messages.farm.MSG92,data:{errors:{estimatedHarvestDate:[Messages.farm.MSG92]}}};
       return {success:true,data:path.endsWith("/7")?season:{items:[season],total:1}};
     }
     const data=path.includes("/harvest-batches/42")?{harvestBatchId:42,batchCode:"MANGO42",productId:7,productName:"Mango",unit:"kg",
       qrEligible:true,logCount:1,actualHarvestDate:"2026-01-01",harvestDate:"2026-01-01",expirationDate:"2026-01-15",availableQuantity:9,harvestYield:10,reservedQuantity:1,estimatedYield:100,
       commitments:[],seasonName:"Jan",farmName:"Farm",qrIdentity:"QR42",traceabilityUrl:"https://fixture.test/trace/42",
       qrPng:document.createElement("canvas").toDataURL()}:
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
 await open("Farmer/crop-seasons");
 await click("#newSeason");
 const field=n=>q('#seasonForm [name="'+n+'"]');
 for(const n of ["name","product","kind","variety","area","plant","estimate","yield","unit"]){
   assert.ok(await field(n).isVisible(),n);
   assert.ok(await field(n).evaluate(e=>e.required),n);
 }
 await field("product").selectOption("7");
 await field("unit").selectOption("kg");
 for(const [n,v] of Object.entries({name:"Mango plan",variety:"Cat Hoa Loc",area:"2",yield:"10",plant:"2026-10-03",estimate:"2026-10-01"}))await field(n).fill(v);
 await q("#seasonForm").evaluate(e=>e.requestSubmit());
 assert.equal(await field("estimate").getAttribute("aria-invalid"),"true");
 assert.equal(await field("name").inputValue(),"Mango plan");
 assert.equal(await field("variety").inputValue(),"Cat Hoa Loc");
 await field("estimate").fill("2026-10-10");
 await field("yield").fill("-1");
 await q("#seasonForm").evaluate(e=>e.requestSubmit());
 assert.equal(await field("yield").getAttribute("aria-invalid"),"true");
 assert.equal(await field("name").inputValue(),"Mango plan");
 assert.equal(await field("variety").inputValue(),"Cat Hoa Loc");
 ok("FAR-01-UI-002");
 await open("Farmer/crop-seasons");
 await click('[data-open="7"]');
 assert.match(await q("#commitments").textContent(),/CON7: 20 kg/);
 assert.equal(await q("#commitments :is(input,textarea,select)").count(),0);
 assert.ok(await q('#completeForm [name="actual"]').evaluate(e=>e.readOnly||e.disabled));
 ok("FAR-01-UI-001");
 assert.ok(await field("name").isVisible());await field("name").fill("Unsaved");
 await click('#seasonForm [data-go="list"]');
 await click('[data-open="7"]');
 assert.equal(await field("name").inputValue(),"Test season");
 assert.ok((await calls()).every(([,m])=>m==="GET"));
 ok("FAR-01-UI-003 discard, simulated API");
 await open("Farmer/harvest-batches?id=42");
 assert.ok(await q('#batchForm [name="yield"]').evaluate(e=>e.readOnly||e.disabled));
 assert.equal(await q('#batchForm [name="yield"]').inputValue(),"10");
 assert.equal(await q('#batchForm [name="available"]').inputValue(),"9 kg");
 ok("FAR-04-UI-001 held stock display");
 await q("#expiry").fill("2026-01-20");
 await click('#batchForm [data-go="list"]');
 assert.ok((await calls()).every(([,m])=>m==="GET"));
 await page.reload();
 assert.equal(await q("#expiry").inputValue(),"2026-01-15");
 await click("#generateQr");
 assert.equal(await q("#qrStatus").textContent(),"QR42");
 assert.ok((await calls()).every(([,m])=>m==="GET"));
 ok("FAR-04-UI-005 discard, simulated API");
 await open("Farmer/complaints");
 await click('[data-open="9"]');
 assert.match(await q("#requestDetails").textContent(),/Evidence #10/);
 assert.ok(await q("#explanation").isEnabled());
 await q("#explanation").fill("          short       ");
 await q("#evidence").setInputFiles({name:"invalid.txt",mimeType:"text/plain",buffer:Buffer.from("text")});
 await click("#submit");
 assert.equal(await q("#explanation").getAttribute("aria-invalid"),"true");
 assert.equal(await q("#evidence").getAttribute("aria-invalid"),"true");
 assert.ok((await calls()).every(([,m])=>m==="GET"));
 ok("FAR-10-UI-002 client validation");
 for(const [control,msg] of [["explanation","explanationInvalid"],["evidence","evidenceInvalid"]]){
   const node=q("#"+control+"Error");
   assert.equal(await node.innerText(),await page.evaluate(m=>Messages.farmerComplaint[m],msg));
   assert.ok(await node.isVisible());
   assert.ok(await node.evaluate((e,id)=>e.getBoundingClientRect().bottom<=e.getRootNode().getElementById(id).getBoundingClientRect().top+1,control));
 }
 await q("#explanation").fill("Unsaved test response");
 await click("#submit");
 assert.equal(await q("#explanation").inputValue(),"Unsaved test response");
 assert.equal(await q("#explanationError").innerText(),"");
 assert.ok(await q("#evidenceError").isVisible());
 assert.ok((await calls()).every(([,m])=>m==="GET"));
 ok("FAR-10-UI-002 field messages and retained valid explanation");
 const before=await q("#history").innerText();
 page.once("dialog",d=>d.accept());
 await click("#cancel");
 await click('[data-open="9"]');
 assert.equal(await q("#explanation").inputValue(),"");
 assert.equal(await q("#history").innerText(),before);
 assert.ok((await calls()).every(([,m])=>m==="GET"));
 ok("FAR-10-UI-003 discard, simulated API");
 await open("Farmer/products");
 await click('[onclick="openEditor(null)"]');
 assert.ok(await q("#edit-unit").isEnabled());
 assert.ok(await q('#edit-unit option[value="kg"]').count());
 await q("#edit-name").fill("Unsaved mango");
 page.once("dialog",d=>d.accept());
 await click('[onclick="closeEditor()"]');
 assert.ok(await q("#product-list-view").isVisible());
 await click('[onclick="openEditor(null)"]');
 assert.equal(await q("#edit-name").inputValue(),"");
 await page.evaluate(()=>openEditor(88));
 assert.ok(await q("#edit-unit").isDisabled());
 assert.equal(await q("#edit-unit").inputValue(),"kg");
 assert.deepEqual(await calls(),[]);
 ok("FAR-03-UI-001/004 browser discard and unit lock");
 }finally{await browser.close()}
}
run().catch(e=>{console.error(e);process.exitCode=1});
