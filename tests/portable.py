"""Run with python tests/portable.py PATH_TO_REVSCULTA on a complete app package."""
import base64
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
from threading import Timer

root = Path(__file__).resolve().parents[1]
app = Path(sys.argv[1]).resolve(strict=True)
env = {k: v for k, v in os.environ.items() if k not in ("DISPLAY", "WAYLAND_DISPLAY")}


def cli(*args, expected=0):
    p = subprocess.run([app, *args], cwd=work, env=env, capture_output=True,
                       encoding="utf-8", timeout=210)
    assert p.returncode == expected, (args, p.returncode, p.stdout, p.stderr)
    return p.stdout.strip()


def setup():
    cli("--setup", ".")
    config = work / ".mcp.json"
    codex = work / ".codex/config.toml"
    server = json.loads(config.read_text(encoding="utf-8"))["mcpServers"]["revsculta"]
    assert server["type"] == "stdio" and app.samefile(server["command"])
    args = server["args"]
    assert args[:2] == ["--mcp", "--root"] and len(args) == 3 and work.samefile(args[2])
    if sys.version_info >= (3, 11):
        import tomllib
        entry = tomllib.loads(codex.read_text(encoding="utf-8"))["mcp_servers"]["revsculta"]
        assert entry["command"] == server["command"] and entry["args"] == args
    # Existing client settings must survive setup, including unrelated entries.
    config.write_bytes(b'{"mcpServers": {}}\n')
    codex.write_bytes(b"# existing settings\n")
    cli("--setup", ".")
    assert config.read_bytes() == b'{"mcpServers": {}}\n'
    assert codex.read_bytes() == b"# existing settings\n"
    return [server["command"], *args]


def check_mcp(command):
    camera = "Camera-Unnamed.glb"
    shutil.copyfile(root / "examples" / camera, work / camera)
    # Start outside the model folder to exercise the configured --root.
    with subprocess.Popen(command, cwd=work / ".codex", env=env, stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, encoding="utf-8") as p:
        timeout = Timer(240, p.kill)
        timeout.start()
        request_id = 0

        def send(method, params, notify=False):
            nonlocal request_id
            request_id += 1
            msg = dict(jsonrpc="2.0", method=method, params=params)
            if not notify:
                msg["id"] = request_id
            p.stdin.write(json.dumps(msg) + "\n")
            p.stdin.flush()
            if not notify:
                response = json.loads(p.stdout.readline())
                assert response["id"] == request_id and "result" in response, response
                return response["result"]

        def call(name, **arguments):
            reply = send("tools/call", dict(name=name, arguments=arguments))
            content = reply["content"]
            text = content[0]["text"]
            assert not reply.get("isError"), (name, text)
            if name in ("views", "evaluate_sculta"):
                png = base64.b64decode(content[1]["data"], validate=True)
                assert png.startswith(b"\x89PNG\r\n\x1a\n")
                assert struct.unpack_from(">II", png, 16) == (1280, 1000)
                if name == "evaluate_sculta":
                    assert png == (work / "Edited/Ansichten.png").read_bytes()
            return text

        try:
            init = send("initialize", dict(protocolVersion="2025-11-25", capabilities={},
                                           clientInfo=dict(name="portable", version="1")))
            assert init["serverInfo"]["name"] == "revsculta" and "tools" in init["capabilities"]
            send("notifications/initialized", {}, notify=True)
            assert "27 parts" in call("open_model", path=camera)
            assert "Hit part ID 8," in call("views", natural=True, pickX=144, pickY=150)
            code = call("read_sculta", parts=[8]).replace("box(19, 1, 8)", "box(22.8, 1, 8)")
            assert "box(22.8, 1, 8)" in code
            call("stage_sculta", action="put", module="Diffuser", replaceParts=[8], code=code)
            report = call("evaluate_sculta", useDraft=True, saveAs="Edited")
            assert "27 parts" in report and "Sculta validation passed" in report, report
            assert "box(22.8, 1, 8)" in (work / "Edited/Modell.sculta").read_text(encoding="utf-8")
            assert "27 parts" in call("open_model", path="Edited/Modell.glb")
            p.stdin.close()
            assert p.wait(timeout=15) == 0
        finally:
            timeout.cancel()
            if p.poll() is None:
                p.kill()


def convert(source, count, *options):
    script = Path(cli("--convert", source, "Converted models", *options))
    assert script.name == "Modell.sculta" and script.parent.parent.samefile(work / "Converted models")
    assert script.with_name("LLM.md").is_file()
    notes = script.with_name("Hinweise.txt").read_text(encoding="utf-8")
    summary = f"{count} {'part' if count == 1 else 'parts'} ·"
    assert any(line.startswith(summary) for line in notes.splitlines()), (source, notes[:500])
    return script.read_text(encoding="utf-8")


with tempfile.TemporaryDirectory(prefix="RevSculta café ") as folder:
    work = Path(folder).resolve()
    assert "--convert" in cli("--help")
    check_mcp(setup())
    assert "pipe(" in convert(root / "examples/Halter.glb", 2)
    assert "extrude2d(" in convert(root / "examples/Prisma.mesh", 1)
    convert("Edited/Modell.glb", 27)
    samples = root / "tests/samples"
    for name, count in {
        "gltf-gruppen.gltf": 2, "mesh-groups.mesh.xml": 2, "mesh-ogre.mesh": 1,
        "mesh-surfaces.mesh": 2, "mesh-volumes.mesh": 1, "surface-groups.obj": 3,
        "surface-parts.stl": 2, "surface-quad.ply": 1, "surface-tetra.off": 1, "loose.obj": 1,
    }.items():
        convert(samples / name, count)
    source = "Split pièces.obj"
    shutil.copyfile(samples / "loose.obj", work / source)
    code = convert(source, 2, "--split", "--mesh-only", "--external", "--ground",
                   "--y-up", "--unit=cm", "--scale=1.5")
    assert code.count('load("meshes/') == 2 and 'units("cm")' in code
    assert "massstab = 1.5" in code and "rot(90, 0, 0)" in code and "-boden" in code
    cli("--convert", source, "Invalid", "--scale=0", expected=1)
    assert not (work / "Invalid").exists()
    print("Portable CLI, headless MCP, engine, GLB round trip and import formats passed.")
