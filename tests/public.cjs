// Integrate the Android test lab with a second synthetic, opt-in Windows screen.
// The virtual device only renders generated pixels, never the developer's desktop.
const {chromium}=require("playwright");
const fs=require("node:fs"),path=require("node:path"),assert=require("node:assert/strict");
const base=process.argv[2];
const {pin,secret}=JSON.parse(fs.readFileSync(path.join(base,'device.json'),'utf8'));
let browser;
async function run(){
  browser=await chromium.launch({headless:true,executablePath:process.env.CHROME_PATH||'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',args:['--disable-background-networking']});
  const ctx=await browser.newContext({viewport:{width:980,height:680}});
  await ctx.route('https://appassets.androidplatform.net/**',async route=>{
    const name=path.basename(new URL(route.request().url()).pathname);
    for(const f of ['src/linked/'+name,'src/web/'+name]){
      if(!fs.existsSync(f))continue;
      if(name==='index.html')return route.fulfill({contentType:'text/html',body:fs.readFileSync(f,'utf8').replace('<script defer src="/client.js">','<link rel="stylesheet" href="/link.css"><script defer src="/peerjs.min.js"></script><script defer src="/rtc.js"></script><script defer src="/link.js"></script><script defer src="/client.js">')});
      return route.fulfill({path:f});
    }
    return route.abort();
  });
  const page=await ctx.newPage();
  page.setDefaultTimeout(16000);
  const errors=[];
  page.on('pageerror',e=>{errors.push(e.message);console.error(e.message);});
  await page.addInitScript(({pin})=>{
    const handlers=[];
    window.chrome.webview={
      addEventListener(_,fn){handlers.push(fn);},
      postMessage(text){
        const q=JSON.parse(text);
        let value;
        if(q.op==='environment')value={name:'Cafe-PC-25',publicOnly:true};
        else if(q.op==='identity')value={pin};
        else if(q.op==='discover')value={url:''};
        else if(q.op==='savedDevice')value={saved:false};
        else if(['cafeState','viewerSet','tile','openViewer'].includes(q.op))value={ok:true,opened:true};
        else throw Error('Unexpected operation '+q.op);
        queueMicrotask(()=>handlers.forEach(fn=>fn({data:{id:q.id,value}})));
      }
    };
  },{pin});
  await page.goto('https://appassets.androidplatform.net/index.html');
  await page.waitForSelector('#beginPublic');
  assert.equal(await page.isVisible('#password'),false);
  await page.screenshot({path:path.join(base,'public-mode.png')});
  await page.click('#beginPublic');
  await page.waitForSelector('#matchWords');
  await page.screenshot({path:path.join(base,'public-request.png')});
  console.log("PASS temporary request displayed without private credentials");
  await page.waitForFunction(()=>!document.querySelector('#library').hidden,{}, {timeout:119000});
  console.log("PASS phone approval connected");
  assert.equal(await page.isVisible('#changePc'),false);
  assert.equal(await page.isVisible('#allowPanel'),false);
  assert.equal(await page.isVisible('#publicBanner'),true);
  assert.equal(await page.isVisible('#controls'),false);
  await page.screenshot({path:path.join(base,'public-active.png')});
  await page.waitForSelector('#beginPublic',{timeout:95000});
  assert.equal(await page.isVisible('#password'),false);
  assert.deepEqual(errors,[]);
  await page.screenshot({path:path.join(base,'public-after.png')});
  console.log('PASS phone revocation returns PC to default temporary login');
}
run().catch(e=>{console.error(e);process.exitCode=1;}).finally(async()=>{await browser?.close();});
