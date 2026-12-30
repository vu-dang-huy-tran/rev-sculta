"""Verify GLB animation and skin edits independently. Run with python tests/motion.py EXE."""
import json
import math
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile


def fixture():
    """Two mesh instances, a two-joint skin, interleaved weights and shared tracks."""
    data = bytearray()
    views, acc = [], []

    def view(blob, **extra):
        data.extend(b"\0" * (-len(data) % 4))
        views.append(dict(buffer=0, byteOffset=len(data), byteLength=len(blob), **extra))
        data.extend(blob)
        return len(views)-1

    def accessor(v, kind, n, component=5126, **extra):
        acc.append(dict(bufferView=v, type=kind, count=n, componentType=component, **extra))
        return len(acc)-1

    def floats(kind, n, values, **extra):
        return accessor(view(struct.pack(f"<{len(values)}f", *values)), kind, n, **extra)

    position = floats("VEC3", 3, [0,0,0, 1,0,0, 0,1,0], min=[0,0,0], max=[1,1,0])
    pairs = view(bytes([0,1,0,0, 128,127,0,0])*3, byteStride=8, target=34962)
    joints = accessor(pairs, "VEC4", 3, 5121)
    weights = accessor(pairs, "VEC4", 3, 5121, byteOffset=4, normalized=True)
    attrs = dict(POSITION=position, JOINTS_0=joints, WEIGHTS_0=weights)
    ibm = floats("MAT4", 2, [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1] * 2)
    times = floats("SCALAR", 2, [0,2], min=[0], max=[2])
    linear = floats("VEC3", 2, [0,0,0, 1,2,3])
    cubic = floats("VEC3", 6, [0,0,0, 1,1,1, 1,0,0, 2,0,0, 3,3,3, 0,0,0])
    rotation = floats("VEC4", 2, [0,0,0,1, 0,1,0,0])
    delta = floats("VEC3", 3, [0,0,0, 0,0,0, 0,0,1], min=[0,0,0], max=[0,0,1])
    morph = floats("SCALAR", 2, [0,1])
    channels = [dict(sampler=s, target=dict(node=node, path=path)) for s,node,path in
                [(0,1,"translation"), (1,1,"scale"), (2,2,"rotation"), (3,0,"weights"), (0,2,"translation")]]
    samplers = [dict(input=times, output=k, interpolation=mode) for k,mode in
                [(linear,"LINEAR"), (cubic,"CUBICSPLINE"), (rotation,"STEP"), (morph,"LINEAR")]]
    doc = dict(asset=dict(version="2.0"), scenes=[dict(nodes=[0,1,3])], scene=0,
               nodes=[dict(mesh=0, skin=0), dict(name="Root", children=[2]), dict(name="Tip"), dict(mesh=0, skin=0)],
               skins=[dict(name="Rig", joints=[1,2], skeleton=1, inverseBindMatrices=ibm)],
               meshes=[dict(primitives=[dict(attributes=attrs, targets=[dict(POSITION=delta)])], weights=[0])],
               animations=[dict(name=name, channels=channels, samplers=samplers) for name in ("Walk","Backup")],
               buffers=[dict(byteLength=len(data))], accessors=acc, bufferViews=views)
    text = json.dumps(doc).encode()
    text += b" " * (-len(text) % 4)
    return (struct.pack("<4s4I", b"glTF", 2, 28+len(text)+len(data), len(text), 0x4E4F534A) + text
            + struct.pack("<II", len(data), 0x004E4942) + data)


def unpack(blob):
    magic, version, length, size, kind = struct.unpack_from("<4s4I", blob)
    assert (magic, version, length, kind) == (b"glTF", 2, len(blob), 0x4E4F534A)
    doc = json.loads(blob[20:20+size])
    length, kind = struct.unpack_from("<II", blob, 20+size)
    data = blob[28+size:]
    assert kind == 0x004E4942 and length == len(data)

    def rows(index):
        a = doc["accessors"][index]
        v = doc["bufferViews"][a["bufferView"]]
        assert v["buffer"] == 0
        offset = v.get("byteOffset",0)+a.get("byteOffset",0)
        count = {"SCALAR":1,"VEC3":3,"VEC4":4,"MAT4":16}[a["type"]]
        fmt = struct.Struct("<"+str(count)+{5121:"B",5123:"H",5126:"f"}[a["componentType"]])
        stride = v.get("byteStride", fmt.size)
        assert offset+(a["count"]-1)*stride+fmt.size <= v.get("byteOffset",0)+v["byteLength"]
        return [fmt.unpack_from(data,offset+i*stride) for i in range(a["count"])]
    return doc, rows


def check(work, app):
    def cli(*args, fail=False):
        p = subprocess.run([app,*args], cwd=work, capture_output=True, encoding="utf-8", timeout=60,
                           env={k:v for k,v in os.environ.items() if k not in ("DISPLAY","WAYLAND_DISPLAY")})
        assert (p.returncode != 0) == fail, (args,p.returncode,p.stdout,p.stderr)
        return p.stdout

    def inspect(section, index=-1, channel=-1, name="source.glb"):
        return cli("--inspect-gltf",name,section,str(index),"0","10",str(channel))

    original = fixture()
    (work/"source.glb").write_bytes(original)
    assert "Walk" in inspect("animations") and "CUBICSPLINE" in inspect("animations",0)
    assert "[1,2,3]" in inspect("keys",0,0) and "[0,1,0,0]" in inspect("keys",0,2)
    assert "Rig" in inspect("skins") and "Tip" in inspect("skins",0)
    assert "joints [0,1,0,0]" in inspect("weights",0,0)

    def edit(ops, output="edited.glb", fail=False):
        (work/"ops.json").write_text(json.dumps(ops), encoding="utf-8")
        cli("--edit-gltf","source.glb","ops.json",output,fail=fail)
        assert (work/"source.glb").read_bytes() == original
        if fail:
            assert not (work/output).exists()

    pose = dict(op="joint",skin=0,joint=1,name="End",translation=[0,1,0],rotation=[0,0,3,4],scale=[2,2,2])
    skin = dict(op="weights",node=0,primitive=0,vertex=1,joints=[1,0],weights=[3,1])
    timing = dict(op="animation",animation=0,name="Run",speed=2,shift=.5)
    key = dict(op="keyframe",animation=0,channel=0,key=1,value=[4,5,6])
    edit([timing,key,dict(key,key=0,value=[1,0,0]),dict(key,channel=1,value=[2,3,4]),
          dict(key,channel=2,value=[0,0,0,2]),dict(key,channel=3,value=[.25]),pose,skin,
          dict(skin,vertex=2,joints=[1],weights=[1])])

    before, old = unpack(original)
    doc, rows = unpack((work/"edited.glb").read_bytes())
    assert doc["animations"][1] == before["animations"][1]
    for i in range(len(before["accessors"])):
        assert rows(i) == old(i)
    edited = doc["animations"][0]
    assert edited["name"] == "Run"
    for sampler in edited["samplers"]:
        i = sampler["input"]
        assert rows(i) == [(.5,), (1.5,)]
        assert doc["accessors"][i]["min"] == [.5] and doc["accessors"][i]["max"] == [1.5]

    def values(channel):
        sampler = edited["samplers"][edited["channels"][channel]["sampler"]]
        return rows(sampler["output"])

    assert values(0) == [(1,0,0),(4,5,6)] and values(4) == [(0,0,0),(1,2,3)]
    assert values(1) == [(0,0,0),(1,1,1),(2,0,0),(4,0,0),(2,3,4),(0,0,0)]
    assert values(2)[1] == (0,0,0,1) and values(3)[1] == (.25,)
    assert doc["skins"] == before["skins"]
    joint = doc["nodes"][2]
    assert joint["name"] == "End" and joint["translation"] == [0,1,0] and joint["scale"] == [2,2,2]
    assert all(math.isclose(a,b,abs_tol=1e-6) for a,b in zip(joint["rotation"], [0,0,.6,.8]))
    assert doc["nodes"][3]["mesh"] == 0 and doc["meshes"][0] == before["meshes"][0]
    attrs = doc["meshes"][doc["nodes"][0]["mesh"]]["primitives"][0]["attributes"]
    assert rows(attrs["JOINTS_0"]) == [(0,1,0,0), (1,0,0,0), (1,0,0,0)]
    assert rows(attrs["WEIGHTS_0"]) == [(128,127,0,0),(191,64,0,0),(255,0,0,0)]
    assert "Run" in inspect("animations",name="edited.glb")
    assert "[4,5,6]" in inspect("keys",0,0,"edited.glb")

    for bad in [dict(timing,speed=0),dict(timing,shift=-1),dict(key,key=2),dict(key,value=[1]),
                dict(pose,rotation=[0,0,0,0]),dict(skin,joints=[1,2]),dict(skin,weights=[0,0]),
                dict(skin,vertex=3),dict(skin,weights=[1,-1]),dict(pose,joint=2)]:
        edit([dict(timing,name="Do not save"),bad],"invalid.glb",True)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="RevSculta motion ") as temp:
        check(Path(temp),Path(sys.argv[1]).resolve(strict=True))
    print("Animation timing, keyframes, skin poses, joint weights, shared data and invalid edits passed.")
