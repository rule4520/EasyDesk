'use strict';
const $ = id => document.getElementById(id);
const canvas = $('desk'), ctx = canvas.getContext('2d', {alpha:false}), stage = $('stage');
let session = null, sending = false, pending = [], version = 0;
let screenId = 0, seq = 0, scale = 1, dx = 0, dy = 0, panning = false, ready = false;
const sleep = t => new Promise(resolve => setTimeout(resolve,t));
const api = (path, payload, who = session, signal, keepalive=false) => window.EdClient?
  window.EdClient.post(path,payload,who?.token||'',signal):fetch('/api/'+path,{
  method:'POST',cache:'no-store',credentials:'omit',redirect:'error',signal,keepalive,
  headers:{'Content-Type':'application/json',...(who?{Authorization:'Bearer '+who.token}:{})},
  body:JSON.stringify(payload)
});
$('show').onclick = () => {
  const visible = $('password').type==='password';
  $('password').type = visible?'text':'password';
  $('show').classList.toggle('on',visible);
  $('show').setAttribute('aria-label',visible?'隐藏密码':'显示密码');
};
const onPhone=typeof window.EasyMobile?.fullscreen==='function';
const onWindows=!!window.chrome?.webview && !window.EasyMobile;
const nativeClient=onPhone||onWindows;
let account=null,environment=null,sharing=false,shareEpoch=0,selecting=false,lastRoster='',listTimer;
let activeGrant=null,remembered=false,boot=false,paused=false,starting=false,connecting=false;
let retryId=0,retryCount=0,recovering=false,publishRetry=0,refreshSequence=0;
let publicLogin=false,offer=null,publicEpoch=0,approvalTimer=0;
let signInEpoch=0,activeAbort=null;
const localEnvironment=onWindows?EdWire.call({op:'environment'}).then(x=>environment=x):Promise.resolve(null);
const native=(op,extra={},ms)=>EdWire.call({op,...extra},ms);

let registering=false;
function registrationMode(active){
  registering=active;
  $('confirmation').hidden=!active;
  $('confirmPassword').required=active;
  $('confirmPassword').disabled=!active;
  $('confirmPassword').value=$('password').value='';
  $('password').type='password';
  $('show').classList.remove('on');
  $('show').setAttribute('aria-label','显示密码');
  $('password').autocomplete=nativeClient?'off':active?'new-password':'current-password';
  $('password').placeholder=active?'请输入 10 至 128 个字符':'请输入密码';
  $('loginTitle').textContent=active?'注册账号':publicLogin?'网吧电脑':'账号登录';
  $('signIn').firstElementChild.textContent=active?'提交申请':'登录';
  $('register').textContent=active?'返回登录':'注册账号';
  $('notice').textContent='';
  $('notice').classList.remove('success');
  $('loginHint').textContent=active?'请先联系主机主人核实账号。批准后可登录，默认仅观看。':
    onWindows?'仅在自己的电脑上登录。会记住设备，并允许同一主人账号的设备控制本机。':
    onPhone?'这台手机将记住登录，可在设备列表退出。':'使用主机账号安全登录';
}
function loginMode(){
  publicLogin=onWindows&&!!environment?.publicOnly;
  $('restoring').hidden=true;
  registrationMode(false);
  $('login').hidden=$('loginHint').hidden=publicLogin;
  $('publicPanel').hidden=!publicLogin;
  $('username').value='';
}
function waiting(text){
  $('login').hidden=$('loginHint').hidden=$('publicPanel').hidden=true;
  $('restoring').hidden=false;$('restoreTitle').textContent='正在自动登录';
  $('restoreHint').textContent=text;$('waitWheel').hidden=false;$('retryLogin').hidden=true;
}
async function saveGrant(data){
  activeGrant=null;remembered=false;
  if(!nativeClient||data.temporary)return;
  if(!data.grant)return;
  const result=await native('acceptLogin',{body:JSON.stringify(data.grant)});
  if(!result.saved)throw Error('设备身份校验失败，请更新应用后再次登录。');
  remembered=true;activeGrant=result;paused=!!result.paused;boot=!!result.autostart;
}
async function signIn(savedId){
  if(connecting||account)return;
  $('notice').classList.remove('success');
  const automatic=!!savedId;
  const epoch=++signInEpoch;
  connecting=true;
  clearTimeout(retryId);
  const abort=activeAbort=new AbortController(),timeout=setTimeout(()=>abort.abort(),33000);
  $('signIn').disabled=true;$('notice').textContent='';$('signIn').firstElementChild.textContent='正在登录…';
  if(automatic)waiting('正在验证这台设备…');
  try{
    let r;
    if(automatic){
      r=await api('challenge',{id:savedId},null,abort.signal);
      if(r.ok){
        const {challenge}=await r.json();
        const proof=await native('deviceProof',{info:challenge});
        if(!proof.signature)throw Error('无法使用这台设备的登录密钥。可退出后重新登录。');
        if(epoch!==signInEpoch)return;
        r=await api('resume',proof,null,abort.signal);
      }
    }else{
      const payload={name:$('username').value.trim(),password:$('password').value};
      if(nativeClient){
        const device=await native('newDevice');
        if(!device?.key)throw Error('无法创建设备密钥，请检查系统安全存储。');
        payload.device=device;
      }
      r=await api('login',payload,null,abort.signal);
    }
    if(epoch!==signInEpoch)return;
    if(!r.ok){
      if(automatic&&[400,401,403].includes(r.status)){
        await clearRemembered();
        loginMode();$('notice').textContent='设备授权已失效，请重新登录。';
        $('publicStatus').textContent='旧的设备授权已失效。';return;
      }
      if(automatic)throw Error('账号主机暂不可用，正在等待恢复。');
      if(r.status===401)$('password').value='';
      $('notice').textContent=r.status===429?'请稍后再试。':r.status===401?'账号或密码不正确。':'主机暂不可用，请检查连接。';
      return;
    }
    const data=await r.json();
    if(epoch!==signInEpoch)return;
    $('password').value='';
    await saveGrant(data);
    if(epoch!==signInEpoch)return;
    retryCount=0;
    await afterLogin(data);
  }catch(err){
    if(epoch!==signInEpoch)return;
    if(automatic){
      const delay=Math.min(30000,2500*Math.pow(2,Math.min(4,retryCount++)));
      $('restoreTitle').textContent='等待账号主机上线';
      $('restoreHint').textContent='网络恢复后会自动重连。请让账号主机保持运行。';
      $('waitWheel').hidden=true;$('retryLogin').hidden=false;
      retryId=setTimeout(()=>trySaved(),delay);
    }else $('notice').textContent=window.EdClient?err.message:'连不上主机，请检查网络和主机状态。';
  }finally{
    clearTimeout(timeout);
    if(epoch===signInEpoch){
      connecting=false;activeAbort=null;
      $('signIn').disabled=false;
      $('signIn').firstElementChild.textContent='登录';
    }
  }
}
async function clearRemembered(){
  clearTimeout(retryId);retryCount=0;activeGrant=null;remembered=false;paused=false;boot=false;
  if(nativeClient)await native('forgetDevice').catch(()=>{});
}
async function trySaved(){
  if(!nativeClient||account||connecting||environment?.target||recovering)return;
  if(environment?.publicOnly){loginMode();return;}
  const epoch=signInEpoch;
  try{
    const known=await native('savedDevice',{},6500);
    if(epoch!==signInEpoch||account)return;
    if(known?.saved&&known.device){remembered=true;await signIn(known.device);}
    else {remembered=false;loginMode();}
  }catch{loginMode();}
}
function setBoot(value){
  boot=value;
  $('bootToggle').setAttribute('aria-pressed',String(value));
  $('bootToggle').textContent=value?'已开启 ✓':'开启';
}
$('bootToggle').onclick=async()=>{
  $('bootToggle').disabled=true;
  try{
    const result=await native('startup',{info:boot?'off':'on'});
    if(typeof result.autostart!=='boolean')throw Error();
    setBoot(result.autostart);
    $('listError').textContent='';
  }catch{$('listError').textContent='无法更新启动设置，请检查 Windows 启动文件夹。';}
  finally{$('bootToggle').disabled=false;}
};
async function submitSignup(){
  if(connecting||account||publicLogin||!registering)return;
  const name=$('username').value.trim(),password=$('password').value;
  if(!/^[\p{L}\p{Nd}_.-]{2,24}$/u.test(name)){
    $('notice').textContent='账号用 2 至 24 个汉字、字母、数字、点、横线或下划线。';return;
  }
  if(password.trim().length<10){$('notice').textContent='请设置至少 10 个字符的独立密码。';return;}
  if(password!==$('confirmPassword').value){$('notice').textContent='两次输入的密码不一致。';return;}
  const abort=new AbortController(),timeout=setTimeout(()=>abort.abort(),33000);
  connecting=true;
  $('signIn').disabled=$('register').disabled=true;
  $('signIn').firstElementChild.textContent='提交中…';
  $('notice').textContent='';
  try{
    const r=await api('signup',{name,password},null,abort.signal);
    if(r.status!==202){
      $('notice').textContent=r.status===429?'申请较多，请稍后再试或联系主机主人。':
        r.status===400?'请检查账号和密码格式。':'主机暂不可用，请检查连接。';
      return;
    }
    registrationMode(false);
    $('notice').classList.add('success');
    $('notice').textContent='申请已提交，请联系主人确认。新账号须经批准才能登录，已有账号不受影响。';
  }catch{
    $('notice').textContent='未能确认提交结果，请检查主机和网络后重试。';
  }finally{
    clearTimeout(timeout);connecting=false;
    $('signIn').disabled=$('register').disabled=false;
    $('signIn').firstElementChild.textContent=registering?'提交申请':'登录';
  }
}
$('credentials').oninput=()=>{
  if(!connecting){$('notice').textContent='';$('notice').classList.remove('success');}
};
$('register').onclick=()=>{
  if(!publicLogin&&!connecting&&!account)registrationMode(!registering);
};
$('login').onsubmit=e=>{e.preventDefault();if(!publicLogin)(registering?submitSignup():signIn());};
$('retryLogin').onclick=()=>trySaved();
$('forgetSaved').onclick=async()=>{
  signInEpoch++;activeAbort?.abort();connecting=false;window.EdClient?.closed();
  $('signIn').disabled=false;
  $('signIn').firstElementChild.textContent='登录';
  await clearRemembered();loginMode();
};
function networkLost(reason){
  if(!account||recovering)return;
  const shouldResume=remembered&&!account.temporary;
  finish(reason,false);
  if(shouldResume){waiting('网络已中断，正在重连…');retryId=setTimeout(trySaved,1200);}
}
window.edWake=()=>{
  if(account)refreshList();
  else if(!account&&remembered&&!connecting&&!$('restoring').hidden)trySaved();
};
window.addEventListener('online',window.edWake);
if(nativeClient){
  waiting('正在检查设备登录状态…');
  localEnvironment.then(config=>{if(!config?.target)trySaved();}).catch(()=>{$('restoreHint').textContent='无法确认使用环境，请重新打开程序。';});
}
function decodeReply(x){
  return new Response(x.data?EdWire.data(x.data):null,{status:x.status,headers:{'X-Frame':x.frame||'','Content-Type':x.frame?'image/jpeg':'application/json'}});
}
async function post(op,payload,who=session,signal){
  if(op==='login')return api(op,payload,null,signal);
  if(who?.local){
    const result=await EdWire.call({op:'view',info:op,body:JSON.stringify(payload)});
    return decodeReply(result);
  }
  if(who?.other)return api('remote',{id:who.other,kind:op,data:JSON.stringify(payload)},who,signal);
  return api(op,payload,who,signal);
}
function openDesk(data){
  $('library').hidden=$('welcome').hidden=true;
  session=data;
  window.phoneTools?.start(data.control);
  $('machine').textContent=data.machine;
  $('role').textContent=data.control?'可控制':'仅观看';
  $('role').title=data.name;
  $('controls').hidden=$('railKeyboard').hidden=$('railRight').hidden=!data.control;
  $('changePc').hidden=$('railChange').hidden=!account?.devices;
  $('session').hidden=false;
  $('writer').hidden=$('guide').hidden=$('railPanel').hidden=true;
  $('session').style.height='';
  $('status').textContent='连接中';$('metric').textContent='';
  $('quality').value=onPhone||matchMedia('(max-width:650px)').matches?'0':'1';
  screenId=0;updateDisplays(data.displays);
  setPan(!data.control);resetFrame();canvas.focus({preventScroll:true});
  if(onPhone)setPhoneFull(true);
  stream(data);
}
async function afterLogin(data){
  await localEnvironment;
  account=data;
  $('welcome').hidden=true;
  const manage=!!(onWindows&&data.owner&&activeGrant?.owner&&data.devices);
  $('allowPanel').hidden=$('bootPanel').hidden=!manage;
  $('openAllPC').hidden=$('tilePC').hidden=!(manage||data.temporary);
  $('publicBanner').hidden=!data.temporary;
  $('logoff').textContent=data.temporary?'结束本次授权':'退出登录';
  $('logoff').classList.toggle('publicStop',!!data.temporary);
  $('mobileApprovals').hidden=$('railApprove').hidden=!(onPhone&&data.owner&&remembered);
  $('localName').textContent=environment?.name?environment.name+' · 本机':'本机';
  if(data.devices){
    renderMachines(data.devices);
    clearInterval(listTimer);
    listTimer=setInterval(()=>{if(account===data&&(!session||sharing||session.other))refreshList();},6300);
  }
  if(data.devices&&(onWindows||data.devices.length>1)){showList();}
  else openDesk({...data});
  if(manage){
    setBoot(boot);
    if(paused)displayShare();
    else await publish(false);
  }else if(onWindows&&data.owner&&!data.grant)$('listError').textContent='请更新为同一套程序后再使用自动登录和多窗口。';
}
async function openWindow(pc){
  if(!onWindows||!account||pc.self||(!account.temporary&&(!account.owner||!activeGrant?.owner)))return;
  const result=await native('openViewer',{body:JSON.stringify(pc)});
  if(!result.opened)throw Error('窗口打开失败。');
}
$('openAllPC').onclick=async()=>{
  if(!account?.devices)return;
  $('openAllPC').disabled=true;
  try{
    for(const pc of account.devices.filter(d=>!d.self))await openWindow(pc);
    await native('tile');
  }catch(err){$('listError').textContent=err.message;}
  finally{$('openAllPC').disabled=false;}
};
$('tilePC').onclick=()=>native('tile');
if(onWindows)window.chrome.webview.addEventListener('message',async event=>{
  const msg=event.data;
  if(!msg||!account)return;
  if(msg.type==='heartbeat'){
    if(account.devices&&!recovering)refreshList();
    return;
  }
  if(!account.owner&&!account.temporary)return;
  if(msg.type==='windowState'){
    const open=new Set(msg.ids||[]);
    $('tilePC').disabled=!open.size;
    document.querySelectorAll('[data-target]').forEach(b=>b.textContent=open.has(b.dataset.target)?'查看窗口':'进入桌面');
    return;
  }
  if(msg.type!=='windowRequest')return;
  const a=account;let reply={status:410};
  try{
    if(!a.devices?.some(pc=>pc.id===msg.target&&!pc.self))throw Error();
    if(msg.target==='main'){
      const op=msg.kind==='leave'?'input':msg.kind;
      reply=await EdClient.relay(op,msg.kind==='leave'?[{kind:'release'}]:JSON.parse(msg.data),a.token);
    }else reply=await EdClient.relay('remote',{id:msg.target,kind:msg.kind,data:msg.data},a.token);
  }catch{}
  EdWire.send({op:'viewerReply',info:msg.key,body:JSON.stringify(reply)});
});
function renderMachines(devices){
  if(!account||!Array.isArray(devices))return;
  account.devices=devices;
  const stamp=JSON.stringify(devices);
  if(stamp===lastRoster)return;
  lastRoster=stamp;
  if(onWindows&&account?.temporary)EdWire.send({op:'viewerSet',body:JSON.stringify(devices.map(d=>d.id))});
  const items=$('machineList');items.replaceChildren();
  $('listNote').textContent='在线 '+devices.filter(x=>!x.self).length+' 台 · 选择要连接的电脑';
  for(const pc of devices){
    const row=document.createElement('div');
    row.className='computerRow';
    row.innerHTML='<div class="pcBadge"><svg><use href="#monitor"/></svg></div><div class="pcName"><b></b><small></small></div>';
    row.querySelector('b').textContent=pc.name;
    row.querySelector('small').textContent=account.temporary?('本次已授权 · '+(account.control?'可控制':'仅观看')):pc.self?'本机 · 已允许控制':pc.main?'在线 · 账号主机':'在线 · Windows · '+pc.id.slice(0,6);
    if(!pc.self){
      const button=document.createElement('button');
      button.textContent='进入桌面';button.dataset.target=pc.id;button.onclick=()=>chooseMachine(pc,button);
      row.append(button);
    }
    items.append(row);
  }
}
async function refreshList(){
  const a=account, revision=++refreshSequence;
  if(!a?.devices)return;
  try{
    const r=await api('devices',{},a);
    if(a!==account||revision!==refreshSequence)return;
    if(r.status===401||r.status===403)return networkLost(a.temporary?'本次授权已结束。':'正在恢复登录。');
    if(!r.ok)throw Error();
    const items=await r.json();
    if(a!==account||revision!==refreshSequence)return;
    if(a.temporary&&!items.length)return finish('本次授权已结束。');
    renderMachines(items);
    if(sharing&&!items.some(x=>x.self))restoreSharing();
  }catch{if(a===account&&revision===refreshSequence){if(remembered||a.temporary)networkLost('连接已中断。');else $('listError').textContent='暂时无法刷新列表，请检查网络。';}}
}
async function chooseMachine(pc,button){
  if(selecting||!account||pc.self)return;
  const a=account;selecting=true;button.disabled=true;button.textContent='连接中…';
  $('listError').textContent='';
  try{
    if(onWindows&&(a.temporary||(a.owner&&activeGrant?.owner))){await openWindow(pc);return;}
    const selected={...a,machine:pc.name,other:pc.main?null:pc.id};
    const result=await post('displays',{},selected);
    if(a!==account)return;
    if(result.status===401)return networkLost('账号登录已失效。');
    if(!result.ok)throw Error('这台电脑已离线或未允许访问，请刷新列表。');
    selected.displays=await result.json();
    if(a===account)openDesk(selected);
  }catch(err){$('listError').textContent=err.message;}
  finally{selecting=false;button.disabled=false;if(button.textContent==='连接中…')button.textContent='进入桌面';}
}
function detach(){
  window.phoneTools?.end();
  const old=session;
  if(old?.other)post('leave',{},old).catch(()=>{});
  else if(old?.control&&!old.local)post('input',[{kind:'release'}],old).catch(()=>{});
  if(onPhone)setPhoneFull(false);
  session=null;pending=[];contacts.clear();clearTimeout(hold);pressed=false;
  $('session').hidden=true;$('words').value='';$('typing').classList.remove('active');
  canvas.width=canvas.height=1;
  if(document.fullscreenElement)document.exitFullscreen().catch(()=>{});
}
function showList(note=''){
  if(!account?.devices)return;
  detach();$('welcome').hidden=true;$('library').hidden=false;
  $('listError').textContent=note;
  refreshList();
}
function finish(reason='',notify=true){
  const a=account,local=session?.local;
  if(!a&&!local)return;
  clearInterval(listTimer);clearTimeout(publishRetry);
  closeApprovals();
  if(onWindows&&!local&&!a?.temporary)stopShare(false,'end');
  if(a?.temporary){
    $('session').classList.remove('cafe');$('machineList').replaceChildren();
    EdWire.send({op:'cafeState',info:'off'});
  }
  detach();account=null;lastRoster='';activeGrant=null;refreshSequence++;
  if(local){EdWire.send({op:'closeViewer'});return;}
  if(notify)api('logout',{},a,undefined,true).catch(()=>{});
  else window.EdClient?.closed();
  $('password').type='password';$('password').value='';$('username').value='';
  $('show').classList.remove('on');$('show').setAttribute('aria-label','显示密码');
  $('library').hidden=true;$('welcome').hidden=false;$('temporaryTime').hidden=true;
  loginMode();$('notice').textContent=reason;
  if(onWindows)$('publicStatus').textContent=reason;
}
function disconnect(){
  if(account?.devices&&nativeClient&&!account.temporary)showList();
  else finish('已结束本次访问。');
}
$('exit').onclick=disconnect;
$('changePc').onclick=$('railChange').onclick=()=>showList();
$('railDisconnect').onclick=disconnect;
$('logoff').onclick=async()=>{
  if(!account)return;
  const a=account;
  if(a.temporary){finish('你已结束本次授权。');return;}
  const forget=remembered;
  recovering=true;
  clearInterval(listTimer);
  $('logoff').disabled=true;
  if(sharing)stopShare(false,'end');
  const remote=api(forget?'forget':'logout',{},a,undefined,true).catch(()=>{});
  await Promise.all([clearRemembered(),Promise.race([remote,sleep(1700)])]);
  finish('',false);recovering=false;$('logoff').disabled=false;
};
$('refreshList').onclick=()=>{$('listError').textContent='';refreshList();};
window.leavingApp=async()=>{
  recovering=true;clearInterval(listTimer);clearTimeout(retryId);
  try{
    const active=account;
    if(active)await api('logout',{},active,undefined,true);
    else if(offer)await api('temporaryPoll',{id:offer.id,secret:offer.secret,cancel:true},null);
  }catch{}
  finally{window.leftApp=true;}
};
window.addEventListener('pagehide',()=>{if(!recovering)finish();});
async function answerJob(job,a,epoch){
  let reply;
  try{reply=await native('serve',{body:JSON.stringify(job)},8000);}
  catch{reply={status:503};}
  if(account!==a||epoch!==shareEpoch)return;
  await api('report',{number:job.number,reply},a).catch(()=>{});
}
async function serve(a,epoch){
  let errors=0;
  while(sharing&&account===a&&shareEpoch===epoch){
    try{
      if(!(await native('monitor')).enabled)throw Error();
      const r=await api('work',{},a);
      if(!sharing||a!==account||epoch!==shareEpoch)return;
      if(r.status===410){restoreSharing();return;}
      if(r.status===401){networkLost('正在重新验证登录…');return;}
      if(!r.ok)throw Error();
      errors=0;
      if(r.status!==204)answerJob(await r.json(),a,epoch);
    }catch{
      if(epoch!==shareEpoch||!sharing)return;
      if(++errors>=3){networkLost('网络已中断。');return;}
      await sleep(450);
    }
  }
}
function displayShare(){
  $('allowPanel').classList.toggle('active',sharing);
  $('allowPC').classList.toggle('sharing',sharing);
  $('allowPC').textContent=sharing?'暂停远程':paused?'恢复远程':'重新连接';
  $('shareHint').textContent=sharing?'本机已上线，同一主人账号可以查看并操作本机。':
    paused?'远程控制已暂停，重新启动后仍保持暂停。':'正在等待主机，网络恢复后将自动上线。';
  $('allowPC').disabled=starting;
}
function stopShare(tell=true,mode='waiting'){
  sharing=false;shareEpoch++;clearTimeout(publishRetry);
  if(mode==='pause')paused=true;
  displayShare();
  if(onWindows)EdWire.send({op:'unpublish',info:mode});
  if(tell&&account)api('share',{name:null},account).finally(refreshList).catch(()=>{});
}
function restoreSharing(){
  if(!account||paused||starting||!activeGrant?.owner)return;
  stopShare(false);
  publishRetry=setTimeout(()=>publish(false),1800);
}
async function publish(manual){
  if(!account?.owner||!onWindows||!activeGrant?.owner||starting||sharing||(!manual&&paused))return;
  const a=account;
  starting=true;clearTimeout(publishRetry);
  $('allowPC').disabled=true;$('listError').textContent='';
  try{
    const grant=await native('publish',{info:manual?'resume':'auto'});
    if(a!==account)return;
    if(!grant.enabled)throw Error();
    paused=false;
    const res=await api('share',{name:grant.name},a);
    if(a!==account)return;
    if(res.status===401){networkLost('会话已结束。');return;}
    if(!res.ok)throw Error();
    sharing=true;
    serve(a,++shareEpoch);refreshList();
  }catch{
    if(a===account){
      stopShare(false);
      if(!paused)publishRetry=setTimeout(()=>publish(false),3800);
      $('listError').textContent='未能上线，请检查主机和网络。';
    }
  }finally{starting=false;displayShare();}
}
$('allowPC').onclick=()=>{if(sharing)stopShare(true,'pause');else publish(true);};
if(onWindows)localEnvironment.then(async config=>{
  if(!config?.target)return;
  $('welcome').hidden=true;
  const info={local:true,name:config.temporaryViewer?'网吧临时访问':'主人',control:config.viewerControl!==false,machine:config.target.name};
  if(config.temporaryViewer){
    $('temporaryTime').textContent='网吧授权';$('temporaryTime').hidden=false;
    $('session').classList.add('cafe');
  }
  const r=await post('displays',{},info);
  if(!r.ok)throw Error();
  info.displays=await r.json();openDesk(info);
}).catch(()=>{document.body.textContent='远程电脑已离线，请关闭窗口并重新选择。';});
function updateDisplays(displays){
  $('display').replaceChildren(...displays.map(d=>new Option('屏幕 '+(d.id+1),d.id)));
  $('display').hidden=displays.length<2;
  if(!displays.some(d=>d.id===screenId)) {screenId=0;resetFrame();}
  $('display').value=String(screenId);
}
function message(value){ $('message').textContent=value; $('message').hidden=!value; }
function resetFrame(){
  release(); version++;seq=0;ready=false;scale=1;dx=dy=0;lastPoint={x:.5,y:.5};
  canvas.width=canvas.height=1;
  $('fit').textContent='适应';message('正在接收桌面…');
}
async function paint(blob){
  let picture;
  if(typeof createImageBitmap==='function'){
    try{ picture=await createImageBitmap(blob); }catch{}
  }
  if(!picture){
    const url=URL.createObjectURL(blob);
    try{ picture=new Image(); picture.src=url; await picture.decode(); }
    finally{URL.revokeObjectURL(url);}
  }
  return picture;
}
async function stream(who){
  let bytes=0,last=performance.now(),lastDisplay=last,errors=0;
  while(session===who){
    if(document.hidden){ await sleep(250); continue; }
    const rev=version;
    const abort=new AbortController(), timer=setTimeout(()=>abort.abort(),12000);
    try {
      const r=await post('frame',{screen:screenId,quality:+$('quality').value,since:seq},who,abort.signal);
      if(who!==session) return;
      if(r.status===410&&who.other){if(who.temporary)finish('本次临时访问已结束。');else showList('远程电脑已停止共享。');return;}
      if(who.local&&[401,403,410].includes(r.status)){finish();return;}
      if(r.status===401){networkLost('连接已结束。');return;}
      if(rev!==version) continue;
      if(r.status===423){
        if(ready&&window.phoneTools)release();
        ready=false;seq=0;ctx.clearRect(0,0,canvas.width,canvas.height);
        message('暂时无法显示桌面。请检查电脑是否锁屏，或正在等待管理员确认。');
        $('status').textContent='等待桌面';
        if(performance.now()-lastDisplay>3000){
          const list=await post('displays',{},who,abort.signal);
          if(list.ok && session===who)updateDisplays(await list.json());
          lastDisplay=performance.now();
        }
        await sleep(1500); continue;
      }
      if(!r.ok) throw new Error('unavailable');
      if(r.status!==204){
        const [id,w,h,x,y]=r.headers.get('X-Frame').split(',').map(Number);
        const blob=await r.blob(), picture=await paint(blob);
        try{
          if(who!==session || rev!==version)continue;
          if(canvas.width!==w || canvas.height!==h){canvas.width=w;canvas.height=h;layout();}
          ctx.drawImage(picture,x,y);seq=id;bytes+=blob.size;
          if(!ready){ready=true;window.phoneTools?.place();}
        }finally{picture.close?.();}
      }
      errors=0; if(ready)message('');
      $('status').textContent=(who.local||who.other)?'已连接':(window.EdClient?.mode() || '已连接');
      const now=performance.now();
      if(now-last>=1500){
        $('metric').textContent=canvas.width+' × '+canvas.height+'　'+Math.round(bytes/(now-last)*1000/1024)+' KB/s';
        bytes=0;last=now;
      }
      if(now-lastDisplay>15000){
        const list=await post('displays',{},who,abort.signal);
        if(list.ok && session===who)updateDisplays(await list.json());
        lastDisplay=now;
      }
    }catch{
      if(session!==who)return;
      if(ready&&window.phoneTools)release();
      ready=false;seq=0;errors++; $('status').textContent='正在重连';
      message('网络连接中断，正在重试…');
      if(errors>=12){finish('未能恢复连接，请检查主机和网络。');return;}
      await sleep(Math.min(4000,400*errors));
    }finally{clearTimeout(timer);}
  }
}
$('quality').onchange=()=>{resetFrame();canvas.focus();};
$('display').onchange=()=>{release();screenId=+$('display').value;resetFrame();canvas.focus();};
function layout(){
  if(!session)return;
  const w=stage.clientWidth,h=stage.clientHeight;
  const ratio=Math.min(w/canvas.width,h/canvas.height)*scale;
  const a=canvas.width*ratio,b=canvas.height*ratio;
  const mx=Math.max(0,(a-w)/2),my=Math.max(0,(b-h)/2);
  dx=Math.max(-mx,Math.min(mx,dx));dy=Math.max(-my,Math.min(my,dy));
  const top=(h-b)/2+dy;
  const visibleTop=window.phoneTools?.focusTop(top,b)??top;
  Object.assign(canvas.style,{width:a+'px',height:b+'px',left:((w-a)/2+dx)+'px',top:visibleTop+'px'});
  $('fit').textContent=scale===1?'适应':Math.round(scale*100)+'%';
  window.phoneTools?.place();
}
function zoom(factor,x,y){
  const bounds=stage.getBoundingClientRect();
  const newScale=Math.min(6,Math.max(1,scale*factor)),k=newScale/scale;
  dx=dx*k+(1-k)*((x??(bounds.left+bounds.width/2))-bounds.left-bounds.width/2);
  dy=dy*k+(1-k)*((y??(bounds.top+bounds.height/2))-bounds.top-bounds.height/2);
  scale=newScale; layout();
}
$('more').onclick=()=>zoom(1.4);$('less').onclick=()=>zoom(1/1.4);
$('fit').onclick=()=>{scale=1;dx=dy=0;layout();};
function setPan(value){panning=value;$('pan').classList.toggle('active',value);canvas.style.cursor=value?'grab':'crosshair';}
$('pan').onclick=()=>{if(scale===1&&!panning)zoom(2);setPan(!panning);};
function hideKeyboard(){
  window.phoneTools?.dismiss();
  $('words').blur();$('writer').hidden=true;$('typing').classList.remove('active');
  $('railKeyboard').classList.remove('active');
}
function reflow(){
  requestAnimationFrame(()=>{resize();layout();});
}
window.reflowDesk=reflow;
function setPhoneFull(on){
  if(!onPhone)return;
  window.phoneTools?.reset();
  clearTimeout(hold);contacts.clear();pressed=drag=multi=false;
  if(session?.control&&ready)send('release');
  $('session').classList.toggle('phoneFull',on);
  $('session').classList.remove('railOff');
  $('guide').hidden=$('railPanel').hidden=true;
  hideKeyboard();
  $('railKeyboard').hidden=$('railRight').hidden=!session?.control;
  $('railPan').classList.toggle('active',panning);
  scale=1;dx=dy=0;
  window.EasyMobile.fullscreen(on);
  reflow();setTimeout(reflow,420);
}
window.phoneBack=()=>{
  if(!$('railPanel').hidden)$('railPanel').hidden=true;
  else if(!$('writer').hidden)hideKeyboard();
  else if(window.phoneTools?.back())return true;
  else setPhoneFull(false);
  return true;
};
$('railExit').onclick=()=>setPhoneFull(false);
$('railHide').onclick=()=>{
  hideKeyboard();window.phoneTools?.closeMouse();$('railPanel').hidden=true;$('session').classList.add('railOff');reflow();
};
$('railShow').onclick=()=>{$('session').classList.remove('railOff');reflow();};
$('railPan').onclick=()=>{$('pan').click();$('railPan').classList.toggle('active',panning);};
$('railRight').onclick=()=>clickAt(lastPoint,2);
$('railKeyboard').onclick=()=>{
  $('railPanel').hidden=true;$('typing').click();$('railKeyboard').classList.toggle('active',!$('writer').hidden);
};
$('railMore').onclick=()=>{
  hideKeyboard();
  $('railName').textContent=$('machine').textContent;
  $('railPanel').hidden=!$('railPanel').hidden;
  for(const [from,to] of [['display','railDisplay'],['quality','railQuality']]){
    $(to).replaceChildren(...Array.from($(from).options,o=>new Option(o.text,o.value)));
    $(to).value=$(from).value;$(to).hidden=$(from).hidden;
    $(to).onchange=()=>{$(from).value=$(to).value;$(from).onchange();$('railPanel').hidden=true;};
  }
};
$('closeMore').onclick=()=>$('railPanel').hidden=true;
$('railPlus').onclick=()=>zoom(1.4);
$('railLess').onclick=()=>zoom(1/1.4);
$('railFit').onclick=()=>{$('fit').click();$('railPanel').hidden=true;};
$('fullscreen').onclick=async()=>{
  if(onPhone){setPhoneFull(true);return;}
  try {
    if(document.fullscreenElement)await document.exitFullscreen();
    else if($('session').requestFullscreen)await $('session').requestFullscreen();
    else throw new Error();
  } catch { message('此浏览器不支持全屏，可尝试横放手机。');setTimeout(()=>message(''),2500); }
};
new ResizeObserver(layout).observe(stage);
function resize(){if(session&&window.visualViewport)$('session').style.height=window.visualViewport.height+'px';}
window.addEventListener('resize',reflow);
window.visualViewport?.addEventListener('resize',resize);
$('help').onclick=()=>{$('guide').hidden=!$('guide').hidden;};
$('got').onclick=()=>{$('guide').hidden=true;};
function send(kind,extra={}){
  if(!session?.control || (!ready&&kind!=='release'))return;
  if(kind==='move' && pending.at(-1)?.kind==='move')pending.pop();
  if(pending.length>320){pending=[{kind:'release'}];return;}
  pending.push({kind,screen:screenId,...extra});
  if(!sending)queueMicrotask(flush);
}
async function flush(){
  if(sending||!pending.length||!session)return;
  sending=true;
  const who=session, abort=new AbortController(), timer=setTimeout(()=>abort.abort(),5000);
  try{
    const r=await post('input',pending.splice(0,64),who,abort.signal);
    if(who===session && [401,403].includes(r.status))networkLost('操作权限已失效。');
  }catch{if(who===session){window.phoneTools?.reset();pending=[{kind:'release'}];}await sleep(350);}
  finally{clearTimeout(timer);sending=false;if(pending.length)flush();}
}
let lastPoint={x:.5,y:.5},contacts=new Map(),hold,pressed=false,drag=false,longTap=false,multi=false;
let startX,startY,originalDx,originalDy,pinch,scrollY;
function pos(e){
  const r=canvas.getBoundingClientRect(),clamp=f=>Math.max(0,Math.min(1,f));
  return lastPoint={x:clamp((e.clientX-r.left)/r.width),y:clamp((e.clientY-r.top)/r.height)};
}
function release(){
  window.phoneTools?.reset();
  clearTimeout(hold);pressed=drag=multi=false;contacts.clear();
  if(session?.control)send('release');
}
function clickAt(p,button=0){send('down',{...p,button});send('up',{...p,button});}
$('rclick').onclick=()=>clickAt(lastPoint,2);
canvas.oncontextmenu=e=>e.preventDefault();
canvas.ondragstart=e=>e.preventDefault();
canvas.onpointerdown=e=>{
  if(!$('railPanel').hidden){$('railPanel').hidden=true;e.preventDefault();return;}
  e.preventDefault();canvas.focus({preventScroll:true});canvas.setPointerCapture(e.pointerId);
  contacts.set(e.pointerId,e);clearTimeout(hold);
  if(contacts.size>1){
    multi=true;
    if(pressed){send('release');pressed=false;}
    const [a,b]=contacts.values();pinch=Math.hypot(a.clientX-b.clientX,a.clientY-b.clientY);
    scrollY=(a.clientY+b.clientY)/2;return;
  }
  startX=e.clientX;startY=e.clientY;originalDx=dx;originalDy=dy;
  drag=false;longTap=false;multi=false;
  if(panning)return;
  const p=pos(e);
  if(e.pointerType==='mouse'){send('down',{...p,button:e.button});pressed=true;}
  else hold=setTimeout(()=>{if(session&&!drag&&!multi){longTap=true;clickAt(p,2);}},540);
};
canvas.onpointermove=e=>{
  if(!contacts.has(e.pointerId)){
    if(!panning&&e.pointerType==='mouse')send('move',pos(e));return;
  }
  contacts.set(e.pointerId,e);
  if(multi){
    if(contacts.size!==2)return;
    const [a,b]=contacts.values(),dist=Math.hypot(a.clientX-b.clientX,a.clientY-b.clientY);
    const y=(a.clientY+b.clientY)/2;
    if(Math.abs(dist-pinch)>7 && pinch>10){zoom(dist/pinch,(a.clientX+b.clientX)/2,y);pinch=dist;scrollY=y;}
    else if(Math.abs(y-scrollY)>22){send('wheel',{...lastPoint,delta:y>scrollY?120:-120});scrollY=y;}
    return;
  }
  const x=e.clientX-startX,y=e.clientY-startY;
  if(panning){dx=originalDx+x;dy=originalDy+y;layout();return;}
  if(longTap)return;
  if(!pressed && Math.hypot(x,y)<7)return;
  clearTimeout(hold);
  if(!pressed){send('down',{...lastPoint,button:0});pressed=true;}
  drag=true;send('move',pos(e));
};
canvas.onpointerup=e=>{
  clearTimeout(hold);
  if(!contacts.delete(e.pointerId))return;
  if(!multi&&!panning&&!longTap){
    const p=pos(e);
    if(pressed)send('up',{...p,button:e.pointerType==='mouse'?e.button:0});else clickAt(p);
  }
  if(!contacts.size)multi=pressed=drag=false;
};
canvas.onpointercancel=release;
canvas.onlostpointercapture=e=>{if(contacts.has(e.pointerId))release();};
canvas.addEventListener('wheel',e=>{
  e.preventDefault();
  if(e.ctrlKey||panning){zoom(e.deltaY<0?1.15:1/1.15,e.clientX,e.clientY);return;}
  send('wheel',{...pos(e),delta:Math.sign(-e.deltaY)*120});
},{passive:false});
window.addEventListener('blur',release);
document.addEventListener('visibilitychange',()=>{if(document.hidden)release();else if(session)seq=0;});
$('typing').onclick=()=>{
  release();
  $('writer').hidden=!$('writer').hidden;$('typing').classList.toggle('active',!$('writer').hidden);
  if(!$('writer').hidden)$('words').focus();else canvas.focus();
};
$('typeForm').onsubmit=e=>{
  e.preventDefault(); if(!ready)return;
  const text=$('words').value;
  if(text){send('text',{text});$('words').value='';}
  else{send('kd',{key:13});send('ku',{key:13});}
  $('words').focus();
};
for(const b of document.querySelectorAll('[data-keys]')){
  b.onpointerdown=e=>e.preventDefault();
  b.onclick=()=>{
    const keys=b.dataset.keys.split(',').map(Number);
    for(const key of keys)send('kd',{key});
    for(const key of keys.reverse())send('ku',{key});
  };
}
for(const name of ['keydown','keyup']){
  window.addEventListener(name,e=>{
    if(!session?.control||!ready||e.target.matches('input,select')||e.isComposing||e.keyCode===229)return;
    if(e.target.matches('button')&&['Enter',' '].includes(e.key))return;
    if(e.keyCode<8||e.keyCode>254)return;
    e.preventDefault();send(name==='keydown'?'kd':'ku',{key:e.keyCode});
  });
}

// Public terminals receive an in-memory session scoped to the approved computers.
function displayPublic(reset=true){
  $('publicIntro').hidden=!reset;
  $('publicOffer').hidden=reset;
  $('beginPublic').hidden=!reset;
  $('cancelPublic').hidden=reset;
  $('beginPublic').disabled=false;
}
function cancelPublic(){
  publicEpoch++;
  const old=offer;offer=null;
  if(old)api('temporaryPoll',{id:old.id,secret:old.secret,cancel:true},null).catch(()=>{});
  window.EdClient?.closed();
  displayPublic();$('publicStatus').textContent='';
}
$('cancelPublic').onclick=()=>cancelPublic();
$('beginPublic').onclick=async()=>{
  if(!publicLogin||offer||account)return;
  const epoch=++publicEpoch;
  $('beginPublic').disabled=true;$('publicStatus').textContent='正在联系账号主机…';
  const abort=new AbortController(),timeout=setTimeout(()=>abort.abort(),32000);
  try{
    const label=(environment?.name||'Windows').replace(/[^\p{L}\p{N}_.-]/gu,'-').slice(0,48);
    const r=await api('temporaryStart',{label},null,abort.signal);
    if(epoch!==publicEpoch)return;
    if(!r.ok)throw Error(r.status===429?'请求较多，请稍后再试。':'请先在家里的账号主机更新并运行新版轻连。');
    offer=await r.json();clearTimeout(timeout);
    if(epoch!==publicEpoch)return;
    displayPublic(false);
    $('matchWords').textContent=offer.words;
    $('publicOffer').querySelector('small').textContent=label+' · 请在手机上核对下列文字';
    const expiry=Date.now()+120000;
    while(epoch===publicEpoch&&Date.now()<expiry){
      $('publicStatus').textContent='等待手机确认 · 剩余 '+Math.ceil((expiry-Date.now())/1000)+' 秒';
      await sleep(1600);
      if(epoch!==publicEpoch||!offer)return;
      const result=await api('temporaryPoll',{id:offer.id,secret:offer.secret},null);
      if(epoch!==publicEpoch)return;
      if(result.status===202)continue;
      if(result.status!==200)throw Error('请求已取消或已过期。');
      const data=await result.json();
      offer=null;displayPublic();$('publicStatus').textContent='';
      $('matchWords').textContent='';
      if(epoch!==publicEpoch)return;
      if(!Array.isArray(data.devices)||!data.devices.length){
        await api('logout',{},data).catch(()=>{});throw Error('没有可用的授权电脑，请刷新后重试。');
      }
      await native('cafeState',{info:data.control?'control':'view'});
      await afterLogin(data);
      if(account===data&&data.devices.length===1)await openWindow(data.devices[0]);
      return;
    }
    throw Error('请求已过期，请重新发起。');
  }catch(e){
    if(epoch===publicEpoch){cancelPublic();$('publicStatus').textContent=e.message||'临时连接失败。';}
  }finally{clearTimeout(timeout);}
};

let lastApprovals='',approvalRead=false,approving=false;
const chosenMachines=new Map(),chosenPermissions=new Map();
function closeApprovals(){
  clearInterval(approvalTimer);$('approvalPanel').hidden=true;lastApprovals='';$('pendingList').replaceChildren();
  chosenMachines.clear();chosenPermissions.clear();
}
function targetName(pc){
  return pc.name+' · '+(pc.main?'账号主机':pc.id.slice(0,6));
}
function revokeButton(info,pc){
  const b=document.createElement('button');
  b.className='deny';b.textContent=pc?'撤销':info.state==='waiting'?'拒绝':'结束全部授权';
  b.onclick=async()=>{
    if(!account?.owner||approving)return;
    b.disabled=true;approving=true;
    try{
      const body={id:info.id};
      if(pc)body.target=pc.id;
      const res=await api('reject',body,account);
      if(!res.ok)throw Error();
      lastApprovals='';
    }catch{$('approvalHint').textContent='操作未确认，请刷新重试。';}
    finally{approving=false;b.disabled=false;readApprovals();}
  };
  return b;
}
function buildRequest(info,targets,a){
  const item=document.createElement('article');
  const title=document.createElement('b'),words=document.createElement('strong'),status=document.createElement('p');
  title.textContent=info.label+' · '+({waiting:'等待确认',approved:'已批准',active:'访问中'}[info.state]);
  words.textContent=info.words;status.id='time-'+info.id;
  item.append(title,words,status);
  const group=document.createElement('div');group.className='requestBtns';
  group.append(revokeButton(info,null));
  if(info.state!=='waiting'){
    for(const machine of info.targets){
      const line=document.createElement('div');line.className='permitLine';
      const text=document.createElement('span');text.textContent=targetName(machine);
      line.append(text,revokeButton(info,machine));item.append(line);
    }
    item.append(group);
    return item;
  }
  const earlier=chosenMachines.get(info.id);
  const checked=new Set(targets.filter(pc=>earlier?earlier.has(pc.id):pc.main).map(pc=>pc.id));
  chosenMachines.set(info.id,checked);
  const heading=document.createElement('div'),counter=document.createElement('b'),all=document.createElement('button');
  heading.className='pickHeading';heading.append(counter,all);item.append(heading);
  const grid=document.createElement('div');grid.className='pickGrid';
  const boxes=[],access=document.createElement('select'),accept=document.createElement('button');
  function update(){
    counter.textContent='已选 '+checked.size+' / '+targets.length+' 台电脑';
    all.textContent=checked.size===targets.length?'取消全选':'全选';
    accept.disabled=checked.size===0;
    accept.textContent=checked.size?'授权 '+checked.size+' 台':'请先选择';
    for(const box of boxes)box.checked=checked.has(box.value);
  }
  all.onclick=()=>{
    if(checked.size===targets.length)checked.clear();
    else for(const pc of targets)checked.add(pc.id);
    update();
  };
  for(const machine of targets){
    const row=document.createElement('label'),box=document.createElement('input'),txt=document.createElement('span');
    box.type='checkbox';box.value=machine.id;
    box.onchange=()=>{if(box.checked)checked.add(box.value);else checked.delete(box.value);update();};
    txt.textContent=targetName(machine);row.append(box,txt);grid.append(row);boxes.push(box);
  }
  access.setAttribute('aria-label','统一权限');
  access.add(new Option('仅观看屏幕','view'));access.add(new Option('允许操作鼠标和键盘','control'));
  access.value=chosenPermissions.get(info.id)||'view';
  access.onchange=()=>chosenPermissions.set(info.id,access.value);
  accept.onclick=async()=>{
    if(approving||account!==a||!checked.size)return;
    approving=true;accept.disabled=true;
    try{
      const selection=targets.filter(pc=>checked.has(pc.id));
      const choice={id:info.id,targets:selection.map(pc=>pc.id).sort(),control:access.value==='control'};
      const machine=selection.map(targetName).join('\n');
      const consent=await native('confirmTemporary',{body:JSON.stringify({...choice,words:info.words,label:info.label,machine})},120000);
      if(consent.cancel||account!==a)return;
      if(!consent.signature)throw Error();
      const ack=await api('approve',{...choice,signature:consent.signature},a);
      if(!ack.ok)throw Error();
      lastApprovals='';
    }catch{$('approvalHint').textContent='请求已过期或电脑已离线，请重新核对。';}
    finally{approving=false;update();readApprovals();}
  };
  const note=document.createElement('p');note.textContent='授权后不限时，收起到托盘仍保持授权。';
  update();group.append(accept);item.append(grid,access,note,group);
  return item;
}
async function readApprovals(){
  if($('approvalPanel').hidden||!account?.owner||approvalRead||approving)return;
  const a=account;approvalRead=true;
  try{
    const [res,devices]=await Promise.all([api('approvals',{},a),api('devices',{},a)]);
    if(!res.ok||!devices.ok)throw Error();
    const rows=await res.json(),targets=(await devices.json()).filter(x=>!x.self);
    if($('approvalPanel').hidden||account!==a||approving)return;
    const tag=JSON.stringify([targets,rows.map(r=>[r.id,r.state,r.targets,r.control])]);
    $('approvalHint').textContent=rows.length?'可随时撤销单台电脑，或结束这次网吧登录的全部授权。':'目前没有请求。请在网吧电脑点击「请求手机授权」。';
    if(lastApprovals!==tag){
      lastApprovals=tag;
      $('pendingList').replaceChildren(...rows.map(info=>buildRequest(info,targets,a)));
    }
    for(const row of rows){
      const status=$('time-'+row.id);
      if(status)status.textContent=row.state==='waiting'?'请在 '+row.seconds+' 秒内确认请求':
        (row.control?'可控制':'仅观看')+' · '+row.targets.length+' 台 · '+(row.state==='active'?'不限时':'等待网吧电脑接入');
    }
  }catch{$('approvalHint').textContent='无法读取请求，请确认账号主机使用同一套程序并保持联网。';}
  finally{approvalRead=false;}
}
function openApprovals(){
  if(!onPhone||!account?.owner||!remembered)return;
  showList();$('approvalPanel').hidden=false;
  $('approvalHint').textContent='正在读取临时请求…';
  clearInterval(approvalTimer);readApprovals();approvalTimer=setInterval(readApprovals,3000);
}
$('mobileApprovals').onclick=$('railApprove').onclick=openApprovals;
$('refreshApprovals').onclick=()=>{lastApprovals='';readApprovals();};
$('closeApproval').onclick=closeApprovals;
