export function mechAudio(){
  let context,master,motor,servo,servoGain,motorGain,noise,alive=true,enabled=true;
  function start(){
    if(!context){
      const Audio=window.AudioContext||window.webkitAudioContext;
      if(!Audio)return;
      context=new Audio();
      master=context.createGain();
      const compressor=context.createDynamicsCompressor();master.connect(compressor).connect(context.destination);
      motor=context.createOscillator();motor.type="triangle";motor.frequency.value=32;
      const low=context.createBiquadFilter();low.type="lowpass";low.frequency.value=109;
      motorGain=context.createGain();motorGain.gain.value=.012;motor.connect(low).connect(motorGain).connect(master);motor.start();
      servo=context.createOscillator();servo.type="triangle";servo.frequency.value=112;
      servoGain=context.createGain();servoGain.gain.value=.0;
      servo.connect(servoGain).connect(master);servo.start();
      const rate=context.sampleRate;noise=context.createBuffer(1,Math.round(rate*.65),rate);
      const data=noise.getChannelData(0);
      for(let i=0;i<data.length;i++)data[i]=Math.random()*2-1;
    }
    context.resume().catch(()=>{});
    volume();
  }
  function volume(){
    if(context)master.gain.setTargetAtTime(enabled&&alive?.72:0,context.currentTime,.045);
  }
  function sustain(speed,power,step){
    if(!context)return;
    const t=context.currentTime;
    motor.frequency.setTargetAtTime(29+speed*5+power*11,t,.075);
    motorGain.gain.setTargetAtTime(.024+speed*.009+power*.026,t,.065);
    servo.frequency.setTargetAtTime(88+speed*12+power*48,t,.042);
    servoGain.gain.setTargetAtTime(Math.min(.055,speed*.0027+step*.011),t,.048);
  }
  function hit(kind,strength,side){
    if(!context||!enabled||!alive)return;
    const t=context.currentTime,duration=kind==="land"?.47:kind==="takeoff"?.36:.22;
    const osc=context.createOscillator(),thud=context.createGain();
    osc.type=kind==="takeoff"?"triangle":"sine";
    osc.frequency.setValueAtTime(kind==="land"?85:kind==="takeoff"?62:114,t);
    osc.frequency.exponentialRampToValueAtTime(kind==="takeoff"?157:34,t+duration*.65);
    thud.gain.setValueAtTime(.001,t);thud.gain.linearRampToValueAtTime(strength*(kind==="land"?.55:.25),t+.016);
    thud.gain.exponentialRampToValueAtTime(.001,t+duration);
    osc.connect(thud).connect(master);osc.start(t);osc.stop(t+duration+.015);
    const burst=context.createBufferSource(),filter=context.createBiquadFilter(),air=context.createGain();
    burst.buffer=noise;filter.type="bandpass";
    filter.frequency.setValueAtTime(kind==="foot"?970:kind==="takeoff"?715:410,t);
    filter.frequency.exponentialRampToValueAtTime(180,t+duration*.72);
    filter.Q.value=kind==="foot"?1.3:.72;
    air.gain.setValueAtTime(strength*.36,t);air.gain.exponentialRampToValueAtTime(.001,t+duration);
    burst.connect(filter).connect(air);
    if(context.createStereoPanner){
      const pan=context.createStereoPanner();pan.pan.value=side*.48;
      air.connect(pan).connect(master);
    }else air.connect(master);
    burst.start(t);burst.stop(t+duration);
  }
  return {start,sustain,hit,active(value){alive=value;volume()},toggle(){enabled=!enabled;volume();return enabled}};
}
