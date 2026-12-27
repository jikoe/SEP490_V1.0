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
    window.Components={init(){}};
    Auth.isAuthenticated=()=>true;
    Auth.getUserRole=()=>"RetailCustomer";
    Auth.getUserInfo=()=>({id:102});
    window.calls=[];
    const cart=()=>{const items=[701,702,703].filter(id=>!JSON.parse(sessionStorage.getItem("removed")||"[]").includes(id)).map(id=>({
       cartItemId:id,farmerProfileId:id,productName:"Mango"+id,farmName:"Farm"+id,isAvailable:true,isSelected:id!==703,unit:"quả",quantityStep:1,quantity:3,unitPrice:30000,retailPrice:30000,subtotal:90000,availableQuantity:12}));
       const selectedCount=items.filter(i=>i.isSelected).length;
       return {success:true,data:{items,selectedCount,selectedSubtotal:selectedCount*90000,messages:[]}}};
    API.refreshCart=async()=>cart();
    API.updateCartItemQuantity=async(...args)=>{calls.push(args);return cart()};
    API.removeCartItems=async ids=>{calls.push(ids);sessionStorage.setItem("removed",JSON.stringify(ids));return cart()};
    `});
   return fs.existsSync(file)&&fs.statSync(file).isFile()?route.fulfill({path:file}):route.abort();
 });
 const q=s=>page.locator(s);
 const calls=()=>page.evaluate(()=>window.calls);
 const last=async()=>new URL((await calls()).at(-1)[0],"https://fixture.test").searchParams;
 const open=async name=>{await page.goto("https://fixture.test/"+name.replace(/(?=\?|$)/,".html"));assert.deepEqual(errors,[])};
 const click=async id=>q(id).first().evaluate(e=>e.click());
 const ok=id=>{assert.deepEqual(errors,[]);console.log("PASS",id)};
 await open("RetailCustomer/cart");
 for(const raw of ["","abc","0","-1","1.5"]){
   const line=q("#cart-quantity-701");
   await line.evaluate((e,v)=>{e.value=v;e.dispatchEvent(new Event("change",{bubbles:true}))},raw);
   assert.equal(await line.getAttribute("aria-invalid"),"true");
   assert.ok((await q(".field-error").allTextContents()).includes(await page.evaluate(()=>CART_MESSAGES.invalidQuantity("quả"))));
   assert.deepEqual(await calls(),[]);
 }
 await page.reload();
 assert.equal(await q("#cart-quantity-701").inputValue(),"3");
 ok("RC-01-UI-002");
 await click("#btn-remove-selected");
 await click('[data-action="close-remove"]');
 assert.deepEqual(await calls(),[]);
 assert.equal(await q('[data-action="quantity"]').count(),3);
 assert.match(await q("#summary-subtotal").innerText(),/180.000/);
 await click("#btn-remove-selected");
 await click('[data-action="confirm-remove"]');
 assert.deepEqual(await calls(),[[701,702]]);
 await page.reload();
 assert.equal(await q('[data-action="quantity"]').count(),1);
 assert.equal(await q("#cart-quantity-703").inputValue(),"3");
 assert.equal((await q("#summary-subtotal").innerText()).replace(/\D/g,""),"0");
 ok("RC-01-UI-003");
 }finally{await browser.close()}
}
run().catch(e=>{console.error(e);process.exitCode=1});
