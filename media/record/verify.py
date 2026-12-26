from compose import *
import hashlib
probe=Path(os.environ.get('FFPROBE',Path(ffmpeg).with_name('ffprobe.exe')))
candidate=work/'candidate.mp4'
frames,chapters,events=json.loads((work/'timeline.json').read_text('utf8'))
meta=json.loads(subprocess.check_output([str(probe),'-v','error','-show_streams','-show_format','-show_entries','frame=pts','-of','json',str(candidate)]))
stream,=meta['streams']
assert (stream['width'],stream['height'],stream['codec_name'],stream['pix_fmt'])==(1920,1080,'h264','yuv420p')
assert stream['r_frame_rate']==stream['avg_frame_rate']=='60/1'
assert frames==len(meta['frames'])==int(stream['nb_frames'])
from fractions import Fraction
step=Fraction(1,60)/Fraction(stream['time_base'])
assert all(p['pts']==i*step for i,p in enumerate(meta['frames']))
assert float(stream['duration'])==frames/60
assert b'moov' in candidate.read_bytes()[:512]
assert not any(v in str(meta.get('format',{}).get('tags',{})) for v in ['Users',os.environ['USERNAME'],'OpenCode'])
print({k:stream[k] for k in ['codec_name','profile','level','color_space','width','height','r_frame_rate','avg_frame_rate','duration','nb_frames','pix_fmt']})
print('bytes',candidate.stat().st_size,'sha256',hashlib.sha256(candidate.read_bytes()).hexdigest())
print('exe',hashlib.sha256((work/'FancyADBMirror.exe').read_bytes()).hexdigest())
print(meta['format']['tags'])
keys=['start','start+language','settings','options','options+themes','darkSettings','darkEnglish+languageDark','pair','ConnectPortBox5','connected','mdns','choosePhone','picker','choose','usb','view','live+screen','next+screenMoved','welcome','saved','size','dpi','error','history','delete','pasted','running3','stopped','moved','qualityLight','reboot','restored','reuse','reused','liveAgain+screenAgain','end+tray']
seek={next(t for t,k,f in events if k==key)+18:key for key in keys}
cap=cv.VideoCapture(str(candidate))
out=work/'review';out.mkdir(exist_ok=True)
tiles=[]
for n in range(frames):
    assert cap.grab(),n
    if n not in seek:continue
    ok,a=cap.retrieve();assert ok
    cv.imwrite(str(out/(seek[n]+'.png')),a)
    tiles.append(cv.resize(a,(480,270),interpolation=cv.INTER_AREA))
    if len(tiles)==9:
        cv.imwrite(str(out/(str(keys.index(seek[n])//9)+'sheet.jpg')),np.vstack([np.hstack(tiles[i:i+3]) for i in range(0,9,3)]))
        tiles=[]
cap.release()
print('verified frames:',frames,'review samples:',len(keys))
