import {draw, hotels, colors} from './world.js';
const $=id=>document.getElementById(id);
let session, state, pending=false, timer;
const fmt=n=>n.toLocaleString('de-DE')+' €';
function el(tag,txt,parent=$('match'),cls=''){
    const e=document.createElement(tag);
    e.textContent=txt;
    e.className=cls;
    parent.append(e);
    return e;
}
function button(txt,action,primary=false){
    el('button',txt,$('match'),primary?'gold':'').onclick=()=>play(action);
}
function display(s){
    $('home').hidden=true;
    const panel=$('match');
    panel.hidden=false;
    panel.replaceChildren();
    if(s.phase==='lobby'){
        el('small','RAUMCODE');
        el('h2',s.code).id='room';
        el('p','Teile diesen Code mit deinen Freunden.');
    } else el('small','RUNDE '+s.round+' / 16   ·   ⚄ '+(s.die||'–'));
    s.players.forEach((p,i)=>{
        const row=el('div','',panel,'row'+(i===s.active?' active':''));
        el('i','',row,'dot').style.background=colors[i];
        el('span',p.name+(i===s.me?' (du)':p.bot?' · Bot':''),row);
        el('b',fmt(s.phase==='end'?p.score:p.cash),row);
    });
    if(s.phase==='lobby'){
        if(!s.me)button('Starten · freie Plätze mit Bots','start',true);
        else el('p','Warte auf den Start …');
    }else if(s.phase==='end'){
        const top=Math.max(...s.players.map(p=>p.score));
        el('h2','Sieg für '+s.players.filter(p=>p.score===top).map(p=>p.name).join(' & '));
        el('p','Gesamtwert '+fmt(top));
    }else if(s.me===s.active){
        if(s.phase==='roll')button('Würfeln','roll',true);
        else{
            el('h2',hotels[s.plot]);
            button((s.stars[s.plot]?'Ausbauen':'Kaufen')+' · '+fmt(s.cost),'offer',true);
            button('Passen','pass');
        }
    }else{
        el('p',s.players[s.active].name+' ist am Zug …');
        if(s.takeover)button('Offline-Platz durch Bot ersetzen','takeover');
    }
    const list=el('ol','');
    s.log.forEach(msg=>el('li',msg,list));
    button(s.phase==='end'?'Neue Partie':'Zurück zum Menü','menu');
}
async function play(action){
    if(pending)return;
    if(action==='menu'){
        if(state?.phase!=='end'&&!confirm('Partie verlassen? Dein Platz kann durch einen Bot ersetzt werden.'))return;
        sessionStorage.removeItem('grand');location.reload();return;
    }
    pending=true;
    clearTimeout(timer);
    try{
        session??=(await (await fetch('/grandresorts/api/session',{cache:'no-store'})).json()).token;
        const body={action,name:$('nickname').value,code:state?.code||$('code').value.trim().toUpperCase(),ticket:state?.ticket,revision:state?.revision??0};
        const res=await fetch('/grandresorts/api/play',{method:'POST',headers:{'Content-Type':'application/json',RequestVerificationToken:session},body:JSON.stringify(body)});
        const s=await res.json();
        if(!res.ok){
            if(res.status===404&&state){sessionStorage.removeItem('grand');state=null;$('match').hidden=true;$('home').hidden=false;draw(null);}
            session=null;
            throw new Error(s.error||'Spiel nicht verfügbar.');
        }
        $('error').textContent='';
        if(state?.revision!==s.revision||state?.takeover!==s.takeover){display(s);draw(s);}
        state=s;
        sessionStorage.setItem('grand',JSON.stringify({code:s.code,ticket:s.ticket}));
    }catch(e){$('error').textContent=e.message;}
    finally{
        pending=false;
        if(state&&state.phase!=='end')timer=setTimeout(()=>play('sync'),state.players?.[state.active]?.bot?930:1900);
    }
}
for(const id of ['create','solo','join'])$(id).onclick=()=>play(id);
$('help').onclick=()=>$('rules').showModal();
draw(null);
state=JSON.parse(sessionStorage.getItem('grand')||'null');
if(state)play('sync');
