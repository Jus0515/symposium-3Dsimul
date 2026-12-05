import {clamp,mix,add,sub,mul,unit,cross,axes,local,buildMachine} from "./machine.js";
import {newMotion,speedLimit,requestJump,advance,assemble} from "./motion.js";
import {createField} from "./field.js";
import {mechAudio} from "./sound.js";
import {groundHeight,obstruction,checkpoints,routeAt,buildTerrain} from "./terrain.js";

const $=id=>document.getElementById(id);
const canvas=$("scene"),mobile=matchMedia("(pointer:coarse)").matches,reduced=matchMedia("(prefers-reduced-motion: reduce)").matches;
const audio=mechAudio(),keys=new Set();
let m=newMotion();
let active=false,first=false,lamps=true,started=false,pressed=null,point=null,look={yaw:0,pitch:0},cam=null;
let renderer,previous=0,clock=0,uiAt=0;
const flightMode=()=>m.fly?"AIRBORNE":m.charge?"LOADING":m.landing>.26?"TOUCHDOWN":active?"PILOTING":started?"PAUSED":"STANDBY";

function view(){
  $("view").innerHTML=first?"1인칭 <kbd>V</kbd>":"3인칭 <kbd>V</kbd>";
  $("view").setAttribute("aria-pressed",String(first));
  $("cockpit").hidden=!first||!active;
}
function light(){
  $("light").innerHTML=lamps?"조명 켜짐 <kbd>T</kbd>":"조명 꺼짐 <kbd>T</kbd>";
  $("light").setAttribute("aria-pressed",String(lamps));
}
function lock(){
  if(!mobile&&document.pointerLockElement!==canvas&&canvas.requestPointerLock){
    try{canvas.requestPointerLock()?.catch(()=>{})}catch{}
  }
}
function begin(){
  if(!renderer)return;
  if(!started){
    const stop=checkpoints[Number($("departure").value)]||checkpoints[0];
    m=newMotion(stop.z);
    $("departure").closest("label").hidden=true;
  }
  started=true;active=true;cam=null;
  document.body.classList.add("piloting");
  $("start-panel").hidden=true;$("pause").hidden=false;$("touch").hidden=!mobile;
  $("begin").blur();audio.start();audio.active(true);view();
  updatePanel();lock();
}
function pause(){
  if(!active)return;
  active=false;keys.clear();audio.active(false);view();
  document.body.classList.remove("piloting");
  $("start-panel").hidden=false;$("pause").hidden=true;$("touch").hidden=true;
  $("begin").firstChild.nodeValue="Resume Piloting ";
  if(document.pointerLockElement===canvas)document.exitPointerLock();
  updatePanel();
}
function aim(dx,dy){
  look.yaw+=dx*.0027;look.pitch=clamp(look.pitch-dy*.0027,-.76,.64);
}
function command(key,repeat=false){
  if(key==="KeyO"||key==="KeyL"){
    m.drive=clamp(Math.round(m.drive*10+(key==="KeyO"?1:-1))/10,0,1);
  }else if(key==="KeyI"||key==="KeyK"){
    m.power=clamp(Math.round(m.power*10+(key==="KeyI"?1:-1))/10,0,1);
  }else{
    if(repeat)return;
    if(key==="Space"&&active)requestJump(m);
    if(key==="KeyV"){first=!first;cam=null;view()}
    if(key==="KeyT"){lamps=!lamps;light()}
    if(key==="Escape")pause();
  }
  updatePanel();
}
function updatePanel(){
  const speed=Math.hypot(m.vx,m.vz)*3.6,top=speedLimit(m)*3.6;
  const here=routeAt(m.z),next=checkpoints[checkpoints.indexOf(here)+1];
  $("sector-name").textContent=here.name;
  $("route-next").textContent=next?next.name+" · "+Math.max(0,Math.round(next.arrival-m.z))+" m":"갱도 끝까지 "+Math.max(0,Math.round(229-m.z))+" m";
  $("state").textContent=flightMode();$("speed").textContent=speed.toFixed(1);
  $("drive").textContent=Math.round(m.drive*100)+"%";$("limit").textContent=top.toFixed(1)+" km/h";
  $("power").textContent=Math.round(m.power*100);$("height").textContent=m.lift.toFixed(1)+" m";
  $("speed-bar").style.width=Math.min(100,speed/31*100)+"%";$("power-bar").style.width=m.power*100+"%";
  for(const [i,id] of ["fl","fr","rl","rr"].entries())$(id).classList.toggle("on",m.feet[i].contact);
}
function lookAt(eye,target,fov){
  const f=unit(sub(target,eye)),r=unit(cross([0,1,0],f)),u=cross(f,r);
  return {eye,axes:[...r,...u,...f],fov};
}
function desiredCamera(body,dt){
  const narrow=canvas.width/canvas.height<1;
  let target;
  if(!started){
    const a=.61+Math.sin(clock*.16)*.18;
    const eye=[Math.sin(a)*(narrow?8.65:7.0),narrow?3.2:2.66,Math.cos(a)*(narrow?8.65:7.0)];
    const off=narrow?.16:1.64;
    target=lookAt(eye,[Math.cos(a)*off,narrow?1.46:1.20,-Math.sin(a)*off],narrow?.77:.62);
  }else if(first&&active){
    const spring=reduced?0:m.bounce*.022;
    const eye=local(body,[0,.135+spring,.61]);
    target={eye,axes:axes(look.yaw,look.pitch+m.pitch*(reduced?.16:.80),m.roll*(reduced?.14:.86)),fov:narrow?.84:.69};
  }else{
    const follow=look.yaw,dist=narrow?8.55:7.0;
    const y=3.10+look.pitch*2.9+m.surface+m.lift*.38;
    const behind=[m.x-Math.sin(follow)*dist+Math.cos(follow)*2.44,y,m.z-Math.cos(follow)*dist-Math.sin(follow)*2.44];
    const aimAt=add(body.at,[Math.sin(follow)*.48,-.62+look.pitch*.58,Math.cos(follow)*.48]);
    if(reduced)aimAt[1]=1.16+m.surface+m.lift;
    let eye=behind;
    for(let i=1;i<=12;i++){
      const t=i/12,p=aimAt.map((v,j)=>mix(v,behind[j],t));
      if(p[1]<groundHeight(p[0],p[2])+.35||obstruction(p[0],p[1],p[2],.22)){
        const clear=Math.max(.21,(i-1.4)/12);
        eye=aimAt.map((v,j)=>mix(v,behind[j],clear));break;
      }
    }
    eye[1]=Math.max(eye[1],groundHeight(eye[0],eye[2])+.48);
    target=lookAt(eye,aimAt,narrow?.79:.63);
  }
  if(first&&active||!cam){cam=target;return cam}
  const damp=1-Math.exp(-dt*(started?8:4));
  const eye=cam.eye.map((v,i)=>mix(v,target.eye[i],damp));
  const f=unit(cam.axes.slice(6).map((v,i)=>mix(v,target.axes[i+6],damp)));
  const r=unit(cross([0,1,0],f));
  cam={eye,axes:[...r,...cross(f,r),...f],fov:target.fov};
  return cam;
}
function frame(stamp){
  const dt=previous?clamp((stamp-previous)/1000,0,.045):.016;
  previous=stamp;
  if(active||!started)clock+=dt;
  const ratio=Math.min(window.devicePixelRatio||1,1.5,1600/Math.max(1,canvas.clientWidth));
  const w=Math.round(canvas.clientWidth*ratio),h=Math.round(canvas.clientHeight*ratio);
  if(canvas.width!==w||canvas.height!==h){canvas.width=w;canvas.height=h;cam=null}
  if(active){
    const move={x:Number(keys.has("KeyD"))-Number(keys.has("KeyA")),z:Number(keys.has("KeyW"))-Number(keys.has("KeyS")),yaw:look.yaw};
    const length=Math.max(1,Math.hypot(move.x,move.z));move.x/=length;move.z/=length;
    look.yaw+=(Number(keys.has("ArrowRight"))-Number(keys.has("ArrowLeft")))*dt*1.8;
    look.pitch=clamp(look.pitch+(Number(keys.has("ArrowUp"))-Number(keys.has("ArrowDown")))*dt*.9,-.76,.64);
    const n=Math.max(1,Math.ceil(dt/.009));
    for(let i=0;i<n;i++)advance(m,move,Math.max(.0001,dt/n),clock,audio.hit);
    if(clock>=uiAt){
      audio.sustain(Math.hypot(m.vx,m.vz),m.power,m.feet.filter(f=>!f.contact).length);
      updatePanel();uiAt=clock+.053;
    }
  }
  const scene=assemble(m,clock,reduced);
  renderer.render(desiredCamera(scene.body,dt),scene.poses,scene.body,scene.points,m.tracks,clock,active&&first,lamps);
  requestAnimationFrame(frame);
}

$("begin").onclick=begin;$("pause").onclick=pause;
$("view").onclick=()=>{if(!started){begin();if(!started)return}command("KeyV")};
$("light").onclick=()=>command("KeyT");
$("sound").onclick=()=>{
  const enabled=audio.toggle();
  $("sound").textContent=enabled?"음향 켜짐":"음향 꺼짐";$("sound").setAttribute("aria-pressed",String(enabled));
  if(active&&enabled)audio.start();
};
const controls=new Set(["KeyW","KeyA","KeyS","KeyD","Space","KeyO","KeyL","KeyI","KeyK","KeyV","KeyT","Escape","ArrowUp","ArrowDown","ArrowRight","ArrowLeft"]);
window.addEventListener("keydown",e=>{
  if(!controls.has(e.code)||(e.code==="Space"&&e.target instanceof HTMLButtonElement))return;
  if(!active&&!["KeyT","KeyO","KeyL","KeyI","KeyK"].includes(e.code))return;
  e.preventDefault();keys.add(e.code);command(e.code,e.repeat);
});
window.addEventListener("keyup",e=>keys.delete(e.code));
window.addEventListener("blur",()=>{keys.clear();point=null;pressed=null});
document.addEventListener("visibilitychange",()=>{if(document.hidden){keys.clear();pause()}});
document.addEventListener("pointerlockchange",()=>{point=null});
canvas.addEventListener("pointerdown",e=>{
  if(!active||e.button!==0)return;
  if(!mobile)lock();
  pressed=e.pointerId;point=[e.clientX,e.clientY];
  canvas.setPointerCapture(e.pointerId);
});
canvas.addEventListener("pointermove",e=>{
  if(!active||document.pointerLockElement===canvas||pressed!==e.pointerId)return;
  if(point)aim(e.clientX-point[0],e.clientY-point[1]);
  point=[e.clientX,e.clientY];
});
for(const event of ["pointerup","pointercancel","lostpointercapture"])canvas.addEventListener(event,e=>{
  if(pressed===e.pointerId){pressed=null;point=null}
});
document.addEventListener("mousemove",e=>{if(active&&document.pointerLockElement===canvas)aim(e.movementX,e.movementY)});
for(const b of document.querySelectorAll("[data-key]")){
  const key=b.dataset.key;
  if(b.closest("#touch")){
    b.addEventListener("pointerdown",e=>{e.preventDefault();b.setPointerCapture(e.pointerId);keys.add(key);command(key)});
    for(const event of ["pointerup","pointercancel","lostpointercapture"])b.addEventListener(event,()=>keys.delete(key));
  }else b.onclick=()=>{command(key);b.blur()};
}
try{
  renderer=createField(canvas,buildMachine(),buildTerrain());
  updatePanel();requestAnimationFrame(frame);
}catch(error){
  console.error(error);$("failure").hidden=false;$("begin").disabled=true;
}
