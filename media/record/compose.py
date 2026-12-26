from pathlib import Path
import os, sys, math, functools, subprocess, json
import cv2 as cv
import numpy as np
cv.setNumThreads(3)
media=Path(__file__).resolve().parents[1]
work=media/'.studio'
shots=work/'shots'
W,H=1920,1080
ffmpeg=os.environ.get('FFMPEG') or str(next(Path(os.environ['LOCALAPPDATA']).glob('Wand/app-*/resources/app.asar.unpacked/static/unpacked/capture/release/bin/64bit/ffmpeg.exe')))
def read(name):
    a=cv.imread(str(shots/(name+'.png')),cv.IMREAD_UNCHANGED)
    if a is None: raise ValueError(name)
    return a
def rounded(w,h,r):
    a=np.zeros((h,w),np.uint8)
    cv.rectangle(a,(r,0),(w-r-1,h-1),255,-1)
    cv.rectangle(a,(0,r),(w-1,h-r-1),255,-1)
    for x in [r,w-r-1]:
        for y in [r,h-r-1]:cv.circle(a,(x,y),r,255,-1,cv.LINE_AA)
    return a
def mix(dst,src,mask):
    a=mask.astype(np.uint16)[:,:,None]
    dst[:]=((dst*(255-a)+src*a+127)//255).astype(np.uint8)
@functools.lru_cache(maxsize=14)
def shadow(w,h,r):
    a=np.pad(rounded(w,h,r),64)
    low=cv.resize(a,None,fx=.25,fy=.25,interpolation=cv.INTER_AREA)
    return cv.resize(cv.GaussianBlur(low,(0,0),5),(w+128,h+128))
def paste(img,a,x,y,r=14):
    h,w=a.shape[:2]
    assert x>=0 and y>=0 and x+w<=W and y+h<=H,(x,y,w,h)
    mask=shadow(w,h,r)
    x0=max(0,x-64);y0=max(0,y-52);x1=min(W,x+w+64);y1=min(H,y+h+76)
    al=mask[y0-y+52:y1-y+52,x0-x+64:x1-x+64]
    roi=img[y0:y1,x0:x1]
    roi[:]=cv.subtract(roi,cv.cvtColor((al*.21).astype(np.uint8),cv.COLOR_GRAY2BGR))
    roi=img[y:y+h,x:x+w]
    if a.shape[2]==4:mix(roi,a[:,:,:3],a[:,:,3])
    else:
        if r:
            for i in (0,w-r):
                for j in (0,h-r):
                    corner=roi[j:j+r,i:i+r].copy()
                    mix(corner,a[j:j+r,i:i+r],rounded(r*2+2,r*2+2,r)[(r+2 if j else 0):][:r,(r+2 if i else 0):][:,:r])
                    a[j:j+r,i:i+r]=corner
        roi[:]=a
def frame(name):
    a=read(name)[:,:,:3]
    h,w=a.shape[:2]
    terminal=name in ('moved','restored','reuse','reused')
    scale=1000/1152 if terminal else min(1,1000/(h+64),1800/w)
    dark=a[4,4].mean()<120
    fg=(245,246,241) if dark else (40,38,23)
    t=np.full((64,w,3),a[4,4],np.uint8)
    label=read(name+'-title')
    lh,lw=label.shape[:2]
    x=72 if w==1296 else 28
    mix(t[14:14+lh,x:x+lw],np.array(fg,np.uint16),label[:,:,3])
    if w==1296:
        for dx,dy,col in [(24,17,(100,107,0) if not dark else (208,222,113)),(42,23,fg)]:
            cv.rectangle(t,(dx,dy),(dx+12,dy+22),col,3,cv.LINE_AA)
    if w==1296 or terminal or w==1760:
        cv.line(t,(w-220,32),(w-201,32),fg,2,cv.LINE_AA)
        cv.rectangle(t,(w-140,23),(w-122,41),fg,2,cv.LINE_AA)
    for dy in [-9,9]:cv.line(t,(w-54,32+dy),(w-36,32-dy),fg,2,cv.LINE_AA)
    a=np.vstack([t,a])
    if scale<1:a=cv.resize(a,None,fx=scale,fy=scale,interpolation=cv.INTER_AREA)
    x=(W-a.shape[1])//2;y=(H-a.shape[0])//2
    if terminal:x,y=248,75
    return a,x,y,scale
@functools.lru_cache(maxsize=512)
def xy(name,x,y):
    a,left,top,scale=frame(name)
    return round(left+x*2*scale),round(top+(64+y*2)*scale)
@functools.lru_cache(maxsize=6)
def scene(name):
    bg=np.full((H,W,3),(226,229,212),np.uint8)
    if name=='desktop':return bg
    base,_,overlay=name.partition('+')
    def layer(key):
        a,x,y,k=frame(key);paste(bg,a,x,y)
    if base in parents:
        layer(parents[base]);cv.addWeighted(bg,.82,np.full_like(bg,(40,38,23)),.18,0,bg)
    layer(base)
    if overlay.startswith('screen'):
        shot=read(overlay)[:,:,:3]
        left,top=(1545,216) if overlay=='screen' else (1629,254)
        paste(bg,shot,left,top,6)
    elif overlay in ('tray','icon'):
        icon=read('icon')
        bg[984:1044,1700:1760]=[39,39,36]
        icon=cv.resize(icon,(36,36),interpolation=cv.INTER_LANCZOS4)
        mix(bg[996:1032,1712:1748],icon[:,:,:3],icon[:,:,3])
        if overlay=='tray':
            a=cv.resize(read('tray')[:,:,:3],None,fx=2,fy=2,interpolation=cv.INTER_LANCZOS4)
            paste(bg,a,1484,972-a.shape[0],8)
    elif overlay:
        a=read(overlay)
        x,y=pop[overlay]
        if overlay in ['language','languageDark']:a=a[40:,40:]
        paste(bg,a,x,y,8)
    return bg

parents={'settings':'english','options':'english','darkSettings':'darkEnglish','darkQuality':'darkEnglish',
         'pair':'dark','connect':'dark','picker':'choosePhone','choose':'choosePhone',
         'qualityRU':'ready','qualityLight':'usbLight'}
for key in ['ConnectIpBox','ConnectPortBox']:
    for i in range(1,13):parents[key+str(i)]='dark'
pop={'language':(1094,220),'languageDark':(1094,220),'themes':(552,604),'themesRU':(552,604)}
def cursor():
    a=np.zeros((240,192,4),np.uint8)
    pts=np.array([[2,2],[2,24],[8,18.5],[12,28],[17,26],[12.8,16.5],[21,16.5]],np.float32)
    pts=np.int32(pts*8)
    cv.fillPoly(a,[pts],(255,255,255,255))
    cv.polylines(a,[pts],True,(40,37,16,255),12,cv.LINE_AA)
    return cv.resize(a,(48,60),interpolation=cv.INTER_AREA)
mouse=cursor()
def mouse_at(a,tip,press=False,age=30):
    x,y=map(round,tip)
    if age<24:
        r=int(7+age*1.1)
        roi=a[y-40:y+41,x-40:x+41]
        if roi.shape[:2]==(81,81):
            buf=roi.copy()
            for width,col in [(5,(255,255,255)),(3,(112,121,0))]:
                cv.circle(buf,(40,40),r,col,width,cv.LINE_AA)
            cv.addWeighted(buf,.87-age/28,roi,.13+age/28,0,roi)
    pointer=cv.resize(mouse,(43,54)) if press else mouse
    h,w=pointer.shape[:2]
    dx,dy=x-4,y-4
    patch=a[dy:dy+h,dx:dx+w]
    pointer=pointer[:patch.shape[0],:patch.shape[1]]
    mix(patch,pointer[:,:,:3],pointer[:,:,3])

events=[];moves=[];clicks=[];captions=[]
now=0
def show(key,duration=0,fade=0):
    global now
    events.append((now,key,fade));now+=duration
def wait(frames):
    global now
    now+=frames
def move(x,y,d=32,click=False):
    global now
    moves.append((now,d,(x,y)));now+=d
    if click:wait(5);clicks.append(now);wait(6)
def tap(key,x,y,d=32):move(*xy(key,x,y),d,True)
def button(key,n,d=32):
    line=next(s for s in (shots/(key+'.txt')).read_text('utf8').splitlines() if s.startswith(n+' '))
    tap(key,*map(int,line.split()[1:3]),d)
def close(key):
    a,x,y,k=frame(key);move(x+a.shape[1]-round(45*k),y+round(32*k),34,True)
def typein(key,cmd,frames=5):
    for i in range(1,len(cmd)+1):show(key+str(i),frames+(2 if cmd[i-1]==' ' else 0))
def label(txt):captions.append((round(now/60,2),txt))
def position(index):
    last=(1120,740)
    for j,(t,d,target) in enumerate(moves):
        if index<t:return last
        if index>=t+d:last=target;continue
        u=(index-t)/d
        k=u*u*(3-2*u)
        x,y=last;dx=target[0]-x;dy=target[1]-y
        arch=math.sin(math.pi*k)*(.046 if j%2 else -.046)
        return x+k*dx+arch*dy,y+k*dy-arch*dx
    return last
def render(n):
    i=next(i for i in range(len(events)-1,-1,-1) if events[i][0]<=n)
    t,key,fade=events[i]
    a=scene(key)
    if i>0 and n-t<fade:
        k=(n-t+1)/(fade+1)
        a=cv.addWeighted(scene(events[i-1][1]),1-k,a,k,0)
    else:a=a.copy()
    age=n-max((q for q in clicks if q<=n),default=-100)
    if key in ('up','up2','down','previous'):
        dx,dy=490,970
        cv.rectangle(a,(dx-21,dy-18),(dx+21,dy+18),(77,74,64),-1)
        sign=-1 if key=='down' else 1
        cv.arrowedLine(a,(dx,dy+10*sign),(dx,dy-10*sign),(245,246,241),2,cv.LINE_AA,tipLength=.42)
    mouse_at(a,position(n),age<6,age)
    return a
def encode():
    out=work/'candidate.mp4'
    args=[ffmpeg,'-v','error','-y','-f','rawvideo','-pix_fmt','bgr24','-s','1920x1080','-framerate','60','-i','pipe:0',
          '-an','-vf','scale=in_range=full:out_range=tv:out_color_matrix=bt709,format=yuv420p','-c:v','libx264','-crf','16',
          '-preset','fast','-g','120','-profile:v','high','-level:v','4.2','-color_primaries','bt709','-color_trc','bt709',
          '-colorspace','bt709','-movflags','+faststart','-metadata','title=FancyADBMirror',str(out)]
    with subprocess.Popen(args,stdin=subprocess.PIPE) as proc:
        for i in range(now):proc.stdin.write(memoryview(render(i)))
        proc.stdin.close()
        if proc.wait():raise RuntimeError('encoding')
    print(out.stat().st_size)

def timeline():
    label('Запуск и язык')
    show('desktop',5);show('start',108,13)
    button('start','LangButton',40);show('start+language',30,6)
    move(1310,367,26,True);show('english',60)
    label('Настройки качества, трей, автозапуск и тема')
    button('english','SettingsButton');show('settings',95,9)
    tap('settings',317,35,29);show('options',72)
    move(*xy('options',44,325),35);wait(48)
    tap('options',224,406,27);show('options+themes',30,6)
    move(814,829,22,True);show('darkSettings',58)
    tap('darkSettings',92,35);show('darkQuality',59)
    button('darkQuality','CancelButton');show('darkEnglish',28,8)
    button('darkEnglish','LangButton');show('darkEnglish+languageDark',21,6)
    move(1300,270,23,True);show('dark',58)
    label('Wi-Fi: сопряжение и подключение')
    button('dark','ConnectButton',39);show('pair',108,10)
    button('pair','ConnectTab',30);show('connect',62)
    tap('connect',137,234,23);typein('ConnectIpBox','192.168.1.24',5)
    tap('connect',424,235,25);typein('ConnectPortBox','37851',6);wait(31)
    button('connect','PrimaryActionButton');show('connected',130,9)
    button('connected','DisconnectButton');show('disconnected',52)
    label('Обнаружение mDNS и выбор USB')
    button('disconnected','RefreshButton');show('mdns',127)
    move(*xy('mdns',342,177),35);wait(37)
    button('mdns','RefreshButton');show('choosePhone',92)
    button('choosePhone','ConnectButton');show('picker',103,10)
    tap('picker',35,90);show('choose',48)
    button('choose','SelectButton');show('usb',120,9)
    label('Режимы и сеанс показа')
    button('usb','ViewSegment');show('view',58)
    button('view','ControlSegment',25);show('usb',30)
    button('usb','MainActionButton',37);show('live+screen',87,9)
    move(1801,716,30,True);move(1858,698,15);show('live+screenMoved',62)
    button('live','ViewSegment');show('next+screenMoved',89)
    button('next','MainActionButton');show('stop',51)
    button('stop','ControlSegment');show('ready',31)
    label('Командная строка и сохранение')
    button('ready','CommandLineButton');show('welcome',134,10)
    move(*xy('welcome',249,510),35);typein('type','wm size');wait(20)
    button('welcome','SaveCommandButton',37);show('saved',86)
    button('saved','RunButton',23);show('size',106)
    move(*xy('size',318,501),32);typein('density','wm density',4)
    button('size','SaveCommandButton');show('saved2',69)
    button('saved2','RunButton',22);show('dpi',72)
    label('Ошибка, код выхода и история')
    move(*xy('dpi',290,505),32);typein('bad','wmx size',4)
    button('dpi','RunButton',34);show('error',123)
    move(*xy('error',531,455),31)
    show('up',43);show('up2',47);show('down',41)
    button('down','HistoryButton');show('history',82,5)
    show('previous',53);show('insert',44)
    label('Удаление, подстановка без запуска')
    tap('insert',828,141);show('delete',70)
    tap('delete',642,210,24);show('removed',53)
    tap('removed',680,141,23);show('pasted',94)
    button('pasted','ClearButton');show('clean',42)
    label('Потоковая команда и остановка')
    move(*xy('clean',407,510),30);typein('log','logcat -s ActivityManager:I',3)
    button('clean','RunButton');show('running',60);show('running2',60);show('running3',31)
    button('running3','StopButton',8);show('stopped',105)
    label('Изменение геометрии терминала')
    move(1714,1030,34,True);move(1605,954,20);show('moved',82)
    close('moved');show('ready',32,8)
    label('Возврат светлой темы и перезапуск')
    button('ready','SettingsButton');show('qualityRU',58,9)
    tap('qualityRU',224,406);show('qualityRU+themesRU',47,5)
    move(816,746,20,True);show('qualityLight',61)
    button('qualityLight','CancelButton');show('beforeClose',49,9)
    close('beforeClose');show('desktop',44,10);show('reboot',74,12)
    label('Сохранённая команда после запуска')
    button('reboot','CommandLineButton',43);show('restored',104,9)
    tap('restored',599,141,39);show('reuse',94)
    button('reuse','RunButton');show('reused',105)
    close('reused');show('final',40,9)
    label('Восстановление окна тестового показа')
    button('final','MainActionButton');show('liveAgain+screenAgain',124,9)
    button('liveAgain','MainActionButton',16);show('end',50,8)
    label('Меню трея')
    show('end+icon',28,8);move(1728,1015,48,True);show('end+tray',105,6)
    move(1690,834,26,True);show('final+icon',18,6)
    move(1649,796,34);show('final',96,6)
    wait(-now%60)
    events.sort()

if __name__=='__main__':
    assert (shots/'screenMoved.txt').read_text()==(shots/'screenAgain.txt').read_text()
    assert (shots/'moved.txt').read_text('utf8').splitlines()[1]==(shots/'restored.txt').read_text('utf8').splitlines()[1]
    assert (shots/'stopped.txt').read_text('utf8').splitlines()[1]!=(shots/'restored.txt').read_text('utf8').splitlines()[1]
    assert read('start').shape[:2]==(1008,1296)
    assert 'PART_LineDownButton' not in (shots/'start.txt').read_text('utf8')
    assert '--window-width 236' in (work/'calls').read_text('utf8')
    timeline()
    print(now,now/60,[t for t,s in captions],flush=True)
    (work/'timeline.json').write_text(json.dumps([now,captions,events],ensure_ascii=False),encoding='utf8')
    if 'preview' in sys.argv:
        for name in ['start+language','options+themes','connected','choose','history','end+tray','restored','error','live+screen','liveAgain+screenAgain','moved','reused']:
            a=render(next(t for t,k,f in events if k==name)+15)
            cv.imwrite(str(shots/('frame-'+name+'.png')),a)
    else:encode()
