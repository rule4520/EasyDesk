'use strict';
// Local-only controls in the Android application. The host accepts the same virtual key codes
// and normalized mouse coordinates as the desktop client.
(()=>{
  if(!onPhone)return;
  const app=$('session'),writer=$('writer'),controls=$('controls'),rail=$('sideRail');
  const icon=id=>'<svg aria-hidden="true"><use href="#'+id+'"/></svg>';
  const el=(tag,cls,text)=>{
    const node=document.createElement(tag);if(cls)node.className=cls;
    if(text!=null)node.textContent=text;return node;
  };
  const button=(label,cls,click)=>{
    const b=el('button',cls,label);b.type='button';if(click)b.onclick=click;return b;
  };
  const clamp=(n,lo,hi)=>Math.min(Math.max(lo,hi),Math.max(lo,n));
  const usable=()=>!!session?.control&&ready;
  const mods=[17,16,18,91];
  const keyNames=new Map([[8,'退格'],[9,'Tab'],[13,'Enter'],[16,'Shift'],[17,'Ctrl'],[18,'Alt'],[19,'Pause'],[20,'Caps'],[27,'Esc'],[32,'空格'],[33,'PgUp'],[34,'PgDn'],[35,'End'],[36,'Home'],[37,'←'],[38,'↑'],[39,'→'],[40,'↓'],[44,'PrtSc'],[45,'Ins'],[46,'Del'],[91,'Win'],[93,'菜单'],[106,'Num ×'],[107,'Num +'],[109,'Num −'],[110,'Num .'],[111,'Num /'],[144,'Num'],[145,'ScrLk']]);
  for(let n=48;n<=90;n++)if(n<=57||n>=65)keyNames.set(n,String.fromCharCode(n));
  for(let n=0;n<12;n++)keyNames.set(112+n,'F'+(n+1));
  for(let n=0;n<10;n++)keyNames.set(96+n,'Num '+n);
  const punctuation={192:['\u0060','~'],189:['-','_'],187:['=','+'],219:['[','{'],221:[']','}'],220:['\\','|'],186:[';',':'],222:["'",'"'],188:[',','<'],190:['.','>'],191:['/','?']};
  for(const [key,labels] of Object.entries(punctuation))keyNames.set(+key,labels[0]);
  const upper=new Map(Object.entries(punctuation).map(([k,v])=>[+k,v[1]]));
  [...')!@#$%^&*('].forEach((v,i)=>upper.set(i+48,v));
  const letters=s=>[...s].map(k=>k.charCodeAt(0));
  const standard=[
    [[27,1.35],112,113,114,115,116,117,118,119,120,121,122,123,[46,1.35]],
    [192,...letters('1234567890'),189,187,[8,2]],
    [[9,1.5],...letters('QWERTYUIOP'),219,221,[220,1.5]],
    [[20,1.85],...letters('ASDFGHJKL'),186,222,[13,2.15]],
    [[16,2.15],...letters('ZXCVBNM'),188,190,191,[16,1.65],[38,1.2]],
    [[17,1.55],[91,1.32],[18,1.3],[32,4.5],[18,1.22],[93,1.16],[17,1.35],[37,1.25],[40,1.25],[39,1.25]]
  ];
  const extra=[
    [[44,145,19],[45,36,33],[46,35,34],[17,38,16],[37,40,39]],
    [[144,[111,1,'÷'],[106,1,'×'],[109,1,'−']],[[103,1,'7'],[104,1,'8'],[105,1,'9'],[107,1,'+']],
     [[100,1,'4'],[101,1,'5'],[102,1,'6'],[8,1,'⌫']],[[97,1,'1'],[98,1,'2'],[99,1,'3'],[9,1,'Tab']],
     [[96,2,'0'],[110,1,'.'],[13,1,'↵']]]
  ];
  const shortcuts=[
    ['复制',17,67],['粘贴',17,86],['剪切',17,88],['全选',17,65],['撤销',17,90],['重做',17,89],
    ['保存',17,83],['查找',17,70],['另存为',17,16,83],['新建',17,78],['打开',17,79],['打印',17,80],
    ['切换窗口',18,9],['显示桌面',91,68],['文件管理',91,69],['任务视图',91,9],['截取屏幕',91,16,83],['切换输入法',91,32],
    ['新标签页',17,84],['切换标签',17,9],['恢复标签',17,16,84],['刷新',17,82],['任务管理器',17,16,27],['开始菜单',91]
  ];
  const keyText=keys=>keys.map(k=>keyNames.get(k)).join('+');
  const savedKey='ql-key-chords-v1';
  let saved=[];
  try{
    const raw=JSON.parse(localStorage.getItem(savedKey)||'[]');
    if(Array.isArray(raw))saved=raw.filter(a=>Array.isArray(a)&&a.length>=2&&a.length<=5&&new Set(a).size===a.length&&a.every(k=>keyNames.has(k)));
  }catch{}
  let tab='pc',capture=false,picked=[],edit=false,expanded=false;
  const armed=new Set(),heldMods=new Map(),downKeys=new Map(),counts=new Map();
  const activeKeys=()=>mods.filter(k=>armed.has(k)||[...heldMods.values()].some(x=>x.code===k));
  const allKeys=[];
  let infoTimer;
  const deck=el('div','inputDeck');deck.id='phoneDeck';
  const bar=el('div','deckTop'),tabs=el('div','deckTabs'),actions=el('div','deckActions');
  const hint=el('div','deckHint');hint.setAttribute('role','status');
  const pc=el('div','keySheet'),fn=el('div','auxSheet'),short=el('div','shortcutSheet'),ime=el('div','imeSheet');
  pc.id='pcKeys';fn.id='fnKeys';short.id='comboKeys';ime.id='imeKeys';
  const pages={pc,fn,short,ime},tabButtons={};
  for(const [id,name] of [['pc','电脑键盘'],['short','快捷键'],['fn','数字/导航'],['ime','输入法']]){
    let b=button(name,'deckTab',()=>switchTab(id));
    b.dataset.tab=id;tabButtons[id]=b;tabs.append(b);
  }
  const plus=button('＋ 组合','deckPlus',()=>record(true));
  const manage=button('编辑','deckEdit',()=>{edit=!edit;drawCombos();});
  const toggleSize=button('','deckSize',()=>{
    expanded=!expanded;deck.classList.toggle('tall',expanded);toggleSize.setAttribute('aria-pressed',String(expanded));reflow();
  });
  toggleSize.innerHTML=icon('square');toggleSize.setAttribute('aria-label','切换键盘高度');
  const close=button('×','deckClose',()=>hideKeyboard());close.setAttribute('aria-label','收起键盘');
  const cancel=button('取消','deckCancel',()=>record(false)),save=button('保存组合','deckSave',saveCustom);
  const recordInfo=el('span','recordInfo');
  actions.append(plus,manage,toggleSize,close);
  bar.append(tabs,hint,actions);
  const recorder=el('div','deckRec');recorder.append(recordInfo,cancel,save);
  ime.append($('typeForm'),$('keys'));
  deck.append(bar,recorder,pc,fn,short,ime);writer.append(deck);
  for(const row of standard)pc.append(makeRow(row));
  for(const rows of extra){
    const block=el('div','numPart');
    for(const row of rows)block.append(makeRow(row));
    fn.append(block);
  }
  function makeRow(keys){
    const row=el('div','kbdRow');
    for(const spec of keys){
      const [code,width=1,label]=Array.isArray(spec)?spec:[spec];
      const isMod=mods.includes(code);
      const name=label||(code===8?'⌫':keyNames.get(code));
      const b=button('','keycap'+(isMod?' mod':code===13?' enter':code<48||code>=91&&code<=145?' func':''));
      b.dataset.vk=code;b.style.flexGrow=width;
      b.setAttribute('aria-label',keyNames.get(code));b.title=keyNames.get(code);
      const face=el('span','',name);b.append(face);
      if(upper.has(code))b.append(el('small','',upper.get(code)));
      if(name.length>=5)b.classList.add('longName');
      b.onpointerdown=e=>startKey(e,b,code);
      b.onpointerup=b.onpointercancel=b.onlostpointercapture=stopKey;
      b.onclick=e=>{if(!e.detail){if(capture)pick(code);else if(isMod)arm(code);else tapKeys([...activeKeys(),code],true);}};
      row.append(b);allKeys.push([b,code]);
    }
    return row;
  }
  function syncKeys(){
    const now=capture?picked:activeKeys();
    for(const [b,k] of allKeys){
      const selected=now.includes(k);
      b.classList.toggle('chosen',selected);
      if(mods.includes(k)||capture)b.setAttribute('aria-pressed',String(selected));
      else b.removeAttribute('aria-pressed');
    }
    deck.classList.toggle('shifted',!capture&&now.includes(16));
    if(capture){
      recordInfo.textContent=picked.length?keyText(picked):'依次点按组合键，最多 5 键';
      save.disabled=picked.length<2||picked.every(k=>mods.includes(k));
    }
    if(!infoTimer)hint.textContent=now.length?keyText(now)+' + …':'';
  }
  function feedback(text){
    clearTimeout(infoTimer);hint.textContent=text;
    infoTimer=setTimeout(()=>{infoTimer=0;syncKeys();},1450);
  }
  function arm(code){
    if(armed.has(code))armed.delete(code);else armed.add(code);
    syncKeys();
  }
  function keyDown(key){
    const n=counts.get(key)||0;counts.set(key,n+1);
    if(!n)send('kd',{key});
  }
  function keyUp(key){
    const n=counts.get(key)||0;
    if(n<=1){counts.delete(key);if(n)send('ku',{key});}
    else counts.set(key,n-1);
  }
  function takeModifiers(){
    const list=activeKeys();armed.clear();
    for(const m of heldMods.values())m.used=true;
    syncKeys();return list;
  }
  function chordDown(keys){for(const key of keys)keyDown(key);}
  function chordUp(keys){for(const key of keys.slice().reverse())keyUp(key);}
  function tapKeys(keys,consume=false){
    if(!usable())return;
    if(consume)takeModifiers();
    chordDown(keys);chordUp(keys);
    feedback(keyText(keys));
  }
  function startKey(e,b,code){
    if(e.pointerType==='mouse'&&e.button!==0)return;
    e.preventDefault();e.stopPropagation();
    if(capture){pick(code);return;}
    if(!usable())return;
    b.setPointerCapture(e.pointerId);
    if(mods.includes(code)){
      heldMods.set(e.pointerId,{code,used:false});
      clearTimeout(infoTimer);infoTimer=0;syncKeys();return;
    }
    const chord=[...takeModifiers(),code];
    const state={chord,b};downKeys.set(e.pointerId,state);
    b.classList.add('isDown');chordDown(chord);
    if(chord.length>1)feedback(keyText(chord));
    if((chord.length===1||chord.slice(0,-1).every(n=>n===16))&&
       (code===8||code===46||code===32||code>=33&&code<=40||code>=48&&code<=90||code>=96&&code<=111||upper.has(code))){
      const repeat=()=>{
        if(!downKeys.has(e.pointerId)||!usable())return;
        send('kd',{key:code});state.timer=setTimeout(repeat,68);
      };
      state.timer=setTimeout(repeat,430);
    }
  }
  function stopKey(e){
    const m=heldMods.get(e.pointerId);
    if(m){
      heldMods.delete(e.pointerId);
      if(e.type==='pointerup'&&!m.used)arm(m.code);
      else syncKeys();
    }
    const state=downKeys.get(e.pointerId);
    if(!state)return;
    downKeys.delete(e.pointerId);clearTimeout(state.timer);
    state.b.classList.remove('isDown');chordUp(state.chord);syncKeys();
  }
  function clearKeys(){
    clearTimeout(infoTimer);infoTimer=0;
    for(const k of downKeys.values()){clearTimeout(k.timer);k.b.classList.remove('isDown');}
    downKeys.clear();heldMods.clear();armed.clear();counts.clear();syncKeys();
  }
  function record(value){
    capture=value;picked=[];edit=false;
    switchTab(value?'pc':'short');
  }
  function pick(code){
    if(picked.includes(code))picked=picked.filter(n=>n!==code);
    else if(picked.length<5)picked.push(code);
    syncKeys();
  }
  function storeCombos(next){
    try{localStorage.setItem(savedKey,JSON.stringify(next));saved=next;return true;}
    catch{feedback('本机无法保存');return false;}
  }
  function saveCustom(){
    if(save.disabled)return;
    const combo=[...picked.filter(n=>mods.includes(n)),...picked.filter(n=>!mods.includes(n))];
    if(!saved.some(a=>a.join()===combo.join())&&!storeCombos([combo,...saved]))return;
    record(false);feedback('已保存');
  }
  function drawCombos(){
    short.replaceChildren();
    manage.hidden=!saved.length;manage.textContent=edit?'完成':'编辑';
    const grid=el('div','shortcutGrid');
    const group=(name,keys,custom,index)=>{
      const b=button('','oneCombo'+(custom?' savedCombo':''));
      b.dataset.chord=keys.join(',');
      b.append(el('b','',custom?(edit?'移除':'自定义'):name),el('span','',keyText(keys)));
      if(custom&&edit)b.classList.add('removeKey');
      b.onpointerdown=e=>e.stopPropagation();
      b.onclick=()=>{
        if(edit){
          if(custom&&storeCombos(saved.filter((_,i)=>i!==index))){if(!saved.length)edit=false;drawCombos();}
          return;
        }
        tapKeys(keys,true);
      };
      grid.append(b);
    };
    saved.forEach((keys,i)=>group('',keys,true,i));
    if(!edit)for(const [name,...keys] of shortcuts)group(name,keys,false,0);
    short.append(grid);
  }
  function switchTab(mode){
    if(!session?.control)return;
    if(capture&&!['pc','fn'].includes(mode))return;
    release();tab=mode;
    if(mode!=='ime')$('words').blur();
    if(mode!=='short')edit=false;
    for(const [id,page] of Object.entries(pages)){
      page.hidden=mode!==id;
      tabButtons[id].setAttribute('aria-pressed',String(mode===id));
      tabButtons[id].hidden=capture&&!['pc','fn'].includes(id);
    }
    recorder.hidden=!capture;deck.classList.toggle('recording',capture);
    plus.hidden=manage.hidden=mode!=='short';
    toggleSize.hidden=mode==='ime'||capture;
    hint.hidden=mode==='ime'||capture;
    deck.dataset.mode=mode;
    if(mode==='short')drawCombos();
    if(mode==='ime')$('words').focus({preventScroll:true});
    syncKeys();reflow();
  }
  function reveal(){
    if(!session?.control)return;
    if(!writer.hidden){hideKeyboard();return;}
    writer.hidden=false;
    $('typing').classList.add('active');$('railKeyboard').classList.add('active');
    $('railPanel').hidden=$('guide').hidden=true;
    capture=false;picked=[];
    switchTab(tab==='ime'?'pc':tab);
  }
  function dismiss(){
    capture=false;picked=[];edit=false;
    if(!writer.hidden)release();
    reflow();
  }
  $('typing').onclick=reveal;
  $('railKeyboard').onclick=reveal;
  deck.oncontextmenu=e=>e.preventDefault();
  deck.addEventListener('pointerdown',e=>{
    if(e.target.closest('button')&&e.target.closest('#imeKeys'))e.preventDefault();
  });

  // The arrow and mouse are drawn as one movable unit. The hot spot is (0,0)
  // and the panel starts a fixed distance below and to its right.
  const rig=el('div','');rig.id='mouseRig';
  const gapX=26,gapY=6;
  rig.style.setProperty('--mouse-x',gapX+'px');
  rig.style.setProperty('--mouse-y',gapY+'px');
  const mouse=el('div','mousePanel');mouse.id='simMouse';mouse.hidden=true;
  mouse.innerHTML=
    '<div class="mouseShell">'+
      '<button id="mousePalm" aria-label="移动指针" data-do="palm"><span class="palmDots"></span><span class="padTip">滑动移动 · 双指滚动</span></button>'+
      '<button id="mouseL" data-do="left" aria-label="鼠标左键">左</button>'+
      '<button id="mouseR" data-do="right" aria-label="鼠标右键">右</button>'+
      '<button id="mouseWheel" data-do="wheel" aria-label="上下滚轮，左右横向滚动"><i>▲</i><em></em><i>▼</i></button>'+
      '<button id="mouseMiddle" data-do="middle" aria-label="鼠标中键">中</button>'+
    '</div>';
  const wheelRose=el('div','wheelRose');wheelRose.hidden=true;
  wheelRose.innerHTML='<b data-dir="up">▲</b><b data-dir="left">◀</b><b data-dir="right">▶</b><b data-dir="down">▼</b><i></i>';
  const pointer=el('div','touchArrow');pointer.hidden=true;
  pointer.innerHTML='<svg viewBox="0 0 32 38"><path d="M2 2 27 21 16 22 23 34 17 37 10 24 2 32Z"/></svg>';
  const railMouse=button('','mouseToggle',toggleMouse);railMouse.id='railMouse';
  const barMouse=button('','mouseToggle',toggleMouse);barMouse.id='floatMouse';
  railMouse.innerHTML=barMouse.innerHTML=icon('mouse')+'鼠标';
  $('railKeyboard').after(railMouse);$('typing').after(barMouse);
  rig.append(pointer,mouse);stage.append(rig,wheelRose);
  const styleRow=el('label','railRow mouseStyle','鼠标样式');
  const styleSelect=el('select');styleSelect.id='mouseStyle';
  styleSelect.setAttribute('aria-label','鼠标样式');
  styleSelect.add(new Option('模拟鼠标','mouse'));styleSelect.add(new Option('触控板','pad'));
  styleRow.append(styleSelect);$('railApprove').before(styleRow);
  const guide=$('guide');
  const tips=el('p','', '箭头固定在鼠标面板左上方。滑动点阵区一起移动，点击位置以箭头尖端为准。按住鼠标按键滑动可拖拽。放大后单指滑动桌面可平移画面。再点「鼠标」关闭，在「更多」可换成触控板。');
  $('tips').textContent='轻点左键，未放大时长按右键、滑动拖拽。双指缩放，放大后用单指拖动画面，再点「平移」恢复适应。';
  $('got').before(tips);
  const mFingers=new Map(),padFingers=new Map();
  let mouseOn=false,
      mouseTimer=0,panGesture=null,scrollLoop=0,flashTimer=0,locateFrame=0;
  let tip=null,view=null;
  const usingPad=()=>mouse.classList.contains('touchpad');
  function resetOrigin(){
    tip=view=null;
    canvas.style.transform='';
    rig.style.transform='';
    pointer.style.transform='';
  }
  function focusTop(top,height){
    if(mouseOn&&!usingPad())return top;
    if(writer.hidden||!app.classList.contains('phoneFull')||panning||scale>1)return top;
    const available=writer.getBoundingClientRect().top-stage.getBoundingClientRect().top;
    if(available<25)return top;
    // Shift only the occluded part into view. The actual canvas rect is used for hit testing.
    const margin=Math.min(28,available*.23);
    return Math.min(top,Math.max(available-height,available-margin-lastPoint.y*height));
  }
  function positionMouse(anchor=false){
    if(!mouseOn||!session||!view)return;
    const {left,top,w,h,maxX,maxY}=view;
    pointer.hidden=!ready||!view.show;
    if(usingPad()){
      // A real touchpad is stationary. It intentionally has a separate pointer.
      const x=left+lastPoint.x*w,y=top+lastPoint.y*h;
      pointer.style.transform='translate3d('+x+'px,'+y+'px,0)';
      pointer.hidden=!ready||x<0||y<0||x>stage.clientWidth||y>stage.clientHeight;
      return;
    }
    if(anchor&&tip){
      // Panning is local. Recompute the point under the tip without sending any input.
      lastPoint={x:clamp((tip.x-left)/w,0,1),y:clamp((tip.y-top)/h,0,1)};
    }
    const targetX=left+lastPoint.x*w,targetY=top+lastPoint.y*h;
    const x=clamp(targetX,0,maxX),y=clamp(targetY,0,maxY);
    // At a boundary, give the panel room by sliding the image under the tip.
    // This also lets the user click the final row/column with the panel fully visible.
    const offsetX=x-targetX,offsetY=y-targetY;
    canvas.style.transform=(offsetX||offsetY)?'translate3d('+offsetX+'px,'+offsetY+'px,0)':'';
    rig.style.transform='translate3d('+x+'px,'+y+'px,0)';
    tip={x,y};
  }
  function place(){
    const enlarged=scale>1;
    for(const b of [$('pan'),$('railPan')]){
      b.classList.toggle('active',enlarged);
      b.setAttribute('aria-pressed',String(enlarged));
      b.title=enlarged?'恢复适应屏幕':'放大后单指平移';
    }
    if(!mouseOn||!session)return;
    const rect=stage.getBoundingClientRect();
    const bottom=writer.hidden?rect.bottom:Math.min(rect.bottom,writer.getBoundingClientRect().top);
    const width=rect.width,height=bottom-rect.top;
    const mw=mouse.offsetWidth,mh=mouse.offsetHeight;
    const w=parseFloat(canvas.style.width),h=parseFloat(canvas.style.height);
    if(!mw||!mh||!w||!h)return;
    const k=clamp(Math.min((height-38)/mh,(width-gapX-8)/mw),.5,1);
    const show=height>=90&&width>=145;
    mouse.style.visibility=show?'visible':'hidden';
    mouse.style.transform='scale('+k+')';
    const keep=view&&view.scale!==scale;
    view={w,h,scale,show,left:parseFloat(canvas.style.left)||0,top:parseFloat(canvas.style.top)||0,
      maxX:Math.max(0,width-(show?mw*k+gapX+6:1)),
      maxY:Math.max(0,height-(show?mh*k+gapY+6:1))};
    positionMouse(keep);
  }
  function panBy(x,y){
    if(!mouseOn||usingPad()||!tip||!view){dx+=x;dy+=y;layout();return;}
    // Pan from the actual displayed position, including any edge clearance. This
    // avoids snapping back when the next gesture starts at the bottom or right.
    const slide=(hot,p,length,size,delta)=>{
      const center=(size-length)/2,radius=Math.max(0,-center);
      const current=hot-p*length;
      const next=clamp(current+delta,Math.min(current,center-radius),Math.max(current,center+radius));
      return [next-center,clamp((hot-next)/length,0,1)];
    };
    const [newX,px]=slide(tip.x,lastPoint.x,view.w,stage.clientWidth,x);
    const [newY,py]=slide(tip.y,lastPoint.y,view.h,stage.clientHeight,y);
    dx=newX;dy=newY;lastPoint={x:px,y:py};
    layout();
  }
  function schedulePlace(){
    if(!mouseOn||locateFrame)return;
    locateFrame=requestAnimationFrame(()=>{locateFrame=0;place();});
  }
  new ResizeObserver(()=>{schedulePlace();reflow();}).observe(writer);
  new ResizeObserver(()=>{
    if(!short.hidden&&short.clientHeight){
      const cols=short.clientWidth>628?6:short.clientWidth>448?5:3;
      const rows=cols===6?4:cols===5?4:5;
      short.style.setProperty('--cols',cols);
      short.style.setProperty('--shortcut-h',Math.max(43,Math.floor((short.clientHeight-6*(rows-1)-2)/rows))+'px');
    }
  }).observe(short);
  window.addEventListener('resize',schedulePlace);
  function pointMove(x,y){
    if(!usable()||!mouseOn||!view||(!x&&!y))return;
    const {w,h,left,top}=view;
    const axis=(p,d,start,length,size)=>{
      if(!usingPad())return clamp(p+d/length,0,1);
      const lo=clamp(-start/length,0,1),hi=clamp((size-start)/length,lo,1);
      return clamp(clamp(p,lo,hi)+d/length,lo,hi);
    };
    lastPoint={x:axis(lastPoint.x,x,left,w,stage.clientWidth),
               y:axis(lastPoint.y,y,top,h,stage.clientHeight)};
    if(usingPad()&&scale===1&&!writer.hidden)layout();
    positionMouse();send('move',lastPoint);
  }
  function mark(state){
    pointer.classList.toggle('holding',state);clearTimeout(flashTimer);
    if(!state){
      pointer.classList.add('pulse');
      flashTimer=setTimeout(()=>pointer.classList.remove('pulse'),210);
    }
  }
  function beginButton(buttonId){
    const codes=takeModifiers();
    chordDown(codes);send('down',{...lastPoint,button:buttonId});mark(true);return codes;
  }
  function endButton(buttonId,codes){
    send('up',{...lastPoint,button:buttonId});chordUp(codes);mark(false);
  }
  function pointerClick(buttonId){
    if(!usable())return;
    endButton(buttonId,beginButton(buttonId));
  }
  let wheelShift=false;
  function scroll(delta){
    if(!usable())return;
    send('wheel',{...lastPoint,delta});
  }
  function stopWheel(){
    clearInterval(scrollLoop);scrollLoop=0;wheelRose.hidden=true;
    if(wheelShift){wheelShift=false;keyUp(16);}
    mouse.classList.remove('wheeling');
    for(const b of wheelRose.querySelectorAll('b'))b.classList.remove('hot');
  }
  function trackWheel(s,e){
    const x=e.clientX-s.ox,y=e.clientY-s.oy,dist=Math.hypot(x,y);
    if(dist>=9&&!s.moved){
      s.moved=true;
      const r=stage.getBoundingClientRect();
      wheelRose.hidden=false;mouse.classList.add('wheeling');
      wheelRose.style.left=clamp(s.ox-r.left,62,r.width-62)+'px';
      wheelRose.style.top=clamp(s.oy-r.top,62,r.height-62)+'px';
    }
    if(!s.moved)return;
    const direction=dist<9?'':Math.abs(x)>Math.abs(y)?(x<0?'left':'right'):(y<0?'up':'down');
    if(s.dir===direction)return;
    s.dir=direction;clearInterval(scrollLoop);scrollLoop=0;
    for(const b of wheelRose.querySelectorAll('b'))b.classList.toggle('hot',b.dataset.dir===direction);
    const horizontal=direction==='left'||direction==='right';
    if(wheelShift!==horizontal){
      if(horizontal)keyDown(16);else keyUp(16);
      wheelShift=horizontal;
    }
    if(!direction)return;
    const step=()=>scroll((direction==='up'||direction==='left')?120:-120);
    step();scrollLoop=setInterval(step,138);
  }
  function pointStart(e){
    const b=e.target.closest('[data-do]');
    const action=b?.dataset.do;
    if(!action)return;
    e.preventDefault();e.stopImmediatePropagation();
    if(!mouseOn||!usable())return;
    const target=b;
    if(mFingers.has(e.pointerId))return;
    target.setPointerCapture(e.pointerId);
    const s={x:e.clientX,y:e.clientY,ox:e.clientX,oy:e.clientY,action,b:target,moved:false};
    const id={left:0,right:2,middle:1}[action];
    if([...mFingers.values()].some(p=>p.action===action)&&action!=='palm')return;
    mFingers.set(e.pointerId,s);
    target.classList.add('lit');
    if(id!==undefined){
      s.button=id;s.codes=beginButton(id);return;
    }
    if(action==='wheel'){
      const rect=b.getBoundingClientRect();s.delta=e.clientY<rect.top+rect.height/2?120:-120;
      return;
    }
    padFingers.set(e.pointerId,s);
    clearTimeout(mouseTimer);
    if(padFingers.size>1){
      for(const p of padFingers.values())p.moved=true;
      const [a,b]=padFingers.values();
      panGesture={y:(a.y+b.y)/2};
    }else if(![...mFingers.values()].some(p=>p.button!==undefined)){
      mouseTimer=setTimeout(()=>{
        if(!s.moved&&padFingers.has(e.pointerId)&&padFingers.size===1){s.moved=true;pointerClick(2);}
      },550);
    }else s.moved=true;
  }
  function pointDrag(e){
    const s=mFingers.get(e.pointerId);if(!s)return;
    e.preventDefault();e.stopImmediatePropagation();
    if(s.action==='wheel'){trackWheel(s,e);return;}
    const x=e.clientX-s.x,y=e.clientY-s.y;
    if(!s.moved&&Math.hypot(e.clientX-s.ox,e.clientY-s.oy)<3)return;
    s.x=e.clientX;s.y=e.clientY;s.moved=true;
    clearTimeout(mouseTimer);
    if(padFingers.size>=2&&panGesture&&padFingers.has(e.pointerId)){
      const [a,b]=padFingers.values(),cy=(a.y+b.y)/2;
      if(Math.abs(cy-panGesture.y)>19){scroll(cy>panGesture.y?120:-120);panGesture.y=cy;}
      return;
    }
    pointMove(x,y);
  }
  function pointEnd(e){
    const s=mFingers.get(e.pointerId);if(!s)return;
    e.preventDefault();e.stopImmediatePropagation();
    // WebView may coalesce all intermediate moves of a quick swipe. Account for
    // the last travel before deciding if this was a click and before releasing.
    if(e.type==='pointerup'&&padFingers.size<2&&Math.hypot(e.clientX-s.x,e.clientY-s.y)>=3){
      if(s.action!=='wheel'||!s.moved)pointDrag(e);
    }
    mFingers.delete(e.pointerId);padFingers.delete(e.pointerId);clearTimeout(mouseTimer);
    if(padFingers.size<2)panGesture=null;
    s.b.classList.remove('lit');
    if(s.action==='wheel'){
      stopWheel();if(!s.moved&&e.type==='pointerup')scroll(s.delta);
    }else if(s.button!==undefined)endButton(s.button,s.codes);
    else if(e.type==='pointerup'&&!s.moved&&![...mFingers.values()].some(p=>p.button!==undefined))pointerClick(0);
  }
  mouse.oncontextmenu=e=>e.preventDefault();
  mouse.addEventListener('pointerdown',pointStart);
  mouse.addEventListener('pointermove',pointDrag,true);
  for(const event of ['pointerup','pointercancel','lostpointercapture'])mouse.addEventListener(event,pointEnd,true);
  // Take ownership of phone touches at the stage so a gesture can cross the
  // mouse panel or the edge of the canvas without changing its meaning.
  const surface=new Map();
  let pair=null,touchTimer;
  function clearSurface(){
    clearTimeout(touchTimer);surface.clear();pair=null;
  }
  function metrics(){
    const [a,b]=surface.values();
    return {x:(a.x+b.x)/2,y:(a.y+b.y)/2,d:Math.hypot(a.x-b.x,a.y-b.y)};
  }
  function newPair(){
    clearTimeout(touchTimer);
    for(const finger of surface.values()){
      if(finger.codes){endButton(0,finger.codes);finger.codes=null;}
      finger.canTap=false;
    }
    pair=surface.size===2?{...metrics(),base:scale,gesture:null}:null;
  }
  function screenStart(e){
    if(e.pointerType!=='touch'||(e.target!==canvas&&e.target!==stage)||!session)return;
    e.preventDefault();e.stopImmediatePropagation();
    if(!$('railPanel').hidden){$('railPanel').hidden=true;return;}
    if(!$('guide').hidden){$('guide').hidden=true;return;}
    if(!ready)return;
    stage.setPointerCapture(e.pointerId);
    const action=scale>1?'pan':mouseOn?'relative':'direct';
    const canTap=e.target===canvas&&usable()&&![...mFingers.values()].some(s=>s.button!==undefined);
    const f={action,canTap,x:e.clientX,y:e.clientY,t:e.timeStamp,moved:false,codes:null};
    surface.set(e.pointerId,f);
    if(surface.size>1){newPair();return;}
    // On an enlarged screen, even a very long hold may start a pan.
    // Never arm long-press or send a remote button-down until the gesture is known.
    if(action==='pan'||!canTap)return;
    if(action==='direct')pos(e);
    touchTimer=setTimeout(()=>{
      if(surface.size===1&&surface.get(e.pointerId)===f&&f.canTap&&!f.moved){
        f.canTap=false;f.action='ignore';pointerClick(2);
      }
    },540);
  }
  function screenDrag(e){
    const f=surface.get(e.pointerId);
    if(!f)return;
    e.preventDefault();e.stopImmediatePropagation();
    const x=e.clientX-f.x,y=e.clientY-f.y;
    if(surface.size>1){
      f.x=e.clientX;f.y=e.clientY;
      if(!pair||surface.size!==2)return;
      const now=metrics();
      if(!pair.gesture){
        if(Math.abs(now.d-pair.d)>7&&pair.d>10)pair.gesture='pinch';
        else if(Math.abs(now.y-pair.y)>18)pair.gesture='scroll';
      }
      if(pair.gesture==='pinch'){
        zoom(pair.base*now.d/pair.d/scale,pair.x,pair.y);
      }else if(pair.gesture==='scroll'&&Math.abs(now.y-pair.y)>18){
        scroll(now.y>pair.y?120:-120);pair.y=now.y;
      }
      return;
    }
    if(!f.moved&&Math.hypot(x,y)<5)return;
    clearTimeout(touchTimer);
    f.x=e.clientX;f.y=e.clientY;f.moved=true;
    if(f.action==='pan'){
      // Only the viewport changes. layout() clamps each axis at the image edges.
      panBy(x,y);
      return;
    }
    if(f.action==='relative'){pointMove(x,y);return;}
    if(f.action==='direct'&&f.canTap&&usable()){
      if(!f.codes)f.codes=beginButton(0);
      send('move',pos(e));
    }
  }
  function screenEnd(e){
    const f=surface.get(e.pointerId);
    if(!f)return;
    e.preventDefault();e.stopImmediatePropagation();
    if(e.type==='pointerup'&&surface.size===1&&f.action==='pan'&&Math.hypot(e.clientX-f.x,e.clientY-f.y)>=5)screenDrag(e);
    surface.delete(e.pointerId);clearTimeout(touchTimer);
    if(f.codes){
      if(e.type==='pointerup')pos(e);
      endButton(0,f.codes);
    }else if(e.type==='pointerup'&&f.canTap&&!f.moved&&usable()&&
        Math.hypot(e.clientX-f.x,e.clientY-f.y)<5&&e.timeStamp-f.t<500){
      if(!mouseOn)pos(e);
      if(!mouseOn||!pointer.hidden)pointerClick(0);
    }
    pair=null;
    if(surface.size>=2)newPair();
    else if(surface.size===1){
      const rest=surface.values().next().value;
      rest.action=scale>1?'pan':'ignore';
      rest.canTap=false;rest.moved=true;
    }
  }
  stage.addEventListener('pointerdown',screenStart,true);
  stage.addEventListener('pointermove',screenDrag,true);
  for(const event of ['pointerup','pointercancel','lostpointercapture'])stage.addEventListener(event,screenEnd,true);

  function reset(){
    clearKeys();clearTimeout(mouseTimer);clearTimeout(flashTimer);stopWheel();
    for(const s of mFingers.values())s.b.classList.remove('lit');
    mFingers.clear();padFingers.clear();panGesture=null;clearSurface();
    pointer.classList.remove('pulse','holding');
  }
  function closeMouse(){
    if(mouseOn)release();
    mouseOn=false;mouse.hidden=pointer.hidden=true;resetOrigin();
    railMouse.classList.remove('active');barMouse.classList.remove('active');
    railMouse.setAttribute('aria-pressed','false');barMouse.setAttribute('aria-pressed','false');
  }
  function toggleMouse(){
    if(!session?.control)return;
    if(mouseOn){closeMouse();return;}
    release();resetOrigin();mouseOn=true;mouse.hidden=false;
    $('railPanel').hidden=$('guide').hidden=true;
    if(panning)setPan(false);
    railMouse.classList.add('active');barMouse.classList.add('active');
    railMouse.setAttribute('aria-pressed','true');barMouse.setAttribute('aria-pressed','true');
    layout();send('move',lastPoint);
  }
  styleSelect.onchange=()=>{
    if(!session?.control)return;
    release();resetOrigin();
    mouse.classList.toggle('touchpad',styleSelect.value==='pad');
    rig.classList.toggle('separatePad',usingPad());
    $('railPanel').hidden=true;
    if(!mouseOn)toggleMouse();else layout();
  };
  $('rclick').onclick=$('railRight').onclick=()=>pointerClick(2);
  $('pan').onclick=()=>{
    if(scale>1){$('fit').click();return;}
    zoom(2);
  };
  $('railPan').onclick=()=>$('pan').click();
  const fitAction=$('fit').onclick;
  $('fit').onclick=()=>{setPan(!session?.control);fitAction();};
  function start(control){
    tab="pc";reset();resetOrigin();mouse.hidden=pointer.hidden=true;mouseOn=false;
    railMouse.hidden=barMouse.hidden=tips.hidden=styleRow.hidden=!control;
    $('typing').classList.remove('active');$('railKeyboard').classList.remove('active');
    if(!control)writer.hidden=true;
  }
  function end(){
    closeMouse();reset();writer.hidden=true;
    $('words').blur();$('words').value='';capture=false;picked=[];edit=false;
  }
  window.phoneTools={start,end,reset,dismiss,place,focusTop,closeMouse,
    suspend:()=>{if(session)release();},
    back:()=>{if(mouseOn){closeMouse();return true;}return false;}
  };
  start(!!session?.control);
})();
