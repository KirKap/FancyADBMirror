// Windows: node render.mjs [--svg-only]
import {writeFileSync, mkdtempSync, rmSync} from 'node:fs';
import {spawn} from 'node:child_process';
import {join} from 'node:path';
import {tmpdir} from 'node:os';
import {fileURLToPath} from 'node:url';
import {once} from 'node:events';
process.chdir(fileURLToPath(new URL('.',import.meta.url)));
const palette={
 bg:['F3F6F6','191E20'],paper:['FFFFFF','232A2D'],line:['D6DFDF','404B4E'],
 input:['778687','869698'],ink:['172628','F1F6F5'],muted:['506265','B7C6C7'],
 accent:['006B64','71DED0'],on:['FFFFFF','102A28'],hover:['EDF3F3','2D373A'],
 disabled:['E1EBEA','364447'],sel:['D9EFEB','183F3C'],ok:['216B40','8ED6A6'],
 error:['AD292E','FFAAA6'],warn:['855100','F4C477']
};
const icons={
 shell:'M2 4H18Q19 4 19 5V15Q19 16 18 16H2Q1 16 1 15V5Q1 4 2 4ZM5 7L8 10L5 13M10 13H14',
 star:'M10 1.6L12.6 7L18.6 7.8L14.3 12L15.3 18L10 15.2L4.7 18L5.7 12L1.4 7.8L7.4 7Z',
 tick:'M3 10L8 15L17 5', close:'M5 5L15 15M15 5L5 15',
 error:'M18 10A8 8 0 1 1 2 10A8 8 0 1 1 18 10M10 6V10.5M10 14V14.2',
 wifi:'M1 7Q10 -1 19 7M4 10Q10 4.5 16 10M7 13Q10 10 13 13M10 16V16.3',
 trash:'M3 5H17M8 5V2.5H12V5M5 5L6 17H14L15 5M8.5 8V14M11.5 8V14',
 copy:'M7 7H17V18H7ZM13 4V2H3V13H4',
 history:'M2 9A8 8 0 1 1 4 15M2 4V9H7M10 5V10L13 12',
 stop:'M5 5H15V15H5Z', more:'M3 10h.3M10 10h.3M17 10h.3',
 clock:'M18 10A8 8 0 1 1 2 10A8 8 0 1 1 18 10M10 5V10L13 12',
 arrow:'M3 10H17M11 4L17 10L11 16'
};
const pages=[];
let s,c,en,W,H;
const L=(ru,eng)=>en?eng:ru;
function begin(w,h,dark,english){
 W=w; H=h; en=english;
 c=Object.fromEntries(Object.entries(palette).map(([k,v])=>[k,'#'+v[+dark]]));
 s=`<svg xmlns="http://www.w3.org/2000/svg" width="${W}" height="${H}" viewBox="0 0 ${W} ${H}" lang="${en?'en':'ru'}">
<style>text{font-family:'Segoe UI Variable Text','Segoe UI',sans-serif}.mono{font-family:Consolas,'Cascadia Mono',monospace}</style>\n`;
 box(0,0,w,h,'bg');
}
function end(name,scale=1){
 s+='</svg>\n';writeFileSync(name+'.svg',s);pages.push({name,scale,w:W,h:H,svg:s});
}
function box(x,y,w,h,fill,r=0,border='',n=1){
 const a=border?n/2:0;
 s+=`<rect x="${x+a}" y="${y+a}" width="${w-2*a}" height="${h-2*a}" rx="${r}" fill="${c[fill]||'none'}"${border?` stroke="${c[border]}" stroke-width="${n}"`:''}/>\n`;
}
function text(x,y,t,size=14,col='ink',weight=400,align='start',mono=false){
 s+=`<text x="${x}" y="${y}" font-size="${size}" fill="${c[col]}" font-weight="${weight}" text-anchor="${align}" class="${mono?'mono':'ui'}">${t.replaceAll('&','&amp;').replaceAll('<','&lt;')}</text>\n`;
}
const mono=(x,y,t,col='ink',size=14,weight=400)=>text(x,y,t,size,col,weight,'start',true);
function icon(k,x,y,col='muted',size=18,fill=false){
 s+=`<path transform="translate(${x} ${y}) scale(${size/20})" d="${icons[k]}" fill="${fill?c[col]:'none'}" stroke="${c[col]}" stroke-width="${k==='more'?3:1.7}" stroke-linejoin="round" stroke-linecap="round"/>\n`;
}
const ring=(x,y,w,h)=>box(x-4,y-4,w+8,h+8,'',8,'accent',2);
function card(dark,english){
 begin(600,244,dark,english);
 box(0,0,W,H,'paper',8,'line');
 box(38,33,39,59,'',8,'accent',4);box(50,40,14,4,'accent',2);box(53,80,9,4,'accent',2);
 text(104,59,'Pixel 8',24,'ink',600);
 icon('wifi',102,73,'muted',20);text(128,88,'Wi-Fi');mono(176,88,'192.168.1.24:37851','muted',13);
 icon('tick',454,51,'ok');text(480,66,L('Подключено','Connected'),14,'ok',600);
 box(384,76,24,14,'',3,'muted');box(410,80,2,6,'muted');box(387,79,15,8,'muted',1);
 text(418,88,'80%',14,'ink',600);text(576,88,L('Не заряжается','Not charging'),13,'muted',400,'end');
 box(24,120,552,1,'line');
 text(24,153,L('Можно подключить только один телефон','Only one phone can be connected at a time'),14,'ink',600);
 text(24,177,L('Для смены устройства отключите текущее.','Disconnect this phone to switch devices.'),14,'muted');
 box(24,191,184,36,'paper',4,'line');icon('shell',38,201,'accent',16);
 text(62,214,L('Командная строка','Command line'),14,'ink',600);
 box(408,191,168,36,'paper',4,'line');text(492,214,L('Отключить телефон','Disconnect phone'),14,'ink',400,'middle');
 if(dark)ring(24,191,184,36);
 end(`card-${en?'en':'ru'}-${dark?'dark':'light'}`);
}
const commands=['wm size','getprop ro.build.version.release','df -h /data','dumpsys battery','wm density','getprop ro.product.model','settings get system screen_brightness','getprop ro.product.manufacturer','getprop ro.build.version.sdk'];
function library(x,y,w,h,state){
 const empty=state==='empty',del=state==='delete',selected=state==='duplicate'||state==='saved';
 box(x,y,w,h,'paper',8,'line');
 const added=state==='added';
 if(w>300)text(x+16,y+29,L('Enter — вставить команду в поле ввода','Enter inserts the command into the input'),13,'muted');
 else{
  icon('star',x+15,y+15,'accent',18,true);
  text(x+42,y+29,L('Сохранённые','Saved commands'),15,'ink',600);
  text(x+w-16,y+29,empty?'0':added?'10':'9',13,'muted',400,'end');
 }
 box(x+16,y+46,w-32,1,'line');
 if(empty){
  text(x+16,y+82,L('Список пуст','No saved commands'),14,'ink',600);
  text(x+16,y+108,L('Введите команду и нажмите','Type a command and select'),14,'muted');
  text(x+16,y+129,L('звезду рядом с полем ввода.','the star next to the input.'),14,'muted');
  text(x+16,y+163,L('Команды останутся на этом','Your commands stay on this'),13,'muted');
  text(x+16,y+182,L('компьютере после перезапуска.','computer after restart.'),13,'muted');
  return;
 }
 let top=y+54;
 const list=added?['dumpsys battery | head -n 8',...commands]:commands;
 for(let i=0;i<list.length;i++){
  let parts=list[i].length>Math.floor((w-64)/7.2)?[list[i].slice(0,25),list[i].slice(25)]:[list[i]];
  let height=parts.length===1?42:58;
  if(del&&i===2)height=112;
  if(top+height>y+h-8)break;
  const active=i===(state==='saved'?1:0)&&selected||i===0&&added;
  if(active||del&&i===2||i===3&&state==='result')box(x+8,top,w-20,height,active?'sel':'hover',4);
  if(active&&state==='saved')ring(x+9,top+2,w-22,height-4);
  parts.forEach((p,j)=>mono(x+16,top+26+j*18-(parts.length-1)*8,p,'ink',13));
  if(del&&i===2){
   text(x+16,top+50,L('Удалить из сохранённых?','Remove from saved commands?'),13,'ink',600);
   box(x+16,top+62,100,36,'paper',4,'line');text(x+66,top+85,L('Удалить','Remove'),14,'error',600,'middle');
   box(x+128,top+62,96,36,'paper',4,'line');ring(x+128,top+62,96,36);
   text(x+176,top+85,L('Отмена','Cancel'),14,'ink',400,'middle');
  }else icon('trash',x+w-40,top+height/2-8,'muted',16);
  top+=height;
 }
 box(x+w-8,y+56,4,Math.round((h-68)*.62),'input',2);
}
function log(x,y,w,h,state){
 box(x,y,w,h,'paper',8,'line');
 const a=x+16;
 if(state==='empty'){
  icon('shell',a,y+21,'accent',22);
  text(a+32,y+39,L('Командная строка Android','Android command line'),18,'ink',600);
  text(a,y+73,L('Команды выполняются на выбранном телефоне через ADB.','Commands run on the selected phone through ADB.'),14,'muted');
  text(a,y+95,L('Введите команду без префикса adb shell.','Enter a command without the adb shell prefix.'),14,'muted');
  text(a,y+141,L('Вставить пример','Insert an example'),14,'ink',600);
  [commands[1],commands[0],commands[2]].forEach((cmd,i)=>{
   icon('arrow',a,y+161+36*i,'accent',16);mono(a+26,y+174+36*i,cmd,'accent');
  });return;
 }
 function echo(t,offset){mono(a,y+offset,'$','accent',14,700);mono(a+20,y+offset,t,'ink',14,700)}
 function status(offset,time,fail=false){
  const col=fail?'error':'ok';icon(fail?'error':'tick',a,y+offset-13,col,16);
  text(a+22,y+offset,L('Код завершения: ','Exit code: ')+(fail?127:0),13,col,600);
  text(x+w-16,y+offset,en?time+' s':time.replace('.',',')+' с',13,'muted',400,'end');
 }
 echo(commands[0],31);mono(a,y+56,'Physical size: 1080x2400');status(81,'0.08');box(a,y+98,w-32,1,'line');
 echo(commands[1],126);mono(a,y+151,'15');status(176,'0.12');box(a,y+193,w-32,1,'line');
 if(state==='running'){
  echo('logcat -s ActivityManager:I',221);
  ['--------- beginning of system','I/ActivityManager( 1482): Start proc 4201:com.android.settings','I/ActivityManager( 1482): Killing 3810:com.android.camera'].forEach((t,i)=>mono(a,y+246+22*i,t));
 }else{
  echo('wmx size',221);mono(a,y+246,'stderr: /system/bin/sh: wmx: not found','error');
  status(271,'0.04',true);
 }
}
function terminal(state,dark,english,small=false){
 begin(small?480:880,small?500:544,dark,english);
 const p=small?16:24,y=small?96:64,bottom=H-120,h=bottom-y;
 const running=state==='running',empty=state==='empty',history=state==='history',saved=state==='saved',dup=state==='duplicate';
 text(p,38,'Pixel 8',16,'ink',600);icon('wifi',p+72,24,'muted',18);text(p+96,38,'Wi-Fi');
 mono(p+145,38,'192.168.1.24:37851','muted',13);
 icon('tick',W-p-(en?98:115),24,'ok');text(W-p,38,L('Подключено','Connected'),14,'ok',600,'end');
 if(small){
  box(p,84,W-p*2,1,'line');
  text(p+4,73,L('Вывод','Output'),14,saved?'muted':'accent',600);
  text(p+92,73,L('Сохранённые (9)','Saved (9)'),14,saved?'accent':'muted',600);
  box(p+(saved?88:0),82,saved?(en?73:121):58,3,'accent',1);
  if(saved)library(p,y,W-2*p,h,state);else log(p,y,W-2*p,h,state);
 }else{
  log(p,y,536,h,state);library(576,y,280,h,state);
 }
 const sy=bottom+29;
 if(running)icon('clock',p,sy-14,'accent',18);
 const added=state==='added';
 text(p+(running?24:0),sy,running?L('Выполняется…  00:14','Running…  00:14'):added?L('Команда сохранена','Command saved'):dup?L('Уже в сохранённых','Already saved'):L('Готово','Ready'),13,running||dup||added?'accent':'muted');
 if(!small){
  icon('copy',W-p-342,sy-13,'muted',16);text(W-p-320,sy,L('Копировать','Copy'),14,'muted');
  icon('trash',W-p-210,sy-13,'muted',16);text(W-p-188,sy,L('Очистить','Clear'),14,'muted');
 }else icon('more',W-p-134,sy-15,'muted',20);
 if(history)box(W-p-104,sy-23,104,36,'sel',4);
 icon('history',W-p-94,sy-14,history?'accent':'muted',17);text(W-p-71,sy,L('История','History'),14,history?'accent':'muted');
 box(0,H-76,W,1,'line');
 const fy=H-60,fw=W-2*p-132,btn=W-p-120;
 const draft={duplicate:'wm size',result:'dumpsys battery | head -n 8',save:'dumpsys battery | head -n 8',added:'dumpsys battery | head -n 8',history:'wm density',delete:'df -h /data'}[state]||'';
 const focus=!['saved','delete','history','running'].includes(state);
 box(p,fy,fw,40,'paper',4,focus?'accent':'input',focus?2:1);
 mono(p+12,fy+25,'$','accent',14,700);
 if(draft)mono(p+32,fy+25,draft);
 else text(p+32,fy+25,small?L('Введите команду…','Enter command…'):L('Введите команду Android Shell…','Enter an Android shell command…'),14,'muted');
 if(focus)box(p+32+Math.round(draft.length*7.7),fy+10,1,20,'ink');
 box(p+fw-44,fy+9,1,22,'line');
 if(state==='save'){
  box(p+fw-42,fy+3,39,34,'hover',3);
  box(p+fw-224,fy-52,247,34,'paper',4,'input');
  text(p+fw-100,fy-30,L('Сохранить команду  Ctrl+S','Save command  Ctrl+S'),13,'ink',400,'middle');
 }
 icon('star',p+fw-32,fy+10,draft?'accent':'input',20,dup||state==='delete'||history||added);
 box(btn,fy,120,40,running?'paper':draft?'accent':'disabled',4,running?'line':'');
 if(running)icon('stop',btn+8,fy+12,'error',16,true);
 text(btn+(running?68:60),fy+25,running?L('Остановить','Stop'):L('Выполнить','Run'),14,running?'ink':draft?'on':'muted',600,'middle');
 if(history){
  const top=fy-238,pw=536;
  box(p,top,pw,228,'paper',8,'input');
  text(p+16,top+29,L('История команд','Command history'),14,'ink',600);
  text(p+pw-16,top+29,L('↑ ↓ — выбрать, Enter — вставить','↑ ↓ to select, Enter to insert'),13,'muted',400,'end');
  box(p+16,top+44,pw-32,1,'line');
  ['wmx size',commands[1],commands[0],commands[4]].forEach((t,i)=>{
   if(i===3){box(p+10,top+54+i*40,pw-20,36,'sel',4);ring(p+10,top+54+i*40,pw-20,36)}
   mono(p+20,top+77+i*40,t);
  });
 }
 end(`${small?'compact':'terminal'}-${state}-${en?'en':'ru'}-${dark?'dark':'light'}${small?'-2x':''}`,small?2:1);
}
for(const dark of [false,true]){
 for(const english of [false,true])card(dark,english);
 for(const state of ['empty','result','save','added','duplicate','delete'])terminal(state,dark,false);
 terminal('saved',dark,false,true);
 terminal('result',dark,false,true);
}
terminal('running',true,false);terminal('history',false,false);
terminal('result',true,true);terminal('empty',false,true);

if(!process.argv.includes('--svg-only')){
 const profile=mkdtempSync(join(tmpdir(),'fancy-terminal-'));
 const edge=spawn(process.env.EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
  ['--headless=new','--no-first-run','--disable-background-networking','--remote-debugging-port=0','--user-data-dir='+profile,'about:blank'],{stdio:['ignore','ignore','pipe']});
 try{
  const url=await new Promise((resolve,reject)=>{
   edge.on('error',reject);edge.on('exit',()=>reject(Error('Edge closed')));
   edge.stderr.on('data',chunk=>{const match=String(chunk).match(/DevTools listening on ws:\/\/([^/]+)/);if(match)resolve('http://'+match[1])});
  });
  const page=(await (await fetch(url+'/json/list')).json()).find(p=>p.type==='page');
  const ws=new WebSocket(page.webSocketDebuggerUrl);await once(ws,'open');
  let seq=0;
  function call(method,params={}){
   return new Promise((resolve,reject)=>{
    const id=++seq;
    function receive(e){const data=JSON.parse(e.data);if(data.id!==id)return;
     ws.removeEventListener('message',receive);data.error?reject(Error(data.error.message)):resolve(data.result)}
    ws.addEventListener('message',receive);ws.send(JSON.stringify({id,method,params}));
   });
  }
  for(const {name,w,h,scale,svg} of pages){
   await call('Emulation.setDeviceMetricsOverride',{width:w,height:h,deviceScaleFactor:scale,mobile:false});
   const expression=`document.body.style='margin:0;overflow:hidden';document.body.innerHTML=${JSON.stringify(svg)};document.fonts.ready.then(()=>[...document.querySelectorAll('text')].filter(t=>{let b=t.getBBox();return b.x<0||b.x+b.width>${w}||b.y+b.height>${h}}).map(t=>t.textContent))`;
   const check=await call('Runtime.evaluate',{expression,awaitPromise:true,returnByValue:true});
   if(check.exceptionDetails||check.result.value.length)throw Error(name+JSON.stringify(check));
   const data=Buffer.from((await call('Page.captureScreenshot',{format:'png'})).data,'base64');
   if(data.readUInt32BE(16)!==w*scale||data.readUInt32BE(20)!==h*scale)throw Error(name);
   writeFileSync(name+'.png',data);
  }
  console.log(`${pages.length} PNG and SVG pairs rendered`);
  await call('Browser.close');ws.close();
 }finally{
  if(edge.exitCode===null){edge.kill();await once(edge,'exit');}
  rmSync(profile,{force:true,recursive:true,maxRetries:5});
 }
}
