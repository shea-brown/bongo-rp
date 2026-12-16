import sys, zlib, struct, math
N=512
def h(x,y,c,seed=0):
    x%=c; y%=c
    v=(x*374761393 + y*668265263 + c*982451653 + seed*1442695041) & 0xffffffff
    v=((v ^ (v>>13)) * 1274126177) & 0xffffffff
    return ((v ^ (v>>16)) & 0xffff)/65535.0
def smooth(px,py,c,seed=0):
    fx=px*c/N; fy=py*c/N; x0=int(math.floor(fx)); y0=int(math.floor(fy)); tx=fx-x0; ty=fy-y0
    tx=tx*tx*(3-2*tx); ty=ty*ty*(3-2*ty)
    a=h(x0,y0,c,seed); b=h(x0+1,y0,c,seed); cc=h(x0,y0+1,c,seed); d=h(x0+1,y0+1,c,seed)
    top=a+(b-a)*tx; bot=cc+(d-cc)*tx; return top+(bot-top)*ty
rows=[]
for y in range(N):
    row=bytearray([0])
    for x in range(N):
        n=smooth(x,y,4)*0.45+smooth(x,y,12,1)*0.33+smooth(x,y,40,2)*0.15+smooth(x,y,128,3)*0.07
        speck=0.5 if h(x,y,N,9)>0.985 else 1.0
        g=(0.32+0.78*n*n)*speck
        r=min(255,int(g*255)); gg=min(255,int(g*0.93*255)); b=min(255,int(g*0.84*255))
        row+=bytes([r,gg,b])
    rows.append(bytes(row))
raw=b''.join(rows)
def chunk(t,d): return struct.pack('>I',len(d))+t+d+struct.pack('>I',zlib.crc32(t+d)&0xffffffff)
png=b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('>IIBBBBB',N,N,8,2,0,0,0))+chunk(b'IDAT',zlib.compress(raw,9))+chunk(b'IEND',b'')
open(sys.argv[1],'wb').write(png)
print('wrote',sys.argv[1],len(png))
