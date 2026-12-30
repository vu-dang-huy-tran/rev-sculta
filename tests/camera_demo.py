"""Run a nameless camera edit via the same MCP interface available to the agent."""
from pathlib import Path
import subprocess,sys,json
sys.stdout.reconfigure(encoding='utf-8')
root=Path(__file__).resolve().parents[1]
app=Path(sys.argv[1]).resolve() if len(sys.argv)>1 else root/'src/bin/Release/net8.0-windows/RevSculta.exe'
output="Camera_Demo"
for number in range(2,10000):
    if not (root/output).exists():break
    output=f"Camera_Demo_{number}"
p=subprocess.Popen([app,'--mcp','--root',root],stdin=subprocess.PIPE,stdout=subprocess.PIPE,encoding='utf-8')
def send(method,params):
    p.stdin.write(json.dumps(dict(id=1,jsonrpc="2.0",method=method,params=params))+'\n');p.stdin.flush()
    return json.loads(p.stdout.readline())['result']
send('initialize',dict(protocolVersion="2025-11-25"))
def ask(name,**args):
    res=send('tools/call',dict(name=name,arguments=args));data=res["content"]
    if res.get('isError'): raise ValueError(data[0]['text'])
    return data[0]['text']
ask("open_model",path="examples/Camera-Unnamed.glb")
hit=ask('views',natural=True,pickX=144,pickY=150)
assert 'Hit part ID 8,' in hit
flash="""
# Scale the frame and diffuser together around the same point.
flash_scale = 1.2
flash_x = -38
flash_y = -20
flash_z = 62
flash_frame = box(23, 5, 12) | bevel(all, 2, segs=4)
  | scale(flash_scale, flash_scale, flash_scale)
  | move(flash_x, flash_y, flash_z)
  | color(0.55,0.56,0.53)
  | group("Camera/Flash")
flash_diffuser = box(19,1,8)
  | scale(flash_scale, flash_scale, flash_scale)
  | move(flash_x, flash_y - 3*flash_scale, flash_z)
  | color(1,0.98,0.89)
  | group("Camera/Flash")
"""
# This grouping is a functional interpretation of the supplied views, not STL metadata.
groups={
 "Body":{12:"body",6:"base",7:"cover",14:"grip",22:"strap_lug",23:"hot_shoe"},
 "Lens":{24:"lens_base",9:"mount",10:"focus_ring",11:"front_ring",1:"accent_ring",4:"aperture",16:"lens",15:"inner_glass",13:"reflection",18:"glint"},
 "Viewfinder":{26:"viewfinder_frame",27:"viewfinder_glass",21:"viewfinder_glare"},
 "Controls":{2:"shutter",3:"shutter_ring",19:"dial",20:"dial_cap",17:"dial_mark",25:"indicator"}
}
for module,parts in groups.items():
    code='\n'.join(f'{name} = quelle({i}) | group("Camera/{module}")' for i,name in parts.items())
    print(ask('stage_sculta',action='put',module=module,replaceParts=list(parts),code=code))
def edit(body):
    return ask('stage_sculta',action='put',module='Flash',replaceParts=[5,8],code=body)
edit(flash.replace('flash_scale = 1.2','flash_scale = 1'))
print(ask('evaluate_sculta',useDraft=True,image=False)[:520])
edit(flash)
print(ask('evaluate_sculta',useDraft=True,saveAs=output)[:800])
print("Saved",root/output)
p.stdin.close()
p.wait(timeout=10)
