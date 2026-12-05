export const clamp=(v,lo,hi)=>Math.min(hi,Math.max(lo,v));
export const mix=(a,b,t)=>a+(b-a)*t;
export const smooth=(a,b,t)=>{const u=clamp((t-a)/(b-a),0,1);return u*u*(3-2*u)};
export const add=(a,b)=>a.map((v,i)=>v+b[i]);
export const sub=(a,b)=>a.map((v,i)=>v-b[i]);
export const mul=(a,k)=>a.map(v=>v*k);
export const dot=(a,b)=>a.reduce((s,v,i)=>s+v*b[i],0);
export const cross=(a,b)=>[a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]];
export const unit=a=>mul(a,1/(Math.hypot(...a)||1));
export const local=(pose,p)=>add(pose.at,apply(pose.axes,p));
export const apply=(m,p)=>[m[0]*p[0]+m[3]*p[1]+m[6]*p[2],m[1]*p[0]+m[4]*p[1]+m[7]*p[2],m[2]*p[0]+m[5]*p[1]+m[8]*p[2]];
export const identity=[1,0,0,0,1,0,0,0,1];
export function axes(yaw,pitch=0,roll=0){
  const c=Math.cos(yaw),s=Math.sin(yaw),p=Math.sin(pitch),q=Math.cos(pitch);
  const right=[c,0,-s],forward=[s*q,p,c*q],up=cross(forward,right);
  return [...add(mul(right,Math.cos(roll)),mul(up,Math.sin(roll))),
    ...sub(mul(up,Math.cos(roll)),mul(right,Math.sin(roll))),...forward];
}
export function segment(a,b,across){
  const d=sub(b,a),z=unit(d),x=unit(sub(across,mul(z,dot(across,z)))),y=cross(z,x);
  return {at:a,axes:[...x,...y,...d]};
}

const color=hex=>[0,2,4].map(i=>parseInt(hex.slice(i,i+2),16)/255);
const coat=color("8d9faa"),upper=color("b0bcc2"),rim=color("657986"),steel=color("4b616c"),black=color("262f36"),rubber=color("172229");
const zinc=color("9caeb3"),bronze=color("9e6940"),accent=color("c48449"),white=color("d8e3e8"),cyan=color("7dc9db"),red=color("fa8360");

export class Mesh{
  constructor(){this.data=[]}
  face(p,c,m=0,normals=null,wear=0){
    const n=unit(cross(sub(p[1],p[0]),sub(p[2],p[0])));
    for(let i=1;i<p.length-1;i++)for(const k of [0,i,i+1])this.data.push(...p[k],...(normals?.[k]||n),...c,m,wear);
  }
  loft(rings,colors,kind=0){
    const skin=(i)=>Array.isArray(colors[0])?colors[i%colors.length]:colors;
    this.face(rings[0].slice().reverse(),skin(1),kind,null,.55);
    this.face(rings.at(-1),skin(0),kind,null,.45);
    const n=rings[0].length;
    for(let r=1;r<rings.length;r++)for(let i=0;i<n;i++){
      const j=(i+1)%n,a=rings[r-1],b=rings[r];
      this.face([a[i],a[j],b[j],b[i]],skin(i+r),kind,null,n===8&&i%2===0?.56:.18);
    }
  }
  plate(x,y,z,w,h,d,c,kind=0,bevel=.10){
    const ring=(e,s)=>chamfer(w*s,d*s,bevel*s).map(([a,b])=>[x+a,y+e,z+b]).reverse();
    this.loft([ring(-h*.5,.91),ring(-h*.5+Math.min(h*.22,.035),1),ring(h*.5-Math.min(h*.3,.042),1),ring(h*.5,.91)],c,kind);
  }
  tube(a,b,r0,r1,color,kind=1,count=14){
    const d=unit(sub(b,a)),up=Math.abs(d[1])>.85?[1,0,0]:[0,1,0],u=unit(cross(up,d)),v=cross(d,u);
    const ns=Array.from({length:count},(_,i)=>add(mul(u,Math.cos(i*Math.PI*2/count)),mul(v,Math.sin(i*Math.PI*2/count))));
    const from=ns.map(n=>add(a,mul(n,r0))),to=ns.map(n=>add(b,mul(n,r1)));
    this.face(from.slice().reverse(),color,kind);this.face(to,color,kind);
    for(let i=0;i<count;i++){const j=(i+1)%count;this.face([from[i],from[j],to[j],to[i]],color,kind,[ns[i],ns[j],ns[j],ns[i]],.16)}
  }
}
function chamfer(w,d,b){
  const x=w/2,z=d/2,r=Math.min(b,x*.85,z*.85);
  return [[-x+r,-z],[x-r,-z],[x,-z+r],[x,z-r],[x-r,z],[-x+r,z],[-x,z-r],[-x,-z+r]];
}
function hull(g,rings,colors){
  g.loft(rings.map(([y,w,d,z,b])=>chamfer(w,d,b).map(([x,t])=>[x,y,t+z]).reverse()),colors);
}
function barrelY(g,x,y,z,r,c){
  g.tube([x,y-.035,z],[x,y+.011,z],r,r*.88,c,1,8);
  g.tube([x,y+.01,z],[x,y+.016,z],r*.40,r*.40,black,2,6);
}

export function buildMachine(){
  const body=new Mesh(),lens=new Mesh(),foot=new Mesh(),thigh=new Mesh(),shin=new Mesh(),hub=new Mesh(),shock=new Mesh(),rod=new Mesh(),cockpit=new Mesh();
  hull(body,[[-.44,1.36,2.42,-.04,.42],[-.30,2.14,3.23,.05,.53],[-.06,2.65,3.41,.02,.68],[.14,2.42,3.53,.08,.68],[.40,1.84,3.0,-.02,.57],[.57,1.36,2.07,-.12,.42]],[coat,rim,upper,steel]);
  hull(body,[[.47,1.34,1.74,-.20,.38],[.65,1.24,1.51,-.23,.4],[.73,.82,1.29,-.27,.31]],[upper,coat,rim]);
  hull(body,[[-.43,1.15,2.03,-.10,.25],[-.57,.95,1.62,-.18,.24]],[black,steel,rim]);
  for(const s of [-1,1]){
    const x=s*.73;
    body.plate(x,.30,-.54,.37,.22,1.51,coat,0,.16);
    body.plate(x,.421,-.72,.19,.026,1.08,black,2,.05);
    for(let i=0;i<9;i++)body.plate(x,.445,-1.16+i*.103,.21,.036,.041,i%3?steel:zinc,1,.017);
    for(const z of [-1.03,1.01]){
      body.tube([s*.86,-.11,z],[s*1.18,-.11,z],.27,.238,black,1,18);
      body.tube([s*1.12,-.11,z],[s*1.31,-.11,z],.198,.157,rim,1,16);
      body.plate(s*.947,.246,z,.46,.21,.66,z>0?upper:coat,0,.17);
      barrelY(body,s*.98,.355,z-.15,.037,zinc);
      barrelY(body,s*.98,.355,z+.14,.037,zinc);
    }
    body.tube([s*.42,-.29,-1.33],[s*.42,-.29,-1.61],.14,.17,black,1);
    body.tube([s*.42,-.29,-1.61],[s*.42,-.29,-1.64],.127,.127,bronze,1);
    for(let i=0;i<4;i++)body.plate(s*1.14,-.13,-.57+i*.29,.105,.084,.19,i===0?accent:steel,1,.02);
    body.plate(s*.82,-.09,1.47,.34,.21,.42,black,1,.10);
    body.tube([s*.82,-.09,1.55],[s*.82,-.09,1.68],.108,.102,steel,1,20);
    lens.tube([s*.82,-.09,1.672],[s*.82,-.09,1.693],.085,.078,white,3,20);
    lens.tube([s*.82,-.027,-1.57],[s*.82,-.027,-1.61],.043,.04,red,4,12);
    body.plate(s*.41,.56,.46,.16,.032,.42,accent,0,.017);
    body.plate(s*1.212,-.093,.12,.28,.18,.73,black,2,.11);
    for(let i=0;i<6;i++)body.tube([s*1.294,-.082,-.16+i*.105],[s*1.336,-.082,-.16+i*.105],.024,.019,rim,1,7);
    body.plate(s*1.125,-.232,.45,.208,.034,.82,zinc,1,.073);
    for(const z of [-.46,.78]) body.tube([s*1.186,-.24,z],[s*1.223,-.24,z],.038,.033,zinc,1,8);
    body.tube([s*.23,-.44,-.53],[s*.43,-.50,1.19],.046,.041,bronze,1,12);
    body.plate(s*.56,.186,-1.57,.25,.11,.11,black,1,.028);
    lens.plate(s*.56,.184,-1.631,.18,.037,.014,red,4,.008);
  }
  body.plate(0,.133,1.80,.94,.17,.18,black,2,.06);
  lens.plate(0,.135,1.895,.78,.067,.021,cyan,4,.018);
  for(let i=-2;i<=2;i++)body.plate(i*.147,.144,1.908,.017,.10,.035,steel,1,.003);
  body.plate(0,.703,-.52,.61,.043,.65,black,2,.095);
  body.plate(0,.731,-.52,.32,.028,.38,steel,1,.044);
  body.tube([-.31,.58,-1.04],[-.44,1.08,-1.23],.048,.023,black,1,9);
  body.tube([-.44,1.08,-1.23],[-.47,1.21,-1.27],.024,.016,accent,0,8);
  body.tube([.30,.58,-1.11],[.41,.91,-1.25],.036,.015,steel,1,8);
  for(const x of [-.24,.24])for(const z of [-.76,-.27])barrelY(body,x,.73,z,.026,zinc);

  for(const [g,w,h,c] of [[thigh,.38,.29,coat],[shin,.30,.26,upper]]){
    const profile=[[.035,.68],[.115,1],[.28,.94],[.71,.74],[.94,.48],[.985,.33]];
    g.loft(profile.map(([z,s])=>chamfer(w*s,h*s,.084*s).map(([x,y])=>[x,y,z])),[c,rim,steel,c,upper]);
    g.plate(0,h*.37,.28,w*.75,.065,.37,c,0,.08);
    g.plate(0,h*.45,.21,w*.54,.039,.091,g===shin?accent:zinc,1,.018);
    g.tube([-.109,-.075,.12],[-.076,-.067,.91],.050,.032,black,1,12);
    g.tube([.108,-.078,.20],[.078,-.080,.87],.043,.033,bronze,1,12);
    for(const x of [-.10,.10])for(const z of [.13,.42])barrelY(g,x,h*.43,z,.019,zinc);
  }
  hub.tube([-.158,0,0],[.16,0,0],.157,.157,black,1,18);
  for(const s of [-1,1]){
    hub.tube([s*.138,0,0],[s*.182,0,0],.136,.131,rim,1,16);
    hub.tube([s*.183,0,0],[s*.201,0,0],.078,.059,zinc,1,12);
    for(let i=0;i<6;i++){
      const k=i*Math.PI/3,y=Math.cos(k)*.102,z=Math.sin(k)*.102;
      hub.tube([s*.179,y,z],[s*.191,y,z],.016,.014,black,1,6);
    }
  }
  shock.tube([0,0,0],[0,0,1],.067,.067,steel,1,14);
  for(const z of [.09,.25,.80,.95])shock.tube([0,0,z-.055],[0,0,z+.055],.083,.083,black,1,12);
  rod.tube([0,0,0],[0,0,1],.034,.034,zinc,1,12);

  foot.plate(0,.056,.015,.49,.095,.55,black,2,.12);
  foot.plate(0,.124,-.015,.43,.090,.45,steel,1,.11);
  foot.plate(0,.185,-.06,.31,.124,.28,rim,0,.08);
  foot.tube([-.139,.215,-.064],[.139,.215,-.064],.11,.11,black,1,12);
  for(const x of [-.14,.14]) {
    foot.plate(x,.064,.248,.148,.104,.28,zinc,1,.067);
    foot.plate(x,.041,-.16,.14,.072,.23,black,2,.046);
    for(let j=0;j<3;j++)foot.plate(x,.112,.175+j*.054,.122,.034,.022,rim,1,.009);
  }

  hull(cockpit,[[-.65,2.14,2.40,.59,.4],[-.38,1.86,2.45,.66,.4],[-.29,1.37,2.32,.69,.35]],[black,steel,coat]);
  for(const s of [-1,1]){
    cockpit.tube([s*.42,-.52,1.08],[s*.59,-.22,1.52],.09,.061,steel,1,12);
    cockpit.plate(s*.55,-.22,1.46,.20,.07,.37,accent,0,.048);
  }
  cockpit.plate(0,-.296,1.51,.61,.062,.26,black,2,.036);
  cockpit.plate(0,-.307,1.77,1.10,.087,.25,steel,1,.11);
  for(const s of [-1,1]){
    cockpit.tube([s*.53,-.48,.90],[s*.67,-.32,1.69],.048,.040,zinc,1,13);
    for(let j=0;j<5;j++)cockpit.plate(s*.665,-.347,1.23+j*.098,.092,.029,.043,black,1,.02);
  }
  for(let i=0;i<5;i++)cockpit.plate(-.207+i*.104,-.258,1.51,.041,.024,.065,i===4?accent:cyan,4,.008);

  return {body,lens,thigh,shin,hub,shock,rod,foot,cockpit};
}
