from pathlib import Path
import cv2 as cv, numpy as np, sys
work=Path(__file__).resolve().parents[1]/'.studio'
tiles=[]
for name in sys.argv[1:]:
    p=work/'shots'/(name+'.png')
    if not p.exists(): print('missing',name); continue
    img=cv.imread(str(p))
    h,w=img.shape[:2]
    scale=min(416/w,266/h,1)
    tile=np.full((294,424,3),120,np.uint8)
    img=cv.resize(img,None,fx=scale,fy=scale,interpolation=cv.INTER_AREA)
    tile[:img.shape[0],:img.shape[1]]=img
    cv.putText(tile,name+' '+str((w,h)),(8,286),cv.FONT_HERSHEY_SIMPLEX,.48,(255,255,255),1,cv.LINE_AA)
    tiles.append(tile)
if tiles:
    while len(tiles)%3: tiles.append(np.zeros_like(tiles[0]))
    cv.imwrite(str(work/'sheet.png'),np.vstack([np.hstack(tiles[i:i+3]) for i in range(0,len(tiles),3)]))
