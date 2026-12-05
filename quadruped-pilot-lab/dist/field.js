import {add,mul,cross,unit,identity} from "./machine.js";

const moon=unit([-.42,.68,.54]);
const lightForward=mul(moon,-1),lightRight=unit(cross([0,1,0],lightForward)),lightUp=cross(lightForward,lightRight);
const lightingAxes=new Float32Array([lightRight[0],lightUp[0],lightForward[0],lightRight[1],lightUp[1],lightForward[1],lightRight[2],lightUp[2],lightForward[2]]);
const vertex=`#version 300 es
precision highp float;
layout(location=0) in vec3 position;
layout(location=1) in vec3 normal;
layout(location=2) in vec3 pigment;
layout(location=3) in vec2 finish;
uniform vec3 eye,translation;
uniform mat3 basis,camera;
uniform vec2 lens;
out vec3 P,N,paint,objectPoint;
out vec2 material;
void main(){
  P=basis*position+translation;
  N=normalize(transpose(inverse(basis))*normal);
  paint=pigment;objectPoint=position;material=finish;
  vec3 v=transpose(camera)*(P-eye);
  gl_Position=vec4(v.xy*lens,v.z*1.00032-.12,v.z);
}`;
const depthVertex=`#version 300 es
precision highp float;
layout(location=0) in vec3 position;
uniform vec3 translation,shadowCenter;
uniform mat3 basis,shadowAxes;
void main(){
  vec3 w=shadowAxes*(basis*position+translation-shadowCenter);
  gl_Position=vec4(w.xy/10.5,w.z/18.,1.);
}`;
const fullscreen=`#version 300 es
out vec2 uv;
void main(){uv=vec2((gl_VertexID<<1)&2,gl_VertexID&2)*2.-1.;gl_Position=vec4(uv,.9999,1.);}
`;
const noise=`
float hash(vec2 p){vec3 q=fract(p.xyx*.1031);q+=dot(q,q.yzx+33.33);return fract((q.x+q.y)*q.z);}
float noise(vec2 s){vec2 f=fract(s),i=floor(s);f=f*f*(3.-2.*f);return mix(mix(hash(i),hash(i+vec2(1,0)),f.x),mix(hash(i+vec2(0,1)),hash(i+1.),f.x),f.y);}
vec3 tone(vec3 c){c=1.-exp(-c*1.05);return pow(clamp(c,0.,1.),vec3(.73));}
`;
const sky=`#version 300 es
precision highp float;
in vec2 uv;out vec4 outColor;
uniform mat3 camera;
uniform vec2 lens;
uniform vec3 eye;
uniform vec3 moon;
uniform float clock;
${noise}
void main(){
  vec3 ray=normalize(camera*vec3(uv/lens,1.));
  float horizon=exp(-abs(ray.y)*10.);
  vec3 c=mix(vec3(.011,.020,.044),vec3(.069,.102,.154),horizon);
  vec2 plane=ray.xz/(.31+max(0.,ray.y));
  float mist=noise(plane*2.1+vec2(clock*.009,0.))*.60+noise(plane*5.3)*.28+noise(plane*12.3)*.12;
  c+=vec3(.027,.038,.061)*smoothstep(.39,.77,mist)*smoothstep(-.05,.29,ray.y);
  float halo=pow(max(0.,dot(ray,moon)),32.);
  c+=vec3(.11,.16,.22)*halo;
  outColor=vec4(tone(c),1.);
}`;
const fragment=`#version 300 es
precision highp float;
uniform vec3 eye,moon,shadowCenter,beamDir,beamA,beamB;
uniform vec3 feet[4];
uniform vec4 siteLights[8];
uniform vec4 tracks[24];
uniform mat3 shadowAxes;
uniform sampler2D shadowMap;
uniform float lamps;
in vec3 P,N,paint,objectPoint;
in vec2 material;
out vec4 outColor;
${noise}
float sunShadow(vec3 p,vec3 n){
  vec3 q=shadowAxes*(p-shadowCenter)/vec3(21.,21.,36.)+.5;
  if(any(lessThan(q.xy,vec2(.002)))||any(greaterThan(q.xy,vec2(.998))))return 1.;
  float shade=0.;
  float bias=.00085+.0011*(1.-max(0.,dot(moon,n)));
  for(int i=-1;i<=1;i++)for(int j=-1;j<=1;j++){
    float z=texture(shadowMap,q.xy+vec2(i,j)*.00156).r;
    shade+=step(q.z-bias,z);
  }
  return shade*.111111;
}
float headlight(vec3 src,vec3 p,vec3 n){
  vec3 dir=p-src;
  float d=dot(dir,dir),cone=dot(normalize(dir),beamDir);
  return smoothstep(.925,.985,cone)*(max(0.,dot(n,-normalize(dir)))*.87+.13)*6.0/(1.+d*.16);
}
void main(){
  float kind=floor(material.x+.5);
  vec3 n=normalize(N),view=normalize(eye-P),halfway=normalize(moon+view);
  float nearDetail=1.-smoothstep(12.,48.,distance(eye,P));
  float key=max(0.,dot(n,moon)),facing=max(0.,dot(n,view));
  float shadow=sunShadow(P,n);
  vec3 base=paint,lit;
  float points=lamps*(headlight(beamA,P,n)+headlight(beamB,P,n));
  float cave=smoothstep(145.,156.,P.z)*(1.-smoothstep(230.,234.,P.z))*(1.-smoothstep(6.3,10.5,abs(P.x)));
  float ambient=1.-cave*.75;
  float localLight=0.;
  for(int i=0;i<8;i++){
    vec4 l=siteLights[i];
    vec3 d=l.xyz-P;
    float r=dot(d,d);
    if(l.w>0.&&r<275.)localLight+=l.w*(.21+.79*max(0.,dot(n,normalize(d+vec3(.0001)))))/(1.+r*.42)*(1.-smoothstep(153.,272.,r));
  }
  vec3 lightColor=vec3(1.,.64,.37)*localLight;
  if(kind>4.5&&kind<5.5){
    vec2 uv=P.xz;
    float accum=noise(uv*.39)*.7+noise(vec2(uv.x*.63,uv.y*.17))*.30;
    float drift=noise(vec2(uv.x*.98+uv.y*.69,uv.y*.25))*nearDetail;
    float crystal=noise(uv*73.);
    float pressure=0.;
    if(distance(P.xz,shadowCenter.xz)<13.)for(int i=0;i<24;i++){
      vec4 t=tracks[i];vec2 d=uv-t.xy;
      if(t.w<.01||dot(d,d)>.25)continue;
      float c=cos(t.z),s=sin(t.z);
      vec2 foot=vec2(dot(d,vec2(c,-s)),dot(d,vec2(s,c)));
      float border=(foot.x/.23)*(foot.x/.23)+(foot.y/.27)*(foot.y/.27);
      pressure=max(pressure,(1.-smoothstep(.71,1.04,border))*t.w);
    }
    float contact=0.;
    for(int i=0;i<4;i++){
      vec3 d=P-feet[i];
      contact=max(contact,exp(-dot(d.xz,d.xz)*4.2)*max(0.,1.-abs(d.y)*2.6));
    }
    float under=exp(-dot((P-shadowCenter).xz,(P-shadowCenter).xz)*.16)*max(.06,1.-max(0.,shadowCenter.y-2.)*.36);
    vec3 snow=mix(vec3(.31,.39,.49),vec3(.54,.62,.70),accum)+vec3(drift*.037);
    float route=(1.-smoothstep(3.7,5.2,abs(P.x)))*smoothstep(10.,20.,P.z);
    float ruts=(1.-smoothstep(.21,.40,abs(abs(P.x)-1.85)))*route;
    snow*=1.-pressure*.31+((crystal-.5)*.14)*nearDetail-route*.07-ruts*.075;
    snow=mix(snow,vec3(.21,.23,.25)*(1.+drift*.25),cave*.61);
    float iceLine=smoothstep(.74,.90,noise(uv*1.2+crystal*.07))*route*cave;
    snow+=vec3(.057,.064,.066)*iceLine;
    lit=snow*(vec3(.17,.23,.32)+vec3(.30,.40,.55)*shadow*.49)*(1.-contact*.43-under*.23);
    lit*=ambient;
    lit+=snow*(points*vec3(.93,.88,.65)*.85+lightColor);
    lit+=vec3(.22,.37,.53)*pow(smoothstep(.78,.98,crystal),7.)*nearDetail*key*.16;
  }else{
    vec2 uv=abs(n.y)>.56?objectPoint.xz:abs(n.z)>.59?objectPoint.xy:objectPoint.zy;
    float grain=noise(uv*117.);
    float scratches=smoothstep(.75,.94,noise(vec2(uv.x*226.,uv.y*6.2))) * smoothstep(.38,.78,noise(uv*17.));
    float chipped=step(.81,noise(uv*82.))*material.y;
    if(kind<.5)base=mix(base*(.84+noise(uv*12.)*.21),vec3(.32,.40,.45),chipped*.90+scratches*.17)*(.94+grain*.12);
    else if(kind<1.5)base*=.83+grain*.18+scratches*.18;
    else if(kind<2.5)base*=.88+grain*.24;
    float r=kind<.5?.34:kind<1.5?.66:.10;
    float rim=pow(1.-facing,3.);
    float spec=pow(max(0.,dot(n,halfway)),kind<1.5?46.:13.)*r;
    lit=base*(vec3(.18,.26,.36)+vec3(.88,.98,1.16)*key*.69*(.28+.72*shadow));
    lit+=vec3(.37,.57,.79)*rim*r*.34+spec*shadow*vec3(.89,.98,1.15)+base*points*.54;
    if(kind>5.5){
      float coarse=noise(P.xz*.61+P.y*.48)*.66+noise(uv*5.3)*.34;
      float striation=noise(vec2(uv.x*3.4+uv.y*1.52,uv.y*17.7));
      float textureScale=kind<6.5?(.73+coarse*.52+grain*.073):(.72+striation*.22+coarse*.24);
      lit=base*textureScale*(vec3(.21,.25,.31)+vec3(.58,.65,.74)*key*(.38+.62*shadow));
    }
    lit=lit*ambient+base*(lightColor+points*.48);
    if(kind>2.5&&kind<3.5)lit+=base*mix(.012,1.90,lamps);
    if(kind>3.5&&kind<4.5)lit+=base*.87;
  }
  float dist=distance(eye,P);
  float fog=1.-exp(-dist*mix(.009,.019,smoothstep(0.,210.,dist)));
  vec3 haze=mix(vec3(.071,.106,.160),vec3(.017,.023,.033),cave*.88);
  outColor=vec4(tone(mix(lit,haze,fog)),1.);
}`;
const flakeVertex=`#version 300 es
precision highp float;
uniform float clock,scale,lamps;
uniform vec3 eye,beamA,beamDir;
uniform mat3 camera;
uniform vec2 lens;
out float opacity;
out float warm;
float f(float w){return fract(sin(w*57.691)*43758.55);}
void main(){
  float i=float(gl_VertexID)+.72;
  vec3 p=vec3(mod(f(i)*43.+clock*.65-eye.x+21.5,43.)-21.5+eye.x,
      mod(f(i+6.9)*15.-clock*mix(.44,1.28,f(i+.27)),15.),
      mod(f(i+11.2)*43.+clock*.27-eye.z+21.5,43.)-21.5+eye.z);
  p.x+=sin(i+clock*.78)*.18;
  vec3 v=transpose(camera)*(p-eye);
  gl_Position=vec4(v.xy*lens,v.z*1.00032-.12,v.z);
  gl_PointSize=clamp(scale*mix(3.5,21.,f(i+.19))/(max(.4,v.z)+.5),1.,6.0);
  float roof=smoothstep(145.,153.,p.z)*(1.-smoothstep(231.,235.,p.z))*(1.-smoothstep(6.4,11.,abs(p.x)));
  opacity=(1.-roof)*clamp(v.z*.65,0.,1.)*(1.-smoothstep(14.,33.,v.z))*mix(.32,.90,f(i+.71));
  vec3 ray=p-beamA;
  warm=lamps*smoothstep(.90,.982,dot(normalize(ray),beamDir))*(1.-smoothstep(4.,17.,length(ray)));
}`;
const flakeFragment=`#version 300 es
precision highp float;
in float opacity,warm;
out vec4 outColor;
void main(){vec2 p=gl_PointCoord-.5;float a=1.-smoothstep(.12,.49,length(p));
outColor=vec4(mix(vec3(.70,.82,.94),vec3(1.,.89,.64),warm),opacity*a);}
`;

function program(gl,vs,fs){
  const p=gl.createProgram();
  for(const [type,src] of [[gl.VERTEX_SHADER,vs],[gl.FRAGMENT_SHADER,fs]]){
    const sh=gl.createShader(type);
    gl.shaderSource(sh,src);gl.compileShader(sh);
    if(!gl.getShaderParameter(sh,gl.COMPILE_STATUS))throw new Error(gl.getShaderInfoLog(sh));
    gl.attachShader(p,sh);gl.deleteShader(sh);
  }
  gl.linkProgram(p);
  if(!gl.getProgramParameter(p,gl.LINK_STATUS))throw new Error(gl.getProgramInfoLog(p));
  const uniforms={};
  for(let i=0;i<gl.getProgramParameter(p,gl.ACTIVE_UNIFORMS);i++){
    const {name}=gl.getActiveUniform(p,i);uniforms[name.replace(/\[0\]$/,"")]=gl.getUniformLocation(p,name);
  }
  return {id:p,u:uniforms};
}

function meshBuffer(gl,data){
  const vao=gl.createVertexArray(),vbo=gl.createBuffer();
  gl.bindVertexArray(vao);gl.bindBuffer(gl.ARRAY_BUFFER,vbo);
  gl.bufferData(gl.ARRAY_BUFFER,new Float32Array(data),gl.STATIC_DRAW);
  const sizes=[3,3,3,2],offsets=[0,3,6,9];
  for(let i=0;i<sizes.length;i++){
    gl.enableVertexAttribArray(i);gl.vertexAttribPointer(i,sizes[i],gl.FLOAT,false,44,offsets[i]*4);
  }
  return {vao,count:data.length/11};
}

export function createField(canvas,models,world){
  const gl=canvas.getContext("webgl2",{alpha:false,antialias:true,powerPreference:"high-performance"});
  if(!gl)throw new Error("WebGL 2 is unavailable");
  const scene=program(gl,vertex,fragment),depth=program(gl,depthVertex,"#version 300 es\nvoid main(){}");
  const background=program(gl,fullscreen,sky),weather=program(gl,flakeVertex,flakeFragment);
  const empty=gl.createVertexArray();
  const buffers=Object.fromEntries(Object.entries({...models,...world.meshes}).map(([k,v])=>[k,meshBuffer(gl,v.data)]));
  const floor=[];
  for(const [x,z] of [[-360,-360],[-360,360],[360,360],[-360,-360],[360,360],[360,-360]])floor.push(x,-3.32,z,0,1,0,1,1,1,5,0);
  buffers.floor=meshBuffer(gl,floor);

  const size=1024,depthTexture=gl.createTexture(),depthTarget=gl.createFramebuffer();
  gl.bindTexture(gl.TEXTURE_2D,depthTexture);
  gl.texImage2D(gl.TEXTURE_2D,0,gl.DEPTH_COMPONENT24,size,size,0,gl.DEPTH_COMPONENT,gl.UNSIGNED_INT,null);
  for(const [key,val] of [[gl.TEXTURE_MIN_FILTER,gl.NEAREST],[gl.TEXTURE_MAG_FILTER,gl.NEAREST],[gl.TEXTURE_WRAP_S,gl.CLAMP_TO_EDGE],[gl.TEXTURE_WRAP_T,gl.CLAMP_TO_EDGE]])gl.texParameteri(gl.TEXTURE_2D,key,val);
  gl.bindFramebuffer(gl.FRAMEBUFFER,depthTarget);
  gl.framebufferTexture2D(gl.FRAMEBUFFER,gl.DEPTH_ATTACHMENT,gl.TEXTURE_2D,depthTexture,0);
  gl.drawBuffers([gl.NONE]);gl.readBuffer(gl.NONE);
  if(gl.checkFramebufferStatus(gl.FRAMEBUFFER)!==gl.FRAMEBUFFER_COMPLETE)throw new Error("Shadow framebuffer is unavailable");
  gl.bindFramebuffer(gl.FRAMEBUFFER,null);
  const footprints=new Float32Array(96),pointLights=new Float32Array(32);

  function render(cam,poses,body,points,tracks,clock,first,lamps){
    const aspect=canvas.width/canvas.height,lens=[1/(cam.fov*aspect),1/cam.fov];
    const focus=body.at,beamDir=unit(add(body.axes.slice(6),mul(body.axes.slice(3,6),-.24)));
    const beamA=add(add(focus,mul(body.axes.slice(0,3),-.82)),[0,-.14,0]);
    const beamB=add(add(focus,mul(body.axes.slice(0,3),.82)),[0,-.14,0]);
    const sourceA=add(beamA,mul(body.axes.slice(6),1.69)),sourceB=add(beamB,mul(body.axes.slice(6),1.69));
    const pass=(p)=>{gl.useProgram(p.id);return p.u};
    const bind=(key)=>{const m=buffers[key];gl.bindVertexArray(m.vao);gl.drawArrays(gl.TRIANGLES,0,m.count)};
    const draw=(u,instance)=>{gl.uniform3fv(u.translation,instance.at);gl.uniformMatrix3fv(u.basis,false,instance.axes);bind(instance.mesh)};
    gl.enable(gl.DEPTH_TEST);gl.depthMask(true);gl.disable(gl.BLEND);
    gl.bindFramebuffer(gl.FRAMEBUFFER,depthTarget);gl.viewport(0,0,size,size);gl.clear(gl.DEPTH_BUFFER_BIT);
    let u=pass(depth);
    gl.uniform3fv(u.shadowCenter,focus);gl.uniformMatrix3fv(u.shadowAxes,false,lightingAxes);
    for(const m of poses)draw(u,m);
    const stationary={at:[0,0,0],axes:identity};
    draw(u,{...stationary,mesh:"terrain"});
    for(const o of world.scenery)if(focus[2]>o.min-15&&focus[2]<o.max+15)draw(u,{...stationary,mesh:o.mesh});

    gl.bindFramebuffer(gl.FRAMEBUFFER,null);gl.viewport(0,0,canvas.width,canvas.height);
    gl.clear(gl.DEPTH_BUFFER_BIT);
    gl.disable(gl.DEPTH_TEST);
    u=pass(background);
    gl.uniformMatrix3fv(u.camera,false,cam.axes);gl.uniform2fv(u.lens,lens);gl.uniform3fv(u.moon,moon);gl.uniform1f(u.clock,clock);
    gl.bindVertexArray(empty);gl.drawArrays(gl.TRIANGLES,0,3);

    gl.enable(gl.DEPTH_TEST);
    u=pass(scene);
    gl.uniformMatrix3fv(u.camera,false,cam.axes);gl.uniform2fv(u.lens,lens);gl.uniform3fv(u.eye,cam.eye);
    gl.uniform3fv(u.moon,moon);gl.uniform3fv(u.shadowCenter,focus);gl.uniformMatrix3fv(u.shadowAxes,false,lightingAxes);
    gl.uniform3fv(u.beamDir,beamDir);gl.uniform3fv(u.beamA,sourceA);gl.uniform3fv(u.beamB,sourceB);gl.uniform1f(u.lamps,Number(lamps));
    gl.activeTexture(gl.TEXTURE0);gl.bindTexture(gl.TEXTURE_2D,depthTexture);gl.uniform1i(u.shadowMap,0);
    gl.uniform3fv(u.feet,points.flat());
    pointLights.fill(0);
    world.lights.map(l=>({l,d:(l[0]-cam.eye[0])**2+(l[1]-cam.eye[1])**2+(l[2]-cam.eye[2])**2}))
      .filter(o=>o.d<980).sort((a,b)=>a.d-b.d).slice(0,8).forEach(({l},i)=>pointLights.set(l,i*4));
    gl.uniform4fv(u.siteLights,pointLights);
    footprints.fill(0);
    tracks.forEach((t,i)=>footprints.set([t.x,t.z,t.yaw,Math.min(1,(t.expires-clock)*.48)],i*4));
    gl.uniform4fv(u.tracks,footprints);
    draw(u,{mesh:"floor",at:[focus[0],0,focus[2]],axes:identity});
    draw(u,{...stationary,mesh:"terrain"});
    for(const o of world.scenery)draw(u,{...stationary,mesh:o.mesh});
    for(const m of poses)if(!first||m.mesh!=="body"&&m.mesh!=="lens")draw(u,m);
    if(first)draw(u,{mesh:"cockpit",at:focus,axes:body.axes});

    gl.enable(gl.BLEND);gl.blendFunc(gl.SRC_ALPHA,gl.ONE_MINUS_SRC_ALPHA);gl.depthMask(false);
    u=pass(weather);
    gl.uniform3fv(u.eye,cam.eye);gl.uniformMatrix3fv(u.camera,false,cam.axes);gl.uniform2fv(u.lens,lens);
    gl.uniform1f(u.clock,clock);gl.uniform1f(u.scale,canvas.height/800);gl.uniform1f(u.lamps,Number(lamps));
    gl.uniform3fv(u.beamA,sourceA);gl.uniform3fv(u.beamDir,beamDir);
    gl.bindVertexArray(empty);gl.drawArrays(gl.POINTS,0,1600);
    gl.depthMask(true);
  }
  return {render};
}
