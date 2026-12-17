// No network, real keyboard injection or access to user data. Exercise Android controls against a recording input endpoint.
const {chromium}=require('playwright');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path');
(async()=>{
 const root=path.resolve(__dirname,'..');
 const browser=await chromium.launch({executablePath:process.env.CHROME_PATH||'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',headless:true,args:['--disable-background-networking']});
 try{
  const p=await browser.newPage({isMobile:true,hasTouch:true,viewport:{width:867,height:400},deviceScaleFactor:1});
  p.setDefaultTimeout(4500);
  const errors=[];p.on('pageerror',e=>errors.push(e.message));
  await p.route('**/*',r=>{
    const name=path.basename(new URL(r.request().url()).pathname);
    if(name==='index.html'){
      let body=fs.readFileSync(path.join(root,'src/web',name),'utf8');
      body=body.replace('<script defer src="/client.js"></script>','<link rel="stylesheet" href="/link.css"><link rel="stylesheet" href="/touch.css"><script defer src="/client.js"></script><script defer src="/touch.js"></script>');
      return r.fulfill({body,contentType:'text/html'});
    }
    for(const folder of ['src/web','src/linked','mobile/controls']){
      const file=path.join(root,folder,name);
      if(fs.existsSync(file))return r.fulfill({path:file});
    }
    return r.abort();
  });
  await p.addInitScript(()=>{
    window.EasyMobile={fullscreen(){}};window.EdWire={call:async()=>({saved:false})};
    window.events=[];
    window.EdClient={mode:()=>'测试',post:async(op,body)=>{
      if(op==='input')events.push(...body);
      if(op==='frame')return new Promise(()=>{});
      return new Response(null,{status:204});
    }};
  });
  async function load(){
    await p.goto('https://appassets.androidplatform.net/index.html');
    await p.evaluate(()=>{
      window.testSession=control=>{
        openDesk({machine:'测试主机',control,displays:[{id:0,width:1920,height:1080,primary:true}]});
        canvas.width=1920;canvas.height=1080;ready=true;layout();
      };
      testSession(true);
    });
  }
  const tap=async sel=>p.locator(sel).first().tap();
  const key=k=>'#pcKeys [data-vk="'+k+'"]';
  const drain=async()=>{await p.waitForTimeout(55);return p.evaluate(()=>events.splice(0))};
  const expectKeys=async seq=>{
    const pressed=(await drain()).filter(e=>['kd','ku'].includes(e.kind)).map(e=>e.kind==='kd'?e.key:-e.key);
    assert.deepEqual(pressed,seq);
  };
  await load();await tap('#railKeyboard');await drain();
  for(const c of 'ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789')assert.ok(await p.isVisible(key(c.charCodeAt(0))));
  for(let vk=112;vk<124;vk++)assert.ok(await p.isVisible(key(vk)));
  await tap(key(17));await tap(key(67));await expectKeys([17,67,-67,-17]);
  await tap(key(16));await tap(key(17));await tap(key(83));await expectKeys([17,16,83,-83,-16,-17]);
  await tap(key(17));await tap(key(17));await tap(key(65));await expectKeys([65,-65]);
  console.log('PASS QWERTY, numbers, F1-F12, modifier stack and cancel');
  await tap('[data-tab=short]');
  const combos=await p.locator('.oneCombo').evaluateAll(nodes=>nodes.map(n=>n.dataset.chord));
  assert.equal(combos.length,24);
  for(const text of combos){
    await tap('.oneCombo[data-chord="'+text+'"]');
    const codes=text.split(',').map(Number);
    await expectKeys([...codes,...codes.slice().reverse().map(n=>-n)]);
  }
  console.log('PASS 24 preset hotkeys press and release order');
  await tap('.deckPlus');await tap(key(17));await tap(key(16));await tap(key(86));await expectKeys([]);
  await tap('.deckSave');await tap('.savedCombo');await expectKeys([17,16,86,-86,-16,-17]);
  await load();await tap('#railKeyboard');await tap('[data-tab=short]');await tap('.savedCombo');
  await expectKeys([17,16,86,-86,-16,-17]);
  await tap('[data-tab=ime]');await p.fill('#words','测试中文');await tap('#typeForm button');
  assert.equal((await drain()).find(x=>x.kind==='text')?.text,'测试中文');
  console.log('PASS custom chord survives reload and Chinese text input');
  await tap('[data-tab=fn]');await tap('#fnKeys [data-vk="103"]');await expectKeys([103,-103]);
  await tap('[data-tab=pc]');await drain();
  const rect=await p.locator(key(8)).boundingBox();
  await p.mouse.move(rect.x+8,rect.y+8);await p.mouse.down();await p.waitForTimeout(620);await p.mouse.up();
  const repeat=await drain();
  assert.ok(repeat.filter(e=>e.kind==='kd'&&e.key===8).length>1);
  assert.equal(repeat.at(-1).kind,'ku');
  await p.mouse.down();await p.evaluate(()=>window.dispatchEvent(new Event('blur')));await p.mouse.up();
  assert.equal((await drain()).at(-1).kind,'release');
  await p.waitForTimeout(510);assert.equal((await drain()).length,0);
  console.log('PASS repeat, blur release and no stuck keys');
  await tap('#railMouse');await p.waitForTimeout(150);
  assert.ok(await p.isVisible('#simMouse'));
  assert.ok(await p.evaluate(()=>document.querySelector('.touchArrow').getBoundingClientRect().bottom<document.querySelector('#writer').getBoundingClientRect().top));
  await tap('.deckClose');await p.waitForTimeout(180);await drain();
  for(const [id,button] of [['#mouseL',0],['#mouseMiddle',1],['#mouseR',2]]){
    await tap(id);const msg=await drain();
    assert.deepEqual(msg.map(e=>[e.kind,e.button]),[['down',button],['up',button]]);
  }
  async function drag(sel,x,y,wait=30){
    const r=await p.locator(sel).boundingBox(),a=r.x+r.width/2,b=r.y+r.height/2;
    await p.mouse.move(a,b);await p.mouse.down();await p.mouse.move(a+x,b+y,{steps:6});
    await p.waitForTimeout(wait);await p.mouse.up();return drain();
  }
  const box=async selector=>p.locator(selector).boundingBox();
  const stageRect=await box('#stage');
  function near(actual,expected,label){assert.ok(Math.abs(actual-expected)<1.15,label+' '+actual+' vs '+expected);}
  async function checkAnchor(label,command){
    const mouse=await box('#simMouse'),tip=await box('.touchArrow'),desk=await box('#desk'),stage=await box('#stage');
    assert.ok(mouse&&tip&&desk,label+' missing visible components');
    near(mouse.x-tip.x,26,label+' attached horizontally');
    near(mouse.y-tip.y,6,label+' attached vertically');
    assert.ok(tip.x>=stage.x-1&&tip.y>=stage.y-1&&mouse.x+mouse.width<=stage.x+stage.width+1&&
             mouse.y+mouse.height<=stage.y+stage.height+1,label+' contained on-screen');
    const target=command||await p.evaluate(()=>({...lastPoint}));
    near(desk.x+desk.width*target.x,tip.x,label+' target X');
    near(desk.y+desk.height*target.y,tip.y,label+' target Y');
    return {mouse,tip,desk};
  }
  const initial=await checkAnchor('initial');
  assert.ok(initial.mouse.x>stageRect.width*.35&&initial.mouse.y>stageRect.height*.35);
  assert.equal(await p.locator('.mouseBar,#mouseGrip,#mouseFlip,#mouseX').count(),0);
  const movement=await drag('#mouseL',53,15);
  assert.ok(movement[0].kind==='down'&&movement.at(-1).kind==='up'&&movement.some(e=>e.kind==='move'));
  const dragged=await checkAnchor('left drag',movement.at(-1));
  near(dragged.mouse.x-initial.mouse.x,53,'mouse follows drag X');
  near(dragged.tip.y-initial.tip.y,15,'tip follows drag Y');
  const sensor=await drag('#mousePalm',39,16);
  assert.ok(sensor.some(q=>q.kind==='move')&&!sensor.some(q=>q.kind==='down'));
  const moved=await checkAnchor('palm drag',sensor.at(-1));
  near(moved.mouse.x-dragged.mouse.x,39,'palm moves panel X');
  near(moved.tip.y-dragged.tip.y,16,'palm moves arrow Y');
  await p.evaluate(()=>{
    const palm=document.querySelector('#mousePalm'),r=palm.getBoundingClientRect();
    const event=(kind,x)=>new PointerEvent(kind,{bubbles:true,pointerId:1,pointerType:'mouse',clientX:x,clientY:r.bottom-12});
    // Only down/up reach the DOM when move events were coalesced.
    const capture=palm.setPointerCapture;
    palm.setPointerCapture=()=>{};
    palm.dispatchEvent(event('pointerdown',r.left+30));
    palm.dispatchEvent(event('pointerup',r.left+62));
    palm.setPointerCapture=capture;
  });
  const swift=await drain();
  assert.ok(swift.length===1&&swift[0].kind==='move','fast swipe must not create a click');
  await checkAnchor('coalesced swipe',swift[0]);
  console.log('PASS the arrow and mouse travel together, and click coordinates follow the arrow tip');
  const scroll=await drag('#mouseWheel',0,-45,150);
  assert.ok(scroll.some(e=>e.kind==='wheel'&&e.delta===120));
  const h=await drag('#mouseWheel',37,0,230);
  assert.ok(h.filter(e=>e.kind==='wheel').length>1);assert.deepEqual(h.filter(e=>e.kind!=='wheel').map(e=>[e.kind,e.key]),[['kd',16],['ku',16]]);
  console.log('PASS simultaneous keyboard/mouse, all 3 buttons, drag and 4-way wheel');
  const cdp=await p.context().newCDPSession(p);
  async function finger(type,...points){
    await cdp.send('Input.dispatchTouchEvent',{type,touchPoints:points.map(([x,y],i)=>({x,y,id:i+1}))});
    await p.waitForTimeout(32);
  }
  async function swipe(startX,stopX,delay=0){
    await finger('touchStart',[startX,215]);
    if(delay)await p.waitForTimeout(delay);
    for(let i=1;i<=7;i++)await finger('touchMove',[startX+(stopX-startX)*i/7,215]);
    await finger('touchEnd');
  }
  async function pinch(){
    await finger('touchStart',[320,90],[490,90]);
    await finger('touchMove',[260,90],[550,90]);
    await finger('touchMove',[210,90],[600,90]);
    await finger('touchEnd');
  }
  await swipe(235,780);
  const edgeMove=await drain();
  const edge=await checkAnchor('right edge',edgeMove.at(-1));
  assert.ok(edgeMove.at(-1).x>.999);
  await tap('#mouseL');
  const edgeClick=await drain();await checkAnchor('click at last column',edgeClick[0]);
  await finger('touchStart',[350,105]);await finger('touchMove',[350,360]);await finger('touchEnd');
  const bottom=await drain();
  assert.ok(bottom.at(-1).y>.999);
  await checkAnchor('bottom right',bottom.at(-1));
  await finger('touchStart',[672,335]);await finger('touchMove',[245,126]);await finger('touchEnd');
  await drain();
  await checkAnchor('back from edges');
  await pinch();
  const enlarged=await box('#desk');
  assert.ok(enlarged.width>stageRect.width*1.7);
  const afterZoom=await checkAnchor('pinch zoom');
  await swipe(580,350,690);
  const left=await box('#desk');
  assert.ok(left.x<enlarged.x-210);
  await swipe(330,615);
  const right=await box('#desk');
  assert.ok(right.x>left.x+265);
  const afterPan=await checkAnchor('pan after zoom');
  near(afterPan.mouse.x,afterZoom.mouse.x,'panning leaves rig in place');
  near(afterPan.tip.y,afterZoom.tip.y,'panning keeps pointer in place');
  assert.deepEqual(await drain(),[],'zoom pan must not move or click mouse');
  await tap('#mouseR');
  const rightClick=await drain();
  await checkAnchor('post-pan right click',rightClick[0]);
  await swipe(100,720);await swipe(100,720);
  assert.ok(Math.abs((await box('#desk')).x-stageRect.x)<1,'left edge clamped');
  const beforeKeyMove=await box('#desk');
  await drag('#mousePalm',35,12);assert.deepEqual(await box('#desk'),beforeKeyMove);
  await checkAnchor('mouse after pan');
  await p.evaluate(()=>{lastPoint={x:1,y:1};layout();});
  const zoomCorner=await checkAnchor('zoomed bottom right');
  await swipe(210,244);const cornerPan=await checkAnchor('small pan after edge');
  near(cornerPan.desk.x-zoomCorner.desk.x,34,'edge pan does not jump');
  near(cornerPan.desk.y,zoomCorner.desk.y,'edge pan keeps other axis stable');
  await swipe(210,775);await swipe(210,775);
  await swipe(210,775);await swipe(210,775);
  await tap('#railMouse');await drain();
  await swipe(660,270,660);
  assert.ok((await box('#desk')).x<beforeKeyMove.x-360);
  assert.deepEqual(await drain(),[],'pan while mouse off must also be local');
  await tap('#railPan');await drain();
  assert.ok(Math.abs((await box('#desk')).width-1920/1080*stageRect.height)<2);
  await swipe(296,500);const direct=await drain();
  assert.ok(direct.some(e=>e.kind==='down')&&direct.some(e=>e.kind==='up'));
  console.log('PASS hold-then-pan in both directions with mouse on/off, no remote events, ordinary drag at 1x');
  await finger('touchStart',[319,210],[463,210]);
  await finger('touchMove',[235,210],[557,210]);
  // CDP's touchEnd names the lifted pointer. Keep pointer 1 on the glass.
  await cdp.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[{x:557,y:210,id:2}]});
  await p.waitForTimeout(40);
  const one=await box('#desk');
  await finger('touchMove',[425,210]);await finger('touchEnd');
  assert.ok((await box('#desk')).x>one.x+150,'pinch can continue as single finger pan');
  assert.deepEqual(await drain(),[]);
  await tap('#railPan');
  await tap('#railMouse');await tap('#railMore');await p.selectOption('#mouseStyle','pad');
  await drain();
  const palm=await drag('#mousePalm',45,34);
  assert.ok(palm.length&&palm.every(e=>e.kind==='move'));
  assert.equal((await box('#simMouse')).x,stageRect.x+8);assert.equal((await box('#simMouse')).y,stageRect.y+8);
  await tap('#railMore');await p.selectOption('#mouseStyle','mouse');
  await checkAnchor('return from touchpad');
  await tap('#railKeyboard');await p.waitForTimeout(150);await checkAnchor('keyboard raised');
  await tap('.deckClose');await p.waitForTimeout(150);await checkAnchor('keyboard closed');
  await tap('#railMouse');assert.equal(await p.isVisible('#simMouse'),false);
  assert.equal(await p.evaluate(()=>canvas.style.transform),'');
  await tap('#railKeyboard');
  for(const [width,height] of [[896,414],[740,360],[640,320],[1024,768],[390,844],[320,568]]){
    await p.setViewportSize({width,height});
    await p.evaluate(on=>setPhoneFull(on),width>height);
    await tap(width>height?'#railKeyboard':'#typing');
    for(const t of ['pc','short','fn']){
      await tap('[data-tab='+t+']');await p.waitForTimeout(80);
      const check=await p.evaluate(()=>{
        const deck=document.getElementById('phoneDeck');
        const visible=[...deck.querySelectorAll('button')].filter(n=>n.offsetWidth>0);
        return {width:deck.clientWidth,overflow:deck.scrollWidth-deck.clientWidth,
          out:visible.filter(n=>n.getBoundingClientRect().right>innerWidth+1||n.getBoundingClientRect().left<-1).map(n=>n.textContent)};
      });
      assert.ok(check.overflow<=1&&check.out.length===0,JSON.stringify({width,height,t,check}));
    }
  }
  console.log('PASS touchpad and portrait/landscape fit at 6 device sizes');
  await p.evaluate(()=>{detach();testSession(false);});
  for(const id of ['#railKeyboard','#railMouse','#simMouse','#writer','#controls'])assert.equal(await p.isVisible(id),false);
  await drain();
  await p.evaluate(()=>{document.getElementById('railMouse').click();document.getElementById('typing').click();});
  assert.deepEqual(await drain(),[]);assert.deepEqual(errors,[]);
  await p.setViewportSize({width:867,height:400});await p.waitForTimeout(200);
  await pinch();const viewer=await box('#desk');
  await swipe(540,285);
  assert.ok((await box('#desk')).x<viewer.x-200);
  assert.deepEqual(await drain(),[]);assert.deepEqual(errors,[]);
  console.log('PASS read-only pan, viewer restrictions and no JS errors');
 }finally{await browser.close()}
})().catch(err=>{console.error(err);process.exitCode=1;});
