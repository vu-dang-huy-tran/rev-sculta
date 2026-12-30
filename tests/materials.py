"""Verify GLB and glTF texture edits with only Python's standard library.

Run with python tests/materials.py PATH_TO_REVSCULTA.
"""
import json
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import zlib


def pixel(rgb):
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 1, 1, 8, 2, 0, 0, 0)) +
            chunk(b"IDAT", zlib.compress(bytes([0, *rgb]))) + chunk(b"IEND", b""))


def fixture():
    # Interleaved position data with padding, one authored UV set and a second
    # material on geometry with no UVs. The animation uses the same binary chunk.
    positions = struct.pack("<12f", 0, 0, 0, 0, 2, 0, 0, 0, 0, 1, 0, 0)
    uv = struct.pack("<6f", 1, 0, 0, 0, 1, 1)
    motion = struct.pack("<8f", 0, 1, 0, 0, 0, 1, 1, 0)
    image = pixel((255, 0, 0))
    binary = positions + uv + motion + image
    doc = {
        "asset": {"version": "2.0"}, "scene": 0, "scenes": [{"nodes": [0]}],
        "nodes": [{"mesh": 0}], "buffers": [{"byteLength": len(binary)}],
        "bufferViews": [
            {"buffer": 0, "byteLength": 48, "byteStride": 16, "target": 34962},
            {"buffer": 0, "byteOffset": 48, "byteLength": 24, "target": 34962},
            {"buffer": 0, "byteOffset": 72, "byteLength": 8},
            {"buffer": 0, "byteOffset": 80, "byteLength": 24},
            {"buffer": 0, "byteOffset": 104, "byteLength": len(image)},
        ],
        "accessors": [
            {"bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3",
             "min": [0, 0, 0], "max": [2, 1, 0]},
            {"bufferView": 1, "componentType": 5126, "count": 3, "type": "VEC2"},
            {"bufferView": 2, "componentType": 5126, "count": 2, "type": "SCALAR", "min": [0], "max": [1]},
            {"bufferView": 3, "componentType": 5126, "count": 2, "type": "VEC3"},
        ],
        "animations": [{"samplers": [{"input": 2, "output": 3}],
                        "channels": [{"sampler": 0, "target": {"node": 0, "path": "translation"}}]}],
        "meshes": [{"primitives": [
            {"attributes": {"POSITION": 0, "TEXCOORD_0": 1}, "material": 0},
            {"attributes": {"POSITION": 0}, "material": 1},
        ]}],
        "materials": [
            {"name": "Leather", "pbrMetallicRoughness": {"baseColorTexture": {"index": 0}},
             "extras": {"preserve": "yes"}},
            {"name": "Latch"},
        ],
        "textures": [{"source": 0}], "images": [{"name": "Red", "bufferView": 4, "mimeType": "image/png"}],
    }
    return doc, binary


def glb(doc, binary):
    def chunk(tag, payload, pad):
        payload += pad * (-len(payload) % 4)
        return struct.pack("<I4s", len(payload), tag) + payload
    contents = chunk(b"JSON", json.dumps(doc).encode(), b" ") + chunk(b"BIN\0", binary, b"\0")
    return struct.pack("<4sII", b"glTF", 2, len(contents) + 12) + contents


def unpack(path):
    raw = path.read_bytes()
    magic, version, length, size, kind = struct.unpack_from("<4sIII4s", raw)
    assert (magic, version, length, kind) == (b"glTF", 2, len(raw), b"JSON")
    doc = json.loads(raw[20:20+size])
    n, tag = struct.unpack_from("<I4s", raw, 20 + size)
    assert n == len(raw) - size - 28 and tag == b"BIN\0"
    binary = raw[28+size:]

    def view(index):
        entry = doc["bufferViews"][index]
        assert entry["buffer"] == 0
        start = entry.get("byteOffset", 0)
        assert start % 4 == 0
        return binary[start:start + entry["byteLength"]]
    return doc, view


def check(exe, work):
    def run(*args, expected=True):
        p = subprocess.run([exe, *args], cwd=work, capture_output=True, encoding="utf-8", timeout=60)
        assert (p.returncode == 0) == expected, (args, p.stdout, p.stderr)
        return p.stdout

    def edit(source, operations, target, expected=True):
        (work / "edit.json").write_text(json.dumps(operations), encoding="utf-8")
        run("--edit-gltf", source, "edit.json", target, expected=expected)
        if not expected:
            assert not (work / target).exists()

    before, binary = fixture()
    original = glb(before, binary)
    (work / "input.glb").write_bytes(original)
    blue, green = pixel((0, 0, 255)), pixel((0, 255, 0))
    (work / "blue.png").write_bytes(blue)
    (work / "green.png").write_bytes(green)
    edit("input.glb", [
        {"op": "image", "image": 0, "path": "blue.png"},
        {"op": "material", "material": 0, "name": "Blue leather", "baseColor": [0.5, 1, 1, 1],
         "metallic": 0, "roughness": 0.75},
        {"op": "uv", "material": 0, "rotation": 0.5, "offset": [0.25, 0]},
        {"op": "uv", "material": 0, "scale": [2, 1]},
        {"op": "material", "material": 1, "path": "green.png"},
        {"op": "material", "material": 1, "slot": "emissive", "texture": 0, "emissive": [1, 1, 1]},
    ], "new.glb")
    after, view = unpack(work / "new.glb")
    assert (work / "input.glb").read_bytes() == original
    assert after["animations"] == before["animations"] and after["nodes"] == before["nodes"]
    assert b"".join(view(i) for i in range(4)) == binary[:104]
    assert [view(image["bufferView"]) for image in after["images"]] == [blue, green]
    assert after["images"][0]["name"] == "Red" and after["textures"][1]["source"] == 1
    leather, latch = after["materials"]
    assert leather["extras"] == {"preserve": "yes"} and leather["name"] == "Blue leather"
    pbr = leather["pbrMetallicRoughness"]
    assert pbr["metallicFactor"] == 0 and pbr["roughnessFactor"] == 0.75
    assert pbr["baseColorFactor"] == [0.5, 1, 1, 1]
    assert pbr["baseColorTexture"]["extensions"]["KHR_texture_transform"] == {
        "scale": [2, 1], "offset": [0.25, 0], "rotation": 0.5}
    assert after["extensionsUsed"].count("KHR_texture_transform") == 1
    assert latch["pbrMetallicRoughness"]["baseColorTexture"]["index"] == 1
    assert latch["emissiveTexture"]["index"] == 0
    first, second = after["meshes"][0]["primitives"]
    assert first["attributes"]["TEXCOORD_0"] == 1
    uv = after["accessors"][second["attributes"]["TEXCOORD_0"]]
    assert uv["type"] == "VEC2" and uv["count"] == 3
    assert struct.unpack("<6f", view(uv["bufferView"])) == (0, 1, 1, 1, 0, 0)
    for section, marker in [("materials", "Blue leather"), ("images", "image/png"), ("textures", "image=0")]:
        assert marker in run("--inspect-gltf", "new.glb", section, "0", "0", "10", "0")
    run("--extract-texture", "new.glb", "1", "extracted.png")
    assert (work / "extracted.png").read_bytes() == green

    edit("new.glb", [{"op": "material", "material": 1, "slot": "emissive", "texture": None}], "detached.glb")
    detached, _ = unpack(work / "detached.glb")
    assert "emissiveTexture" not in detached["materials"][1]
    (work / "bad.png").write_bytes(b"not an image")
    for op in [{"op": "material", "material": 0, "metallic": -0.5},
               {"op": "material", "material": 0, "texture": 5},
               {"op": "image", "image": 0, "path": "bad.png"},
               {"op": "uv", "material": 0, "texCoord": 2},
               {"op": "uv", "material": 0, "scale": [1]}]:
        edit("input.glb", [op], "invalid.glb", expected=False)

    # A standalone glTF with two external resources must produce a portable GLB.
    before["buffers"][0]["uri"] = "mesh.bin"
    before["images"][0] = {"uri": "green.png"}
    (work / "mesh.bin").write_bytes(binary)
    (work / "scene.gltf").write_text(json.dumps(before), encoding="utf-8")
    edit("scene.gltf", [{"op": "material", "material": 1, "path": "blue.png"}], "portable.glb")
    portable, view = unpack(work / "portable.glb")
    assert [view(i["bufferView"]) for i in portable["images"]] == [green, blue]
    assert all("uri" not in entry for entry in portable["buffers"] + portable["images"])

    # RevSculta's sample camera has no textures or TEXCOORD attributes at all.
    sample = Path(__file__).resolve().parents[1] / "examples/Camera.glb"
    (work / "camera.glb").write_bytes(sample.read_bytes())
    edit("camera.glb", [{"op": "material", "material": 0, "path": "blue.png"}], "colored.glb")
    camera, view = unpack(work / "colored.glb")
    assert view(camera["images"][0]["bufferView"]) == blue and camera["textures"][0]["source"] == 0
    uses = [p for m in camera["meshes"] for p in m["primitives"] if p.get("material") == 0]
    assert uses and all("TEXCOORD_0" in p["attributes"] for p in uses)
    print("Materials, embedded and external textures, UV transforms and geometry preservation passed.")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as tmp:
        check(Path(sys.argv[1]).resolve(strict=True), Path(tmp))
