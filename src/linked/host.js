'use strict';
(()=>{
  const W=EdWire;
  let registration,peer,retry,attempts=0;
  const state=info=>W.send({op:'state',info});
  function open(conn){
    let handshake=false,proved=false,invalid=false,pending=0;
    const channel=W.rnd(8);
    const timeout=setTimeout(()=>{if(!proved)conn.close();},16000);
    function finish(){
      if(invalid)return;
      invalid=true;clearTimeout(timeout);
      W.send({op:'gone',channel});
    }
    conn.on('close',finish);
    conn.on('error',finish);
    conn.on('data',async q=>{
      if(invalid||!q||typeof q!=='object'||!Number.isSafeInteger(q.id)||pending>=6)return;
      pending++;
      try{
        if(!handshake){
          handshake=true;
          if(q.op!=='hello'||!/^[0-9a-f]{64}$/.test(q.nonce)){conn.close();return;}
          const answer=await W.call({op:'prove',info:W.binding(conn,q.nonce,true)});
          if(!answer?.sig){conn.close();return;}
          proved=true;clearTimeout(timeout);
          conn.send({id:q.id,value:answer});return;
        }
        if(!proved||!['login','signup','challenge','resume','forget','temporaryStart','temporaryPoll','approvals','approve','reject','frame','displays','input','logout','devices','share','work','report','remote'].includes(q.op)||
           typeof q.body!=='string'||q.body.length>(q.op==="report"?14680064:32768)||typeof q.token!=='string'||q.token.length>64)return;
        const result=await W.call({op:q.op,body:q.body,token:q.token,channel});
        if(conn.open)conn.send({id:q.id,value:result});
      }catch{conn.close();finish();}
      finally{pending--;}
    });
  }
  async function start(){
    try{
      if(!registration)registration=await W.peerId((await W.call({op:'register'})).pin);
      state('wait');
      const current=peer=W.createPeer(registration);
      current.on('open',()=>{attempts=0;state('ready');});
      current.on('connection',open);
      current.on('disconnected',()=>schedule(current));
      current.on('error',err=>{
        if(['network','server-error','socket-error','socket-closed','unavailable-id','invalid-id'].includes(err.type))
          schedule(current,err.type==='unavailable-id'?'busy':'down');
      });
    }catch{schedule(peer);}
  }
  function schedule(p,reason='down'){
    if(peer!==p||retry)return;
    state(reason);
    retry=setTimeout(()=>{
      retry=0;
      if(p&&!p.destroyed&&p.disconnected){
        try{p.reconnect();return;}catch{}
      }
      p?.destroy();start();
    },Math.min(30000,2500*++attempts));
  }
  start();
})();
