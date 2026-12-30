"""Fetch the pinned, official Sculta CLI. Never run or unpack an unverified archive."""
from pathlib import Path
import hashlib
import io
import os
import shutil
import tarfile
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
RELEASE = "https://github.com/wrong-nebula/sculta/releases/download/v0.6.0/"
TARGETS = {
    "linux-x64": ("linux-x86_64-musl", "60230f20dfc6f1474a45084d6529aa972d3f99ad74d78e13446e5ce0f9fa7345"),
    "linux-arm64": ("linux-aarch64-musl", "2edbd316c7a6b708b5ac2cd50cb06b39f0a119665d3c587fabc2d779fdab9ecf"),
    "osx-x64": ("macos-x86_64", "d705177a11afb075b68c1b2735539dc9437a351119fc536683bd3f4341aebc1a"),
    "osx-arm64": ("macos-aarch64", "11931dc683487fd4a494975b23c4d63b44dd5b50ab285766d333528525a4b148"),
}

def install(target, folder):
    name, digest = TARGETS[target]
    archive = ROOT / ".build" / "engines" / ("sculta-" + name + ".tar.gz")
    archive.parent.mkdir(parents=True, exist_ok=True)
    if archive.is_file():
        data = archive.read_bytes()
    else:
        with urllib.request.urlopen(RELEASE + archive.name, timeout=100) as response:
            data = response.read(16 * 1024 * 1024)
    if hashlib.sha256(data).hexdigest() != digest:
        raise ValueError(f"{archive.name} failed SHA-256 verification")
    if not archive.is_file():
        archive.write_bytes(data)
    folder.mkdir(parents=True, exist_ok=True)
    dest = folder / "sculta"
    with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as package:
        member, = [m for m in package if m.isfile() and Path(m.name).name == "sculta"]
        with package.extractfile(member) as src, dest.open("wb") as out:
            shutil.copyfileobj(src, out)
    dest.chmod(0o755)
    print(f"{target} verified Sculta 0.6.0 ({dest.stat().st_size:,} bytes)", flush=True)

if __name__ == "__main__":
    for rid in TARGETS:
        install(rid, ROOT / ".build" / "engines" / rid)
