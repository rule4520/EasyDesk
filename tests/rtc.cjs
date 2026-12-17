// Exercise two local WebRTC peers. The test substitutes a local signaling broker and never publishes an ID.
const {chromium}=require('playwright'), assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),{spawn}=require('node:child_process');
const {createInterface}=require('node:readline');
const srv=spawn('dotnet',['tests/bin/Debug/net10.0-windows/EasyDesk.Tests.dll','--rtc'],{windowsHide:true});
const io=createInterface({input:srv.stdout});
const outstanding=new Map();
let dir, browser;
srv.stderr.pipe(process.stderr);
const trace=process.env.TRACE;
io.on('line',line=>{
  if(line.startsWith('TEST_DIR='))dir=line.slice(9);
  if(line.startsWith('{')){
    const {id,value}=JSON.parse(line);
    outstanding.get(id)?.(value);outstanding.delete(id);
  }
  if(line==='READY')run().catch(e=>{console.error(e.message);process.exitCode=1;})
    .finally(async()=>{await browser?.close();srv.stdin.end('STOP\n');});
});
srv.on('exit',code=>{if(code)process.exitCode=1;});
async function run(){
  let signed=0,authenticated=0;
  const {pin,secret}=JSON.parse(fs.readFileSync(path.join(dir,'device.json')));
  const origin='https://appassets.androidplatform.net/';
  const sockets=new Map();
  browser=await chromium.launch({headless:true,executablePath:process.env.CHROME_PATH||'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
    args:['--no-proxy-server','--disable-background-networking']});
  const ctx=await browser.newContext();
  await ctx.route('**/*',async route=>{
    const uri=new URL(route.request().url());
    if(uri.hostname==='0.peerjs.com')return route.fulfill({body:'local-test-'+Math.random().toString(36).slice(2),headers:{'Access-Control-Allow-Origin':'*'}});
    if(uri.origin+'/'!==origin)return route.abort();
    const name=path.basename(uri.pathname);
    for(const folder of ['src/linked','src/web']){
      const file=folder+'/'+name;
      if(!fs.existsSync(file))continue;
      if(name==='index.html')return route.fulfill({contentType:'text/html',body:fs.readFileSync(file,'utf8').replace('<script defer src="/client.js">','<link rel="stylesheet" href="/link.css"><script defer src="/peerjs.min.js"></script><script defer src="/rtc.js"></script><script defer src="/link.js"></script><script defer src="/client.js">')});
      return route.fulfill({path:file});
    }
    return route.abort();
  });
  await ctx.routeWebSocket('**/*',socket=>{
    const u=new URL(socket.url()),src=u.searchParams.get('id');
    sockets.set(src,socket);
    socket.onMessage(raw=>{
      const packet=JSON.parse(raw);
      if(trace)console.log('Signal',packet.type);
      if(packet.type==='HEARTBEAT')return;
      const target=sockets.get(packet.dst);
      if(target)target.send(JSON.stringify({...packet,src}));
      else socket.send(JSON.stringify({type:'EXPIRE',src:packet.dst}));
    });
    socket.send(JSON.stringify({type:'OPEN'}));
  });
  async function prepare(host){
    const page=await ctx.newPage();
    page.setDefaultTimeout(12500);
    page.on('pageerror',err=>console.error('PAGE',err.message));
    page.on('console',msg=>{if(trace)console.log(host?'HOST':'CLIENT',msg.text().slice(0,150));});
    await page.exposeFunction('nativeTest',async text=>{
      const q=JSON.parse(text);
      if(trace)console.log('BRIDGE',q.op);
      if(!host&&['identity','discover'].includes(q.op)){
        await page.evaluate(data=>window.nativeReply(data),{id:q.id,value:q.op==='identity'?{pin}:{url:''}});
        return;
      }
      if(!host)throw Error('unexpected LAN request');
      if(q.op==='state'){if(q.info==='ready')await page.evaluate(()=>window.hostReady=true);return;}
      if(q.op==='gone')return;
      if(q.op==='login')authenticated++;
      if(q.op==='prove')signed++;
      const value=await new Promise(resolve=>{outstanding.set(q.id,resolve);srv.stdin.write(text+'\n');});
      if(q.op==='signup'&&trace)console.log('signup response',value.status);
      if(q.op==='prove'&&signed===1)value.sig='AAAA';
      if(!page.isClosed())await page.evaluate(data=>window.nativeReply(data),{id:q.id,value});
    });
    await page.addInitScript(()=>{
      window.EasyMobile={send:s=>window.nativeTest(s)};
      const RTC=window.RTCPeerConnection;
      window.RTCPeerConnection=class extends RTC{
        constructor(opts){super({...opts,iceServers:[]});}
      };
    });
    await page.goto(origin+(host?'host':'index')+'.html');
    return page;
  }
  const host=await prepare(true);
  await host.waitForFunction(()=>window.hostReady);
  const client=await prepare(false);
  assert.equal(await client.locator('#scan,#link,#useCode').count(),0);
  await client.fill('#username','test-owner');await client.fill('#password',secret);
  await client.click('#signIn');
  await client.waitForFunction(()=>!document.querySelector('#signIn').disabled);
  const warning=await client.innerText('#notice');
  assert.ok(warning.includes('身份校验'),warning);
  assert.equal(authenticated,0);console.log('PASS untrusted host blocked before credentials');
  await client.click('#signIn');
  await client.waitForFunction(()=>document.querySelector('#desk').width===1280||!document.querySelector('#signIn').disabled&&document.querySelector('#notice').textContent!=='');
  assert.equal(await client.innerText('#notice'),'');
  assert.equal(authenticated,1);
  await client.waitForFunction(()=>document.querySelector('#desk').width===1280);
  await client.click('#desk',{position:{x:650,y:210}});
  await client.waitForFunction(()=>document.getElementById('desk').getContext('2d').getImageData(116,276,1,1).data[0]<190);
  assert.match(await client.innerText('#status'),/异地/);
  console.log('PASS WebRTC peer identity, login, native session, desktop delta and touch');
  await client.click('#exit');await client.waitForTimeout(500);
  console.log('PASS WebRTC logout');
  await client.click('#register');
  await client.fill('#username','远程申请');await client.fill('#password',secret);
  await client.fill('#confirmPassword',secret);await client.click('#signIn');
  await client.waitForFunction(()=>!document.querySelector('#signIn').disabled);
  assert.ok(await client.isVisible('#notice.success'),await client.innerText('#notice'));
  assert.equal(authenticated,1);
  console.log('PASS verified WebRTC signup without automatic login');
}
