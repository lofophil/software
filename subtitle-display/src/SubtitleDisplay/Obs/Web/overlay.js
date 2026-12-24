(()=>{
'use strict';
const deadlines=new Map();
const stage=document.getElementById('stage'), titles=document.documentElement.dataset;
const page=Array.from(crypto.getRandomValues(new Uint8Array(8)),b=>b.toString(16).padStart(2,'0')).join('');
let socket, probe, retry, expiry, active=null, epoch='',seq=0,offset=0,last=0,delay=80,dead=false,ready=false,handshake=0;
const now=()=>performance.now(), px=x=>Math.round(x)+'px';
function clear(){clearTimeout(expiry);stage.replaceChildren();}
function prune(){
 clearTimeout(expiry);
 let next=Infinity;
 for(const b of [...stage.children]){
   if(b.until<=now())b.remove();else next=Math.min(next,b.until);
 }
 if(Number.isFinite(next))expiry=setTimeout(prune,Math.max(1,next-now()));
}
function send(x){if(socket?.readyState===1)socket.send(JSON.stringify(x));}
function hello(){
 handshake=now();
 send({type:'hello',v:1,page,c0:handshake,w:Math.max(1,innerWidth),h:Math.max(1,innerHeight)});
}
function paint(frame,welcome){
 if(frame.epoch!==epoch||frame.seq<seq||(!welcome&&frame.seq===seq))return;
 seq=frame.seq;
 const s=frame.style,H=innerHeight/100,W=innerWidth/100;
 Object.assign(stage.style,{width:px(W*s.width),left:px(W*Math.min(100-s.width,Math.max(0,s.centerX-s.width/2))),
   bottom:px(s.bottom*H),gap:px(s.gap*H),fontFamily:'"'+s.font+'","Microsoft YaHei UI","Microsoft YaHei","Segoe UI",sans-serif',fontWeight:s.bold?'700':'400'});
 const kept=new Set();
 for(const block of frame.blocks){
   const role=block.role;
   let b=stage.querySelector('[data-role="'+role+'"]')||document.createElement('div');
   const prior=deadlines.get(role);
   const until=block.hideAt+offset;
   b.until=prior?.deadline===block.hideAt?Math.min(prior.until,until):until;
   deadlines.set(role,{deadline:block.hideAt,until:b.until});
   if(b.until<=now())continue;
   b.dataset.role=role;b.className='block';b.lang=block.lang;kept.add(b);stage.append(b);
   const size=s[role+'Size']*H,edge=Math.max(1,size*.05),color=s.edgeColor;
   const shadow=['none',edge+'px '+edge+'px '+color+'cc,'+edge*1.6+'px '+edge*1.6+'px '+color+'73',
     edge*.7+'px '+edge*.7+'px '+color,-edge*.7+'px '+(-edge*.7)+'px '+color,'none'][s.edge];
   const visible=new Set();
   for(const row of block.lines){
     if(!row.text)continue;
     const line=[...b.children].find(x=>x.dataset.id===row.id)||document.createElement('div');
     line.dataset.id=row.id;line.className='line';line.dir=row.rtl?'rtl':'ltr';visible.add(line);
     const span=line.firstChild||document.createElement('span');
     if(span.textContent!==row.text)span.textContent=row.text;
     Object.assign(span.style,{opacity:s.textOpacity,textShadow:shadow,webkitTextStroke:s.edge===4?(edge*1.6)+'px '+color:'0px transparent'});
     Object.assign(line.style,{fontSize:size+'px',color:s[role+'Color'],backgroundColor:s.bgColor+Math.round(255*s.bgOpacity).toString(16).padStart(2,'0'),padding:px(size*.04)+' '+px(size*.3),transform:'none'});
     line.append(span);b.append(line);
     if(line.offsetWidth>stage.clientWidth)line.style.transform='scaleX('+(stage.clientWidth/line.offsetWidth)+')';
   }
   for(const old of [...b.children])if(!visible.has(old))old.remove();
 }
 for(const b of [...stage.children])if(!kept.has(b))b.remove();
 if(stage.offsetHeight>innerHeight)for(const b of stage.children)while(b.children.length>1)b.firstChild.remove();
 stage.style.bottom=px(Math.max(0,Math.min(s.bottom*H,innerHeight-stage.offsetHeight)));
 prune();
 // Confirmed at the second opportunity: by then the picture of the first one has been drawn. A frame that was replaced
 // before any paint is not confirmed. The program finds its words in the frame that was painted, or lists them as not shown.
 const id=seq,ws=socket;
 requestAnimationFrame(()=>{
   if(ws!==socket||seq!==id)return;
   prune();
   const lines=[...stage.querySelectorAll('.line')].map(l=>l.dataset.id);
   requestAnimationFrame(()=>{if(ws===socket)send({type:'painted',epoch,seq:id,lines});});
 });
}
function lost(ws,code){
 if(ws!==socket)return;
 socket=null;ready=false;document.title=titles.lost;
 try{ws.close();}catch{}
 if(code===4001){clear();dead=true;return;}
 if(code===4002)clear();
 again(code);
}
function again(code){
 clearTimeout(retry);
 retry=setTimeout(connect,code===4002||code===4004?5000:Math.min(1000,delay+Math.random()*40));
 delay=Math.min(960,delay*2);
}
// Chromium holds back a WebSocket after several failed ones, by more than the five seconds allowed for coming back.
// So an ordinary request asks first whether the service is there. Any answer will do.
function connect(){
 if(dead||socket)return;
 clearTimeout(retry);document.title=titles.lost;probe?.abort();
 const mine=probe=new AbortController(),limit=setTimeout(()=>mine.abort(),3000);
 fetch(location.pathname,{cache:'no-store',signal:mine.signal}).then(()=>true,()=>false).then(up=>{
   clearTimeout(limit);
   if(probe!==mine)return;
   probe=null;if(up)open();else again(0);
 });
}
function open(){
 if(dead||socket)return;
 last=now();
 const ws=socket=new WebSocket('ws://'+location.host+location.pathname.replace(/overlay$/,'live'));
 ws.onopen=()=>{if(ws===socket){last=now();hello();}};
 ws.onclose=e=>lost(ws,e.code);
 ws.onmessage=e=>{
   if(ws!==socket)return;
   try{
     const m=JSON.parse(e.data);last=now();
     if(m.type==='welcome'){
       if(m.v!==1){lost(ws,4002);return;}
       if(m.c0!==handshake)return;
       if(m.epoch!==epoch){clear();deadlines.clear();epoch=m.epoch;seq=0;}
       offset=m.c0-m.s1;ready=true;delay=80;document.title=titles.on;paint(m.frame,true);
     }else if(ready&&m.type==='pong')offset=m.c0-m.s1;
     else if(ready&&m.type==='frame')paint(m,false);
   }catch{clear();lost(ws,4002);}
 };
}
setInterval(()=>{if(socket&&now()-last>(socket.readyState===0?10000:3000))lost(socket,0);},150);
setInterval(()=>{if(ready)send({type:'ping',c0:now(),active});},1000);
addEventListener('obsSourceActiveChanged',e=>{active=typeof e.detail?.active==='boolean'?e.detail.active:null;});
addEventListener('resize',()=>{prune();if(ready)hello();});
addEventListener('online',()=>{if(socket&&now()-last>1000)lost(socket,0);connect();});
document.addEventListener('visibilitychange',()=>{prune();if(!document.hidden){if(ready)hello();else connect();}});
open();
})();
