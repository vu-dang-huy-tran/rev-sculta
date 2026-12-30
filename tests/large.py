"""Optional load test. Needs numpy. Temporary disk usage about 301 MB."""
import json, tempfile, subprocess, time, sys, pathlib,struct
import numpy as np
root=pathlib.Path(__file__).resolve().parents[1]
app=pathlib.Path(sys.argv[1]).resolve() if len(sys.argv)>1 else root/'src/bin/Release/net8.0-windows/RevSculta.exe'
sys.stdout.reconfigure(encoding='utf-8')
def box(file,lo,hi):
    n=500
    edges=[np.linspace(l,h,n+1,dtype=np.float32) for l,h in zip(lo,hi)]
    i,j=np.mgrid[0:n,0:n].reshape(2,-1)
    data=np.zeros((n*n,2),dtype=[('normal','<3f4'),('v','<f4',(3,3)),('att','<u2')])
    for axis in range(3):
        x,y=(axis+1)%3,(axis+2)%3
        for sign in [-1,1]:
            data['normal'][:]=0
            data['normal'][:,:,axis]=sign
            data['v'][:,:,:,axis]=edges[axis][0 if sign<0 else -1]
            for t,tri in enumerate([[(0,0),(1,0),(1,1)],[(0,0),(1,1),(0,1)]]):
                for v,(dx,dy) in enumerate(tri[::sign]):
                    data['v'][:,t,v,x]=edges[x][i+dx]
                    data['v'][:,t,v,y]=edges[y][j+dy]
            data.tofile(file)
with tempfile.TemporaryDirectory() as working:
    path=pathlib.Path(working)/'probe.stl'
    with path.open('wb') as f:
        f.write(bytes(80)+struct.pack('<I',6000000))
        box(f,(-50,-20,0),(50,20,50))
        box(f,(4,-29,32),(24,-21,42))
    print('file bytes',path.stat().st_size,flush=True)
    p=subprocess.Popen([app,'--mcp','--root',working],stdin=subprocess.PIPE,stdout=subprocess.PIPE,encoding='utf-8')
    def send(method,params):
        t=time.perf_counter()
        p.stdin.write(json.dumps(dict(id=1,jsonrpc='2.0',method=method,params=params))+'\n');p.stdin.flush()
        msg=p.stdout.readline()
        result=json.loads(msg)['result']
        if method=='initialize':return
        assert not result.get('isError'),result
        text=result['content'][0]['text']
        print(params['name'],round(time.perf_counter()-t,2),'s',len(msg.encode()),'bytes async JSON /',len(text),'chars',text[:260],flush=True)
        return text
    def ask(name,**args):return send('tools/call',dict(name=name,arguments=args))
    try:
        send('initialize',dict(protocolVersion='2025-11-25'))
        assert '6000000' in ask('open_model',path='probe.stl',split=True)
        ask('views',natural=True)
        ask('part_facts',part=2,limit=6)
        ask('region',part=2,axis='z',at=35,limit=5)
        code=ask('read_sculta',parts=[2])
        assert 'box(20, 8, 10)' in code,code
        ask('evaluate_sculta',replaceParts=[2],code=code.replace('box(20, 8, 10)','box(24, 8, 12)'),saveAs='Entwurf',image=False)
        out=pathlib.Path(working)/'Entwurf/Modell.sculta'
        assert 'box(24, 8, 12)' in out.read_text(encoding="utf-8")
        print('Sculta output',out.stat().st_size,'bytes',flush=True)
    finally:
        p.stdin.close();p.wait(timeout=12)
