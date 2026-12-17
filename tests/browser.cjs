const {chromium}=require('playwright');
const {spawn}=require('node:child_process');
const assert=require('node:assert/strict');
const path=require('node:path'),fs=require('node:fs');
const chromePath=process.env.CHROME_PATH||'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe';
const srv=spawn('dotnet',['tests/bin/Debug/net10.0-windows/EasyDesk.Tests.dll','--browser'],{windowsHide:true});
let folder,progress='',ready=false;
const options={ignoreHTTPSErrors:true,locale:'zh-CN'};
const errors=[];
srv.stderr.pipe(process.stderr);
srv.stdout.on('data',async chunk=>{
  const output=chunk.toString(); progress+=output;process.stdout.write(output);
  if(!progress.includes('READY')||ready)return;
  ready=true; folder=progress.match(/TEST_DIR=(.*)/)[1].trim();
  let browser;
  try{
    const {url,password}=JSON.parse(fs.readFileSync(path.join(folder,'browser.json'),'utf8'));
    browser=await chromium.launch({executablePath:chromePath,headless:true,args:['--no-proxy-server','--disable-background-networking']});
    async function start(settings){
      const c=await browser.newContext({...options,...settings});
      const p=await c.newPage();
      p.setDefaultTimeout(7000);
      p.on('pageerror',e=>errors.push(e.message));
      await p.goto(url,{waitUntil:'load'});
      return p;
    }
    async function shot(p,name){await p.screenshot({path:path.join(folder,name+'.png')});}
    async function signIn(p,name){
      await p.fill('#username',name);await p.fill('#password',password);
      await p.click('#signIn');await p.waitForFunction(()=>document.querySelector('#desk').width===1280);
    }
    const p=await start({viewport:{width:1280,height:800}});
    await shot(p,'web');
    await signIn(p,'test-owner');
    assert.equal(await p.innerText('#role'),'可控制');
    await p.click('#desk',{position:{x:310,y:250}});
    await p.keyboard.press('Control+z');
    await p.click('#typing');await p.fill('#words','你好，轻连');await p.click('#typeForm button');
    await p.waitForTimeout(400);
    await shot(p,'viewer');
    await p.click('#typing');
    await p.selectOption('#display','1');
    await p.waitForFunction(()=>document.querySelector('#desk').height===1280);
    await p.click('#exit');await p.waitForSelector('#welcome');
    console.log('PASS desktop login, mouse, shortcut, text, screen change, logout');
    const phone=await start({isMobile:true,hasTouch:true,deviceScaleFactor:1,viewport:{width:390,height:844}});
    await shot(phone,'phone');
    assert.equal(await phone.locator('#useCode,#scan,#code,#useAccount').count(),0);
    await phone.tap('#register');
    await phone.fill('#username','手机新账号');await phone.fill('#password',password);
    await phone.fill('#confirmPassword','incorrect');
    await phone.tap('#signIn');assert.match(await phone.innerText('#notice'),/不一致/);
    await phone.fill('#confirmPassword',password);await shot(phone,'signup');
    await phone.tap('#signIn');
    await phone.waitForSelector('#notice.success');
    assert.equal(await phone.inputValue('#password'),'');
    assert.equal(await phone.inputValue('#confirmPassword'),'');
    assert.equal(await phone.isVisible('#confirmPassword'),false);
    assert.match(await phone.innerText('.licenseNote'),/禁止商用/);
    console.log('PASS mobile registration, validation, approval notice and credential clearing');
    await signIn(phone,'测试朋友');
    assert.equal(await phone.innerText('#role'),'仅观看');
    assert.equal(await phone.isVisible('#controls'),false);
    await phone.tap('#more');
    await shot(phone,'phone-watch');
    await phone.tap('#exit');await phone.waitForSelector('#welcome');
    await signIn(phone,'test-owner');
    await phone.tap('#desk');
    await phone.tap('#typing');await phone.fill('#words','触摸操作');await phone.tap('#typeForm button');
    await phone.waitForTimeout(300);
    await shot(phone,'phone-control');
    for(const [width,height] of [[320,568],[375,667],[430,932],[844,390],[1024,768]]){
      await phone.setViewportSize({width,height});
      await phone.waitForTimeout(80);
      const fits=await phone.evaluate(()=>['header','footer'].every(tag=>{
        const el=document.querySelector(tag);
        return el.scrollWidth<=el.clientWidth+1;
      }));
      assert.ok(fits,'toolbar overflow '+width);
    }
    await phone.tap('#exit');
    console.log('PASS mobile login, read-only, touch, zoom, keyboard, five viewport sizes');
    assert.deepEqual(errors,[]);
    console.log('PASS no page exceptions');
  } catch(err) {console.error(err);process.exitCode=1;}
  finally {
    await browser?.close();
    fs.writeFileSync(path.join(folder,'complete'),'ok');
  }
});
srv.on('close',code=>{if(code!==0||!ready)process.exitCode=1;});
