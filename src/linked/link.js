'use strict';
window.EdClient=(()=>{
  const W=EdWire, get=id=>document.getElementById(id);
  let transport=null,number=0;
  get('password').autocomplete='off';
  get('username').autocomplete='off';
  try{localStorage.removeItem('computers-v2');}catch{}
  function direct(target){
    return {mode:'本地连接',close(){},request:packet=>W.call({...packet,url:target.url,pin:target.pin})};
  }
  function realtime(target,signal){
    return new Promise(async(resolve,reject)=>{
      let peer,conn,closed=false;
      const waiting=new Map();
      function close(err){
        if(closed)return;
        closed=true;clearTimeout(timer);
        peer?.destroy();
        for(const {fail,timeout} of waiting.values()){clearTimeout(timeout);fail(Error('异地连接中断'));}
        waiting.clear();reject(err||Error('无法建立异地连接。请检查主机的异地状态和网络。'));
      }
      const timer=setTimeout(()=>close(),22000);
      signal?.addEventListener('abort',()=>close(),{once:true});
      const request=packet=>new Promise((done,fail)=>{
        if(!conn?.open||closed){fail(Error('主机已断开'));return;}
        const id=++number;
        const timeout=setTimeout(()=>{waiting.delete(id);fail(Error('异地请求超时'));},12000);
        waiting.set(id,{done,fail,timeout});conn.send({...packet,id});
      });
      try{
        const id=await W.peerId(target.pin);
        peer=W.createPeer();
        peer.on('error',e=>close(Error(e.type==='peer-unavailable'?'电脑未上线，请先在电脑登录轻连并保持运行。':'暂时无法连接异地服务，请检查网络。')));
        peer.on('open',()=>{
          if(conn||closed)return;
          conn=peer.connect(id,{reliable:true,serialization:'binary'});
          conn.on('error',()=>close());conn.on('close',()=>close());
          conn.on('data',m=>{
            if(!m||!Number.isSafeInteger(m.id))return;
            const task=waiting.get(m.id);
            if(!task)return;
            clearTimeout(task.timeout);waiting.delete(m.id);task.done(m.value);
          });
          conn.on('open',async()=>{
            try{
              const nonce=W.rnd(32),proof=await request({op:'hello',nonce});
              if(!await W.verify(conn,nonce,proof,target.pin))throw Error();
              clearTimeout(timer);
              resolve({mode:'异地连接',request,close:()=>close()});
            }catch{close(Error('电脑身份校验未通过，已阻止发送账号。'));}
          });
        });
      }catch{close();}
    });
  }
  async function choose(signal){
    get(!get('publicPanel').hidden?'publicStatus':get('restoring').hidden?'notice':'restoreHint').textContent='正在查找电脑…';
    const {pin}=await W.call({op:'identity'},3000);
    if(!/^[A-Za-z0-9_-]{43}$/.test(pin))throw Error('未找到主机信息，请安装完整版本。');
    try {
      const {url}=await W.call({op:'discover'},2000);
      if(url&&/^https:\/\/[0-9.]+:\d{4,5}$/.test(url)){
        const local=direct({url,pin});
        if((await local.request({op:'ping',token:'',body:'{}'})).status===204)return local;
      }
    }catch{}
    if(signal.aborted)throw Error('连接超时');
    get(!get('publicPanel').hidden?'publicStatus':get('restoring').hidden?'notice':'restoreHint').textContent='正在连接电脑…';
    return realtime({pin},signal);
  }
  async function relay(op,body,token){
    if(!transport)throw Error('连接已关闭');
    return transport.request({op,body:JSON.stringify(body),token});
  }
  async function post(op,body,token,signal){
    if(op==='signup'||op==='login'||op==='challenge'||op==='temporaryStart'){
      closed();
      transport=await choose(signal);get('notice').textContent='';
    }
    const active=transport;
    if(!active)throw Error('连接已关闭');
    try{
      const answer=await active.request({op,body:JSON.stringify(body),token});
      if(signal?.aborted)throw Error('连接超时');
      if(!answer||answer.status===599)throw Error('连接暂时不可用，请检查网络。');
      if(['login','challenge','resume'].includes(op)&&answer.status!==200&&transport===active)closed();
      const content=answer.data?W.data(answer.data):null;
      return new Response(content,{status:answer.status,headers:{'X-Frame':answer.frame||'','Content-Type':answer.frame?'image/jpeg':'application/json'}});
    }finally{if((op==='signup'||op==='logout'||op==='forget')&&active===transport)closed();}
  }
  function closed(){transport?.close();transport=null;}
  window.appBack=()=>{
    if(!get('welcome').hidden && !get('confirmation').hidden){get('register').click();return true;}
    if(!get('approvalPanel').hidden){get('closeApproval').click();return true;}
    if(!get('library').hidden)return false;
    if(get('session').hidden)return false;
    if(!get('writer').hidden)get('typing').click();else if(!window.phoneTools?.back())get('exit').click();
    return true;
  };
  return {post,closed,relay,mode:()=>transport?.mode};
})();
