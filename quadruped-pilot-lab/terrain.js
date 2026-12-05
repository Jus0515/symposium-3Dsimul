import {Mesh,mix,smooth,unit} from "./machine.js";

const color=hex=>[0,2,4].map(i=>parseInt(hex.slice(i,i+2),16)/255);
const snow=color("bfcbd6"),rock=[color("59656e"),color("414b54"),color("747d83"),color("515a60")];
const timber=color("756153"),smoke=color("38404a"),metal=color("64737f"),warm=color("f2ba76"),brick=color("75605c");
const navy=color("4a5862"),sand=color("8a8980"),canvas=color("605f54");
const blockers=[];
const hash=i=>{const n=Math.sin(i*97.314+1.47)*43758.642;return n-Math.floor(n)};
const pulse=(a,b,c,d,x)=>smooth(a,b,x)*(1-smooth(c,d,x));
const shelter=(x,z,w,d,h)=>blockers.push({x,z,w,d,h,base:groundHeight(x,z)});
function bore(z,side){
  const room=side<0?pulse(169,177,183,191,z):pulse(190,197,204,213,z);
  return 7.2+5.1*room;
}
const ridge=z=>pulse(139,163,229,249,z);
export const checkpoints=[
  {name:"출발 설원",z:0,arrival:-20},
  {name:"병영 참호",z:26,arrival:23},
  {name:"민간인 정착지",z:75,arrival:69},
  {name:"광산 갱도",z:140,arrival:137}
];
export function routeAt(z){return checkpoints.reduce((current,stop)=>z>=stop.arrival?stop:current,checkpoints[0])}
export function inMine(x,z){return z>145&&z<232&&Math.abs(x)<bore(z,x)}

/** Clamped route grading with an excavated trench and a continuous mine floor. */
export function groundHeight(x,z){
  const trench=-2.38*pulse(20,32,48,62,z)*(1-smooth(6.2,11.8,Math.abs(x)));
  const verge=smooth(3.8,17,Math.abs(x))*pulse(12,30,223,246,z);
  const low=verge*(.26*Math.sin(z*.16+x*.43)+.23*Math.cos(z*.24-x*.19));
  const knoll=3.2*Math.exp(-(((x+23)/15)**2+((z-85)/31)**2))+3.7*Math.exp(-(((x-28)/19)**2+((z-115)/25)**2));
  const width=bore(z,x);
  const valley=(1-smooth(width-1.45,width+3.6,Math.abs(x)))*pulse(128,147,222,239,z);
  const hill=smooth(width-.70,width+9.2,Math.abs(x));
  const face=(14+4*Math.sin(x*.23)+3*Math.cos(z*.14))*ridge(z)*hill*(1-smooth(46,99,Math.abs(x)));
  const tunnel=-1.75*smooth(150,170,z)-.95*pulse(172,183,218,226,z);
  return trench+low+knoll*verge+face+tunnel*valley;
}

export function groundNormal(x,z){
  const r=.14;
  return unit([groundHeight(x-r,z)-groundHeight(x+r,z),r*2,groundHeight(x,z-r)-groundHeight(x,z+r)]);
}

export function obstruction(x,y,z,margin){
  if(inMine(x,z)){
    const ratio=(x/(bore(z,x)-.045))**2;
    const roof=groundHeight(0,z)+.37+7.7*Math.sqrt(Math.max(0,1-ratio));
    if(y>roof-margin)return true;
  }
  return blockers.some(b=>Math.abs(x-b.x)<b.w*.5+margin&&Math.abs(z-b.z)<b.d*.5+margin&&y<b.base+b.h+margin);
}

export function canDrive(x,z,fromX,fromZ){
  const floor=groundHeight(x,z);
  if(obstruction(x,floor+1.5,z,1.24))return false;
  if(z>148&&z<229&&Math.abs(fromX)<bore(fromZ,fromX)-1.35&&Math.abs(x)>bore(z,x)-1.35)return false;
  const [nx,ny,nz]=groundNormal(x,z),dx=x-fromX,dz=z-fromZ;
  const uphill=-(nx*dx+nz*dz);
  return uphill<Math.hypot(dx,dz)*ny*.57+.002;
}

function tile(g,x0,z0,w,d,nx,nz){
  const pts=Array.from({length:nz+1},(_,j)=>Array.from({length:nx+1},(_,i)=>{
    const x=x0+i*w/nx,z=z0+j*d/nz;
    return {p:[x,groundHeight(x,z),z],n:groundNormal(x,z)};
  }));
  for(let j=0;j<nz;j++)for(let i=0;i<nx;i++){
    const a=pts[j],b=pts[j+1],q=[a[i],b[i],b[i+1],a[i+1]];
    const faces=[[q[0],q[1],q[2]],[q[0],q[2],q[3]]];
    for(const f of faces)g.face(f.map(o=>o.p),snow,5,f.map(o=>o.n));
  }
}

function lamp(g,lights,x,y,z,h=3.4,strength=1.6){
  for(const a of [0,h*.65])g.tube([x,y+a,z],[x,y+(a===0?h*.65:h),z],a===0?.069:.045,.045,metal,1,9);
  g.plate(x,y+h,z,.31,.13,.39,smoke,1,.05);
  g.plate(x,y+h-.077,z,.24,.025,.29,warm,4,.02);
  lights.push([x,y+h-.18,z,strength]);
}
const paletteFont={
  T:["111","010","010","010","010"],R:["110","101","110","101","101"],
  E:["111","100","110","100","111"],N:["101","111","111","111","101"],
  C:["111","100","100","100","111"],A:["010","101","111","101","101"],H:["101","101","111","101","101"],
  S:["111","100","111","001","111"],L:["100","100","100","100","111"],
  M:["101","111","101","101","101"],I:["111","010","010","010","111"],
  O:["111","101","101","101","111"],W:["101","101","111","111","101"]
};
function sign(g,label,x,z){
  const y=groundHeight(x,z),w=label.length*.28+.46;
  g.tube([x-w*.30,y,z],[x-w*.30,y+2.02,z],.050,.050,metal);
  g.tube([x+w*.30,y,z],[x+w*.30,y+2.02,z],.050,.050,metal);
  g.plate(x,y+1.95,z,w,.63,.104,smoke,1,.043);
  g.plate(x+w*.46,y+1.95,z-.064,.064,.44,.018,warm,4,.003);
  for(let i=0;i<label.length;i++){
    const f=paletteFont[label[i]];
    if(!f)continue;
    for(let j=0;j<5;j++)for(let k=0;k<3;k++)if(f[j][k]==="1"){
      g.plate(x+(i-(label.length-1)*.5)*.27+(k-1)*.059,y+2.09-j*.067,z-.059,.049,.051,.014,snow,4,.004);
    }
  }
}
function roof(g,x,y,z,w,d,rise){
  const a=x-w*.5,b=x+w*.5,f=z-d*.5,e=z+d*.5,p=y+rise;
  g.face([[a,y,f],[a,y,e],[x,p,e],[x,p,f]],metal,1);
  g.face([[x,p,f],[x,p,e],[b,y,e],[b,y,f]],metal,1);
  g.face([[a,y+.065,f],[a,y+.065,e],[x,p+.065,e],[x,p+.065,f]],snow,5);
  g.face([[x,p+.065,f],[x,p+.065,e],[b,y+.065,e],[b,y+.065,f]],snow,5);
  g.face([[a,y,f],[x,p,f],[b,y,f]],timber,7);
  g.face([[b,y,e],[x,p,e],[a,y,e]],timber,7);
  for(const end of [f,e])g.tube([a,y,end],[x,p,end],.047,.047,metal);
  for(const end of [f,e])g.tube([x,p,end],[b,y,end],.047,.047,metal);
}
function house(g,lights,x,z,w,d,variant){
  const y=groundHeight(x,z),wall=variant%3===0?brick:variant%3===1?timber:navy,h=3.05+(variant%2)*.30;
  g.plate(x,y+.25,z,w+.17,.57,d+.13,rock[2],6,.059);
  g.plate(x,y+.28+h*.48,z,w,h,d,wall,7,.059);
  roof(g,x,y+h+.20,z,w+.40,d+.48,1.36);
  const front=z-d*.518,p=w*.28;
  for(const s of [-1,1]){
    const wx=x+s*p;
    g.plate(wx,y+1.70,front,.89,1.04,.12,smoke,1,.052);
    g.plate(wx,y+1.70,front-.079,.72,.84,.022,warm,4,.017);
    g.plate(wx,y+1.70,front-.099,.043,.84,.029,navy,1,.008);
    g.plate(wx,y+1.70,front-.099,.72,.036,.029,navy,1,.008);
    for(const dz of [-d*.23,d*.23]){
      const ax=x+s*w*.508;
      g.plate(ax,y+1.76,z+dz,.10,.85,1.04,smoke,1,.035);
      g.plate(ax+s*.057,y+1.76,z+dz,.021,.62,.81,warm,4,.012);
      g.plate(ax+s*.072,y+1.76,z+dz,.024,.63,.042,navy,1,.004);
    }
  }
  g.plate(x,y+1.09,front-.015,.97,2.05,.113,smoke,1,.035);
  g.plate(x+.33,y+1.05,front-.088,.045,.06,.022,warm,1,.006);
  for(let j=0;j<3;j++)g.plate(x,y+.07+j*.10,front-.58+j*.15,1.4,.17,.38,rock[2],6,.039);
  g.plate(x+w*.31,y+h+.87,z+.8,.42,1.04,.48,brick,7,.03);
  g.plate(x+w*.31,y+h+1.41,z+.8,.51,.095,.55,snow,5,.045);
  lights.push([x,y+1.92,front-.44,1.30]);
  shelter(x,z,w,d,h+1.6);
}
function barrier(g,x,z,along=true){
  const y=groundHeight(x,z);
  for(let j=0;j<3;j++){
    const w=along?.54:.91,d=along?.91:.54;
    g.plate(x,y+.17+j*.21,z+(j%2)*.13,w,.25,d,j%2?sand:canvas,7,.13);
  }
}
function person(g,x,z,role,turn=.0){
  const y=groundHeight(x,z),uniform=role==="soldier"?color("777b69"):role==="civil"?color("8c6f60"):color("819099");
  const boot=color("383d46"),skin=color("ba927d");
  const place=(dx,h,dz)=>[x+dx*Math.cos(turn)+dz*Math.sin(turn),y+h,z-dx*Math.sin(turn)+dz*Math.cos(turn)];
  for(const s of [-1,1]){
    g.tube(place(s*.126,.13,.04),place(s*.103,.94,0),.084,.105,uniform,7,12);
    const [u,v,w]=place(s*.126,.10,.09);g.plate(u,v,w,.18,.16,.31,boot,7,.04);
    g.tube(place(s*.227,1.40,.00),place(s*.279,.94,.026),.074,.086,uniform,7,12);
    g.tube(place(s*.277,.90,.024),place(s*.278,.985,.026),.047,.052,boot,7,10);
  }
  g.tube(place(0,.82,0),place(0,1.43,0),.19,.235,uniform,7,16);
  g.tube(place(0,1.42,0),place(0,1.69,0),.103,.101,skin,7,14);
  g.tube(place(0,1.615,0),place(0,1.79,0),.119,.087,role==="soldier"?canvas:boot,7,16);
  if(role==="soldier"){
    const [u,v,w]=place(0,1.15,.151);g.plate(u,v,w,.37,.177,.145,canvas,7,.052);
  }
}
function barracks(g,lights,side,z){
  const x=side*6.6,y=groundHeight(x,z);
  g.plate(x,y+1.08,z,3.1,2.38,7.4,navy,1,.09);
  roof(g,x,y+2.29,z,3.33,7.7,.69);
  for(const off of [-2.3,2.25]){
    g.plate(x-side*1.58,y+1.51,z+off,.078,.78,1.19,smoke,1,.05);
    g.plate(x-side*1.63,y+1.52,z+off,.024,.60,.97,warm,4,.015);
  }
  g.plate(x-side*1.57,y+.95,z,.094,2.04,.95,smoke,1,.025);
  g.plate(x-side*1.64,y+2.07,z,.064,.12,.35,warm,4,.018);
  lights.push([x-side*1.88,y+2.34,z,1.95]);
  shelter(x,z,3.1,7.4,3.0);
}
function trench(g,lights){
  sign(g,"TRENCH",-4.8,20);
  for(const side of [-1,1]){
    barracks(g,lights,side,35.3+side*1.5);
    barracks(g,lights,side,46.0+side*.76);
    for(let z=25;z<54;z+=1.12){
      const x=side*8.54,y=groundHeight(x,z);
      g.plate(x,y+.59,z,.20,1.22,1.19,timber,7,.035);
      if(Math.round(z*3)%3===0)g.plate(x-side*.14,y+.59,z,.22,1.35,.22,smoke,1,.02);
      if(z<30||z>50)barrier(g,side*5.34,z);
      if(z>30&&z<51){
        const edge=side*9.16;
        g.plate(edge,groundHeight(edge,z)+.29,z,.73,.54,1.18,sand,7,.13);
        g.plate(edge,groundHeight(edge,z)+.57,z,.65,.18,1.16,snow,5,.12);
      }
    }
    lamp(g,lights,side*4.78,groundHeight(side*4.78,30),30,3.67,1.7);
    lamp(g,lights,side*4.77,groundHeight(side*4.77,50),50,3.60,1.75);
    person(g,side*4.7,39.4+side*.72,"soldier",side*.65);
    person(g,side*5.0,48.1+side*.55,"soldier",side*1.3);
  }
  for(const z of [30,32,35,38,41,44,47,50]){
    for(const x of [-3.2,3.2]){
      const y=groundHeight(x,z);
      g.plate(x,y+.017,z,.46,.032,1.04,metal,1,.041);
    }
  }
}
function village(g,lights){
  sign(g,"SETTLEMENT",-5.35,68.9);
  const homes=[[-11.4,77.3,7.2,6.7],[11.2,80.3,7.5,6.75],[-12.6,91.1,8.0,7.4],[10.7,95.6,8.4,7.6],[-13.7,105.6,8.7,6.6],[10.5,111.0,7.2,7.35],[21.8,93,7.0,6.25],[-23.5,89.4,7.3,6.49]];
  homes.forEach(([x,z,w,d],i)=>house(g,lights,x,z,w,d,i));
  for(const [x,z] of [[-5.5,76],[5.8,88],[-5.6,99],[5.0,110]]){
    lamp(g,lights,x,groundHeight(x,z),z,4.65,2.8);
  }
  for(const [x,z] of [[5.9,83],[-6.7,93],[5.6,103],[-6.25,110.3]])person(g,x,z,"civil",x>0?-1.3:1.18);
  for(const [x,z] of [[-8,83],[7.2,90],[-10.2,103]]){
    const y=groundHeight(x,z);
    g.plate(x,y+.49,z,1.21,.13,.42,timber,7,.046);
    g.plate(x,y+.27,z-.1,1.10,.49,.074,metal,1,.017);
    shelter(x,z,1.20,.42,.60);
  }
}
function arch(g,x,z,scale=1){
  const y=groundHeight(0,z),r=5.3*scale,h=5.65*scale;
  const rings=Array.from({length:10},(_,i)=>{
    const a=i*Math.PI/9;
    return [x+r*Math.cos(a),y+.32+h*Math.sin(a),z];
  });
  for(let i=1;i<rings.length;i++)g.tube(rings[i-1],rings[i],.12,.12,metal,1,8);
  for(const s of [-1,1]){
    g.plate(x+s*r,y+.29,z,.52,.51,.54,metal,1,.07);
    g.plate(x+s*r,y+1.13,z,.30,.19,.27,color("bc9562"),7,.014);
  }
}
function mine(g,lights){
  sign(g,"MINE",-5.23,133);
  const start=146,end=233,rows=42,sides=22;
  const skin=(j,k,outer)=>{
    const z=mix(start,end,j/rows),a=k*Math.PI/sides,dist=bore(z,Math.cos(a));
    const stable=k===0||k===sides?0:1;
    const rough=hash(j*43+k*3)-.5;
    const fluct=rough*1.13*stable;
    const inner=groundHeight(0,z)+.30+(7.68+fluct)*Math.sin(a);
    const top=inner+(2.0+ridge(z)*4.8)*Math.sin(a);
    return [(dist+fluct+(outer?1.20:0))*Math.cos(a),outer?top:inner,z+(j>0&&j<rows?(k%2-.5)*.88+fluct*.32:0)];
  };
  for(let j=0;j<rows;j++)for(let k=0;k<sides;k++){
    const f=[skin(j,k,false),skin(j+1,k,false),skin(j+1,k+1,false),skin(j,k+1,false)];
    g.face([f[0],f[1],f[2]],rock[(j*3+k*7)%4],6);
    g.face([f[0],f[2],f[3]],rock[(j*7+k*3+1)%4],6);
    const o=[skin(j,k,true),skin(j,k+1,true),skin(j+1,k+1,true),skin(j+1,k,true)];
    g.face(o,j<6&&k>4&&k<16?snow:rock[(j+k)%4],j<6&&k>4&&k<16?5:6);
    if(j===0||j===rows-1){
      const a=j===0?f[0]:f[1],b=j===0?f[3]:f[2],c=j===0?o[1]:o[2],d=j===0?o[0]:o[3];
      g.face(j===0?[b,a,d,c]:[a,b,c,d],rock[(k+1)%4],6);
    }
  }
  for(const z of [147.5,156.2,168.6,182,193,205,216.2,227]){
    arch(g,0,z);
    const x=z%2>1?-3.6:3.6,y=groundHeight(x,z);
    lamp(g,lights,x,y,z-1,4.0,3.6);
  }
  for(let j=0;j<28;j++){
    const a=147+j*2.9,b=a+2.9;
    for(const x of [2.6,3.42]){
      const y=groundHeight(x,a),t=groundHeight(x,b);
      g.tube([x,y+.06,a],[x,t+.06,b],.034,.034,metal,1,7);
    }
    g.plate(3.01,groundHeight(3.01,a)+.023,a,1.17,.044,.19,timber,7,.015);
  }
  for(const [x,z] of [[-4.9,176],[5.0,193],[-4.7,204],[-5.2,219]]){
    const y=groundHeight(x,z);
    for(let j=0;j<4;j++)g.plate(x+(j%2)*.62,y+.28+Math.floor(j/2)*.48,z+.06*j,.65,.55,.72,rock[j%4],6,.09);
    shelter(x+.28,z,.98,.75,1.02);
  }
  for(const [side,z] of [[-1,180],[1,201]]){
    const x=side*8.4,y=groundHeight(x,z);
    lamp(g,lights,x,y,z-2.2,3.25,3.15);
    for(const dz of [-1.65,1.65]){
      const px=side*7.75,base=groundHeight(px,z+dz);
      g.tube([px,base,z+dz],[px,base+3.7,z+dz],.127,.127,timber,7,8);
      g.plate(px,base+.19,z+dz,.36,.37,.35,metal,1,.04);
    }
    g.tube([side*7.75,groundHeight(side*7.75,z)+3.7,z-1.72],[side*7.75,groundHeight(side*7.75,z)+3.7,z+1.72],.15,.15,timber,7,8);
    for(const dz of [-.29,.29])for(let j=0;j<8;j++){
      const a=side*(3.1+j*.65),b=a+side*.65;
      g.tube([a,groundHeight(a,z+dz)+.056,z+dz],[b,groundHeight(b,z+dz)+.056,z+dz],.029,.029,metal,1,7);
      if(dz>0)g.plate(a,groundHeight(a,z)+.026,z,.15,.044,.89,timber,7,.017);
    }
    const back=side*10.64,base=groundHeight(back,z+.83);
    g.plate(back,base+.38,z+.83,.83,.65,1.10,timber,7,.055);
    g.plate(back,base+.38,z+.26,.70,.14,.04,metal,1,.018);
    shelter(back,z+.83,.83,1.1,.74);
  }
  const y=groundHeight(0,233);
  g.plate(0,y+3.4,233,14.3,7.15,1.08,rock[1],6,.12);
  shelter(0,233,14.3,1.08,7.15);
}

export function buildTerrain(){
  blockers.length=0;
  const terrain=new Mesh(),settlement=new Mesh(),trenches=new Mesh(),mines=new Mesh(),lights=[];
  tile(terrain,-76,-37,152,299,112,251);
  trench(trenches,lights);
  village(settlement,lights);
  mine(mines,lights);
  lamp(trenches,lights,-5.2,groundHeight(-5.2,10.8),10.8,3.7,1.9);
  return {meshes:{terrain,settlement,trenches,mines},lights,
    scenery:[{mesh:"trenches",min:10,max:56},{mesh:"settlement",min:68,max:116},{mesh:"mines",min:132,max:236}]};
}
