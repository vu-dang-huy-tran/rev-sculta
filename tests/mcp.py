import json,pathlib,subprocess,sys,tempfile,shutil,base64,os
sys.stdout.reconfigure(encoding="utf-8")
root=pathlib.Path(__file__).resolve().parents[1]
app=pathlib.Path(sys.argv[1]).resolve() if len(sys.argv)>1 else root/'src/bin/Release/net8.0-windows/RevSculta.exe'
with tempfile.TemporaryDirectory() as working:
    (root/'.build').mkdir(exist_ok=True)
    d=pathlib.Path(working)
    for f in (root/'examples').glob('*.glb'): shutil.copy(f,d)
    shutil.copy(root/'tests/samples/surface-tetra.off',d)
    p=subprocess.Popen([app,'--mcp','--root',d],stdin=subprocess.PIPE,stdout=subprocess.PIPE,encoding='utf-8')
    n=0
    def send(method,params,id=True):
        global n
        n+=1
        data=dict(jsonrpc="2.0",method=method,params=params)
        if id:data['id']=n
        p.stdin.write(json.dumps(data)+'\n')
        p.stdin.flush()
        if not id:return
        msg=p.stdout.readline()
        assert msg and json.loads(msg)['id']==n,msg[:500]
        return json.loads(msg)['result']
    def call(name,error=False,**args):
        result=send('tools/call',dict(name=name,arguments=args))
        text=result['content'][0]['text']
        print(name,text[:380],flush=True)
        assert result.get('isError',False)==error,text
        for item in result['content'][1:]:
            b=base64.b64decode(item['data'])
            assert b.startswith(b'\x89PNG')
            (root/'.build'/('mcp-'+name+'.png')).write_bytes(b)
        return text
    try:
        print(send('initialize',dict(protocolVersion="2025-06-18",capabilities={},clientInfo={"name":"Test","version":"1"})))
        send('notifications/initialized',{},False)
        assert len(send('tools/list',{})['tools'])==8
        call("open_model",True,path="../Camera.glb")
        call("open_model",path="Camera.glb")
        call("views")
        hit=call("views",natural=True,pickX=144,pickY=150)
        assert "Hit part ID 8," in hit,hit
        call("list_parts",start=26)
        call("views",parts=[9,10,11,16,24,25,26,27])
        call("part_facts",part=12)
        src=call("read_sculta",parts=[5,8])
        assert "box(23, 5, 12)" in src and "box(19, 1, 8)" in src
        bigger=src.replace("box(23, 5, 12)","box(27.6, 5, 14.4)").replace("box(19, 1, 8)","box(22.8, 1, 9.6)")
        summary=call("evaluate_sculta",replaceParts=[5,8],code=bigger,saveAs="Blitz")
        assert "27 parts" in summary
        output=(d/"Blitz/Modell.sculta").read_text(encoding="utf-8")
        assert "box(27.6, 5, 14.4)" in output and "box(22.8, 1, 9.6)" in output
        call("stage_sculta",action="put",module="Blitz",replaceParts=[5,8],code=bigger)
        call("stage_sculta",True,action="put",module="Kollision",replaceParts=[8],code=bigger)
        call("stage_sculta",action="put",module="Boden",replaceParts=[6],code='basis = quelle(6)')
        assert "27 parts" in call("evaluate_sculta",useDraft=True,image=False)
        call("open_model",path="Halter.glb")
        call("part_facts",part=2)
        call("region",part=2,axis="x",at=-14,limit=4)
        call("evaluate_sculta",True,code='foo=load("file.obj")')
        call("evaluate_sculta",True,code='foo=bogus()')
        body='buchse = quelle(1) | group("Halter")\nplatte = quelle(2) | group("Halter")'
        call("evaluate_sculta",code=body,saveAs="Halter_V1")
        assert (d/"Halter_V1/Modell.sculta").is_file()
        call("evaluate_sculta",True,code=body,saveAs="Halter_V1")
        call("open_model",path="surface-tetra.off")
        call("evaluate_sculta",code="kontur = quelle(1)",saveAs="Test",image=False)
        assert (d/"Test/meshes/quelle_1.obj").is_file()
    finally:
        p.stdin.close()
        p.wait(timeout=12)
    print("MCP OK",p.returncode)

