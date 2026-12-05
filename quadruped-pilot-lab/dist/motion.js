import {clamp,mix,smooth,add,sub,mul,dot,unit,axes,local,segment} from "./machine.js";
import {groundHeight,groundNormal,canDrive,obstruction} from "./terrain.js";

const layout=[[-1,1],[1,1],[-1,-1],[1,-1]];
const stepOrder=[0,3,1,2];
const gravity=9.81;
const scale=(v,t,d)=>mix(v,t,1-Math.exp(-d));
const atGround=(m,side,row)=>{
  const c=Math.cos(m.yaw),s=Math.sin(m.yaw);
  const x=m.x+side*1.76*c+row*1.33*s,z=m.z-side*1.76*s+row*1.33*c;
  return [x,groundHeight(x,z),z];
};
export function speedLimit(m){return (2.0+6.6*m.drive)*(1-m.power*.64)}
export function newMotion(z=0){
  const ground=groundHeight(0,z);
  const m={x:0,z,ground,surface:ground,airY:ground,yaw:0,vx:0,vz:0,drive:.7,power:0,fly:0,lift:0,vertical:0,charge:0,leapHeight:0,landing:0,bounce:0,pitch:0,roll:0,rot:0,stepCursor:0,stepGap:0,
    feet:[],tracks:[]};
  m.feet=layout.map(([side,row])=>({side,row,p:atGround(m,side,row),move:null,contact:true}));
  return m;
}
export function requestJump(m){
  if(m.fly||m.charge)return false;
  m.leapHeight=mix(.39,2.84,Math.pow(m.power,1.48));
  m.charge=.16+m.power*.11;
  return true;
}
function stamp(m,f,clock,signal){
  m.tracks.push({x:f.p[0],z:f.p[2],yaw:m.yaw,expires:clock+12});
  if(m.tracks.length>24)m.tracks.shift();
  signal("foot",.45+Math.min(.50,Math.hypot(m.vx,m.vz)*.067),f.side);
  m.bounce-=.11;
  m.roll+=f.side*.013;
}
function updateFeet(m,dt,clock,signal){
  const speed=Math.hypot(m.vx,m.vz),pace=smooth(0,7.9,speed),duration=mix(.30,.18,pace);
  m.stepGap-=dt;
  let airborne=0;
  for(const f of m.feet){
    if(!f.move)continue;
    airborne++;
    const a=f.move;a.t=Math.min(1,a.t+dt/a.duration);
    const p=smooth(0,1,a.t);
    const x=mix(a.from[0],a.to[0],p),z=mix(a.from[2],a.to[2],p);
    const lift=Math.pow(Math.sin(a.t*Math.PI),1.35)*a.raise;
    f.p=[x,groundHeight(x,z)+lift,z];
    if(a.t===1){f.move=null;f.contact=true;airborne--;stamp(m,f,clock,signal)}
  }
  if(m.charge||m.stepGap>0||airborne>=(speed>3.3?2:1))return;
  const maxError=mix(.24,.54,pace);
  for(let i=0;i<4;i++){
    const index=(m.stepCursor+i)%4,f=m.feet[stepOrder[index]],neutral=atGround(m,f.side,f.row);
    if(f.move||Math.hypot(neutral[0]-f.p[0],neutral[2]-f.p[2])<maxError)continue;
    const lead=duration*.55+.065;
    const tx=neutral[0]+m.vx*lead,tz=neutral[2]+m.vz*lead;
    const canPlant=!obstruction(tx,groundHeight(tx,tz)+.20,tz,.27)&&Math.abs(groundHeight(tx,tz)-m.ground)<.86;
    const to=canPlant?[tx,groundHeight(tx,tz),tz]:neutral;
    f.move={from:f.p,to,t:0,duration,raise:mix(.23,.46,pace)};
    f.contact=false;
    m.stepCursor=(index+1)%4;
    m.stepGap=mix(.10,.063,pace);
    break;
  }
}
export function advance(m,input,dt,clock,signal=()=>{}){
  const previous=[m.vx,m.vz],v=speedLimit(m),amount=Math.min(1,Math.hypot(input.x,input.z));
  const rotation=clamp(Math.atan2(Math.sin(input.yaw-m.yaw),Math.cos(input.yaw-m.yaw)),-dt*1.85,dt*1.85);
  if(!m.fly)m.yaw+=rotation;
  m.rot=scale(m.rot,rotation/dt,dt*9);
  const c=Math.cos(m.yaw),s=Math.sin(m.yaw),coast=dt*(m.fly?.65:amount?4.0:6.2);
  const throttle=m.charge?.31:1;
  m.vx=scale(m.vx,(input.x*c+input.z*s)*v*throttle,coast);
  m.vz=scale(m.vz,(input.z*c-input.x*s)*v*throttle,coast);
  const nx=m.x+m.vx*dt,nz=m.z+m.vz*dt;
  if(canDrive(nx,m.z,m.x,m.z))m.x=nx;
  else m.vx=0;
  if(canDrive(m.x,nz,m.x,m.z))m.z=nz;
  else m.vz=0;
  m.ground=groundHeight(m.x,m.z);
  m.surface=scale(m.surface,m.ground,dt*18);

  if(m.charge){
    m.charge=Math.max(0,m.charge-dt);
    if(!m.charge){
      m.vertical=Math.sqrt(2*gravity*m.leapHeight);m.fly=1;m.airY=m.surface+.001;m.lift=.001;
      signal("takeoff",.45+m.power*.49,0);
    }
  }
  if(m.fly){
    m.vertical-=gravity*dt;
    const next=m.airY+m.vertical*dt;
    if(m.vertical>0&&obstruction(m.x,next+2.62,m.z,.18))m.vertical=-.25;
    else m.airY=next;
    m.lift=m.airY-m.ground;
    if(m.lift<=0){
      const impact=Math.min(1,Math.abs(m.vertical)/7.3);
      m.lift=0;m.vertical=0;m.fly=0;m.power=0;m.drive=1;m.landing=.75+impact*.23;m.bounce=-.51-impact*.21;
      for(const f of m.feet){f.p=atGround(m,f.side,f.row);f.move=null;f.contact=true;stamp(m,f,clock,()=>{})}
      signal("land",impact,0);
    }else for(const f of m.feet){
      f.contact=false;f.move=null;
      const neutral=atGround(m,f.side,f.row),tuck=smooth(0,.65,m.lift)*(m.vertical>0?1:.64);
      f.p=[mix(neutral[0],m.x,tuck*.15),m.airY+tuck*(f.row===1?.43:.29),mix(neutral[2],m.z,tuck*.13)];
    }
  }else updateFeet(m,dt,clock,signal);

  const ax=(m.vx-previous[0])/dt,az=(m.vz-previous[1])/dt;
  const front=m.feet[0].p[1]+m.feet[1].p[1]-m.feet[2].p[1]-m.feet[3].p[1];
  const right=m.feet[1].p[1]+m.feet[3].p[1]-m.feet[0].p[1]-m.feet[2].p[1];
  const gait=m.fly?0:1;
  m.pitch=scale(m.pitch,clamp(-(ax*s+az*c)*.010+front*.048*gait,-.23,.23)+(m.fly?clamp(m.vertical*.019,-.12,.13):0),dt*10);
  m.roll=scale(m.roll,clamp(-(ax*c-az*s)*.011+right*.076*gait-m.rot*.034,-.19,.19),dt*10);
  m.landing*=Math.exp(-dt*8);
  m.bounce=scale(m.bounce,0,dt*14);
  m.tracks=m.tracks.filter(t=>t.expires>clock);
}
function kneeBetween(a,b,bias){
  const forward=unit(sub(b,a)),line=Math.min(2.74,Math.hypot(...sub(b,a)));
  const upper=1.24,lower=1.53;
  const along=clamp((upper*upper-lower*lower+line*line)/(2*line),.03,upper*.995);
  const out=unit(sub(bias,mul(forward,dot(bias,forward))));
  return add(add(a,mul(forward,along)),mul(out,Math.sqrt(upper*upper-along*along)));
}
export function assemble(m,clock,reduced=false){
  const bob=reduced?0:Math.sin(clock*2.4)*.012+m.bounce*.28;
  const y=1.78+(m.fly?m.airY:m.surface)-(m.charge?.22*Math.min(1,(.32-m.charge)*5):0)-m.landing*.20+bob;
  const body={mesh:"body",at:[m.x,y,m.z],axes:axes(m.yaw,m.pitch,m.roll)};
  const poses=[body,{...body,mesh:"lens"}];
  const across=body.axes.slice(0,3);
  for(const f of m.feet){
    const hip=local(body,[f.side*1.19,-.11,f.row*1.015]);
    const footYaw=m.yaw+f.side*.055;
    const [nx,ny,nz]=groundNormal(f.p[0],f.p[2]),c=Math.cos(footYaw),s=Math.sin(footYaw);
    const pitch=f.contact?Math.atan2(-(nx*s+nz*c),ny):Math.sin((f.move?.t??.67)*Math.PI)*.16;
    const roll=f.contact?Math.atan2(-(nx*c-nz*s),ny):0;
    const footPose={mesh:"foot",at:f.p,axes:axes(footYaw,pitch,roll)};
    const heel=local(footPose,[0,.21,-.065]);
    const bias=local({...body,at:[0,0,0]},[f.side*.98,.56,f.row*.20]);
    const knee=kneeBetween(hip,heel,bias);
    const upper=segment(hip,knee,across),lower=segment(knee,heel,across);
    const pinAxes=axes(m.yaw,m.pitch*.42,m.roll*.39);
    poses.push({...upper,mesh:"thigh"},{...lower,mesh:"shin"},footPose,{mesh:"hub",at:knee,axes:pinAxes});
    const cylinder=local(upper,[f.side*.115,-.12,.32]);
    const anchor=local(lower,[f.side*.105,-.084,.49]);
    const barrel=add(cylinder,mul(sub(anchor,cylinder),.62));
    poses.push({...segment(cylinder,barrel,across),mesh:"shock"},{...segment(barrel,anchor,across),mesh:"rod"});
  }
  return {body,poses,points:m.feet.map(f=>f.p)};
}
