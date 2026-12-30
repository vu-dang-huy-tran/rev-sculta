"""Publish a self-contained RevSculta Linux tarball or macOS app ZIP."""
import argparse
import json
from pathlib import Path
import plistlib
import shutil
import stat
import struct
import subprocess
import sys
import tarfile
import tempfile
import xml.etree.ElementTree as ET
import zipfile

from sculta import ROOT, TARGETS, install

PROJECT = ROOT / "desktop/RevSculta.Desktop.csproj"
NAME = "RevSculta"


def icons():
    """Read the repository ICO's PNG frames without a platform graphics API."""
    data = (ROOT / "src/Assets/RevSculta.ico").read_bytes()
    frames = {}
    for i in range(struct.unpack_from("<H", data, 4)[0]):
        width, height, size, offset = struct.unpack_from("<BB6xII", data, 6 + 16*i)
        frame = data[offset:offset+size]
        if width == height and frame.startswith(b"\x89PNG\r\n\x1a\n"):
            frames[width or 256] = frame
    return frames


def mac_bundle(app, frames):
    resources = app / "Contents/Resources"
    resources.mkdir(parents=True, exist_ok=True)
    types = {16: b"icp4", 32: b"icp5", 64: b"icp6", 128: b"ic07", 256: b"ic08"}
    chunks = b"".join(struct.pack(">4sI", types[n], len(png)+8) + png
                      for n, png in frames.items() if n in types)
    (resources / "RevSculta.icns").write_bytes(struct.pack(">4sI", b"icns", len(chunks)+8) + chunks)
    version = ET.parse(PROJECT).findtext("PropertyGroup/Version")
    info = dict(CFBundleName=NAME, CFBundleDisplayName=NAME, CFBundleExecutable=NAME,
                CFBundleIdentifier="org.revsculta.RevSculta", CFBundlePackageType="APPL",
                CFBundleInfoDictionaryVersion="6.0", CFBundleIconFile="RevSculta.icns",
                CFBundleShortVersionString=version, CFBundleVersion=version,
                NSHighResolutionCapable=True, NSPrincipalClass="NSApplication")
    (app / "Contents/Info.plist").write_bytes(plistlib.dumps(info))


def licenses(target, out):
    """Use the precise runtime and library versions recorded by dotnet restore."""
    assets = json.loads((PROJECT.parent / "obj/project.assets.json").read_text(encoding="utf-8-sig"))
    roots = [Path(p) for p in assets["packageFolders"]]
    framework = ET.parse(PROJECT).findtext("PropertyGroup/TargetFramework")
    packages = {}
    for key, items in assets["targets"][f"{framework}/{target}"].items():
        if items.get("native") or any(p.endswith(".dll") for p in items.get("runtime", {})):
            packages[key.split("/")[0]] = assets["libraries"][key]["path"]
    runtime = f"Microsoft.NETCore.App.Runtime.{target}"
    downloads = assets["project"]["frameworks"][framework]["downloadDependencies"]
    spec = next(item for item in downloads if item["name"] == runtime)
    version = spec["version"].strip("[]").split(",")[0]
    packages[runtime] = f"{runtime.lower()}/{version}"

    out.mkdir(exist_ok=True)
    shutil.copyfile(Path(__file__).with_name("Inter-OFL.txt"), out / "Inter-OFL.txt")
    mit = []
    for name, relative in packages.items():
        package = next((base / relative for base in roots if (base / relative).is_dir()), None)
        if package is None:
            raise FileNotFoundError(f"Missing restored NuGet package {relative}")
        metadata = ET.parse(next(package.glob("*.nuspec"))).find("{*}metadata")
        # Avalonia and several supporting libraries declare MIT in their
        # NuGet metadata without shipping a standalone license file.
        if metadata.findtext("{*}license") == "MIT":
            owner = metadata.findtext("{*}copyright") or metadata.findtext("{*}authors")
            mit.append(f"{name} {metadata.findtext('{*}version')} — {owner}")
        for notice in package.iterdir():
            if notice.is_file() and notice.name.upper().startswith(("LICENSE", "THIRD-PARTY-NOTICES")):
                shutil.copyfile(notice, out / f"{name}-{notice.name}")
    license_text = next(out.glob(f"{runtime}-LICENSE*")).read_text(encoding="utf-8-sig")
    terms = license_text[license_text.index("Permission is hereby granted"):]
    (out / "MIT-packages.txt").write_text("MIT License\n\n" + "\n".join(mit) + "\n\n" + terms,
                                         encoding="utf-8")


def executable(path):
    return path.name in (NAME, "sculta", "createdump") or path.suffix in (".so", ".dylib")


def sign(app):
    if sys.platform != "darwin":
        print("Cross-published macOS bundle. Build on a Mac for ad-hoc signing and verification.")
        return
    # Sign native code from the inside out. The final bundle signature
    # covers the single-file app host and seals the resources.
    command = ["codesign", "--force", "--sign", "-", "--timestamp=none"]
    for path in sorted((app / "Contents/MacOS").rglob("*")):
        if path.is_file() and executable(path) and path.name != NAME:
            subprocess.run([*command, path], check=True)
    subprocess.run([*command, app], check=True)
    subprocess.run(["codesign", "--verify", "--deep", "--strict", "--verbose=2", app], check=True)


def archive(folder, output, mac):
    # Explicit Unix metadata also makes packages built on Windows executable.
    if mac:
        with zipfile.ZipFile(output, "w") as package:
            for path in sorted(folder.rglob("*")):
                entry = zipfile.ZipInfo.from_file(path, path.relative_to(folder))
                entry.create_system = 3
                if path.is_dir():
                    entry.external_attr = ((stat.S_IFDIR | 0o755) << 16) | 0x10
                    package.writestr(entry, b"")
                else:
                    mode = 0o755 if executable(path) else 0o644
                    entry.external_attr = (stat.S_IFREG | mode) << 16
                    package.writestr(entry, path.read_bytes(), compress_type=zipfile.ZIP_DEFLATED)
    else:
        def metadata(entry):
            entry.uid = entry.gid = 0
            entry.uname = entry.gname = "root"
            entry.mode = 0o755 if entry.isdir() or executable(Path(entry.name)) else 0o644
            return entry

        with tarfile.open(output, "w:gz", compresslevel=6) as package:
            package.add(folder / NAME, arcname=NAME, filter=metadata)


def build(target, no_restore):
    mac = target.startswith("osx-")
    dist = ROOT / "dist"
    dist.mkdir(exist_ok=True)
    filename = f"{NAME}-{target}" + (".zip" if mac else ".tar.gz")
    with tempfile.TemporaryDirectory(prefix="package-", dir=dist) as temp:
        stage = Path(temp) / "bundle"
        app = stage / "RevSculta.app"
        program = app / "Contents/MacOS" if mac else stage / NAME
        command = ["dotnet", "publish", PROJECT, "-c", "Release", "-r", target,
                   "--self-contained", "true", "-p:PublishTrimmed=false", "-p:DebugType=None",
                   "-o", program]
        if mac:
            # Keep managed assemblies inside the .NET host. Everything under
            # Contents/MacOS must be independently signable native code.
            command.extend(["-p:PublishSingleFile=true", "-p:EnableSingleFileAnalyzer=false"])
        if no_restore:
            command.append("--no-restore")
        subprocess.run(command, cwd=ROOT, check=True)
        install(target, program / "engine")
        for required in (NAME, "Guide.md", "examples/Camera-Unnamed.glb",
                         "engine/LICENSE-sculta.txt", "engine/sculta"):
            if not (program / required).is_file():
                raise FileNotFoundError(program / required)
        if not mac and not (program / "RevSculta.dll").is_file():
            raise FileNotFoundError(program / "RevSculta.dll")
        for path in program.rglob("*"):
            if path.is_file() and executable(path):
                path.chmod(0o755)
        licenses(target, program / "licenses")
        frames = icons()
        if mac:
            mac_bundle(app, frames)
            shutil.copyfile(program / "Guide.md", stage / "Guide.md")
            shutil.copytree(program / "examples", stage / "examples")
            (program / "engine/sculta").rename(program / "sculta")
            resources = app / "Contents/Resources"
            for entry in list(program.iterdir()):
                if entry.is_dir() or not executable(entry):
                    entry.rename(resources / entry.name)
            if any(resources.glob("*.dll")):
                raise RuntimeError("Managed assemblies were not bundled in the app host")
            sign(app)
        else:
            (program / "RevSculta.png").write_bytes(frames[max(frames)])
        output = Path(temp) / filename
        archive(stage, output, mac)
        output.replace(dist / filename)
    print(dist / filename)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", choices=TARGETS)
    parser.add_argument("--no-restore", action="store_true")
    options = parser.parse_args()
    build(options.target, options.no_restore)
