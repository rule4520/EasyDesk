'use strict';
const EdWire=(()=>{
  let id=0;
  const requests=new Map(),utf8=new TextEncoder();
  function resolve(packet) {
    const task=requests.get(packet.id);
    if(!task)return;
    requests.delete(packet.id); clearTimeout(task.timer); task.done(packet.value);
  }
  if(window.chrome?.webview) window.chrome.webview.addEventListener('message',e=>resolve(e.data));
  window.nativeReply=resolve;
  function send(obj) {
    const packet=JSON.stringify(obj);
    if(window.EasyMobile)window.EasyMobile.send(packet);
    else window.chrome.webview.postMessage(packet);
  }
  function call(obj,ms=14000){
    return new Promise((done,reject)=>{
      const n=++id;
      requests.set(n,{done,timer:setTimeout(()=>{requests.delete(n);reject(Error('请求超时'));},ms)});
      send({...obj,id:n});
    });
  }
  const data=str=>Uint8Array.from(atob(str),c=>c.charCodeAt(0));
  const b64=a=>btoa(String.fromCharCode(...new Uint8Array(a))).replace(/\+/g,'-').replace(/\//g,'_').replace(/=+$/g,'');
  const hex=a=>Array.from(a,c=>c.toString(16).padStart(2,'0')).join('');
  const rnd=n=>hex(crypto.getRandomValues(new Uint8Array(n)));
  const peerId=async pin=>'ed2-'+hex(new Uint8Array(await crypto.subtle.digest('SHA-256',utf8.encode('EasyDesk-ID/'+pin)))).slice(0,40);
  function binding(conn,nonce,server){
    const pc=conn.peerConnection;
    const fp=sdp=>{
      const a=sdp.split(/\r?\n/).filter(l=>/^a=fingerprint:sha-256 /i.test(l))
        .map(l=>l.split(' ')[1].replace(/:/g,'').toLowerCase());
      if(!a.length||new Set(a).size!==1||!/^[0-9a-f]{64}$/.test(a[0]))throw Error('无法验证直连身份');
      return a[0];
    };
    let local=fp(pc.localDescription.sdp), remote=fp(pc.remoteDescription.sdp);
    return [nonce,server?local:remote,server?remote:local].join('/');
  }
  async function verify(conn,nonce,proof,pin){
    const spki=data(proof.key);
    if(b64(await crypto.subtle.digest('SHA-256',spki))!==pin)return false;
    const key=await crypto.subtle.importKey('spki',spki,{name:'RSASSA-PKCS1-v1_5',hash:'SHA-256'},false,['verify']);
    return crypto.subtle.verify('RSASSA-PKCS1-v1_5',key,data(proof.sig),utf8.encode('EasyDesk/2\n'+binding(conn,nonce,false)));
  }
  // Only the rendezvous data goes through PeerServer. The application never transmits the pin to PeerServer.
  function createPeer(name) {
    const config={host:'0.peerjs.com',port:443,path:'/',secure:true,debug:0};
    return name?new Peer(name,config):new Peer(config);
  }
  return {call,send,peerId,verify,binding,rnd,data,createPeer};
})();
