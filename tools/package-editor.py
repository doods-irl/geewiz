"""Build the desktop editor on a native GitHub runner. Run from the repository root."""
from pathlib import Path
import os
import platform
import plistlib
import re
import shutil
import subprocess
import sys
import tempfile


def run(*args):
    subprocess.run(args, check=True)


def runtime(dest, suffix):
    # Keep the shared layout used by script compilation and standalone game export.
    runtimes = subprocess.check_output(["dotnet", "--list-runtimes"], text=True)
    version, path = re.findall(r"Microsoft.NETCore.App (10\.0\.\d+) \[([^\]]+)\]", runtimes)[-1]
    root = Path(path).parent.parent
    dest.mkdir()
    shutil.copy2(root / ("dotnet" + suffix), dest)
    for folder in ("host/fxr", "shared/Microsoft.NETCore.App"):
        shutil.copytree(root / folder / version, dest / folder / version)
    for notice in ("LICENSE.txt", "ThirdPartyNotices.txt"):
        if (root / notice).exists():
            shutil.copy2(root / notice, dest)


def mac(app, output, version):
    with (app / "Contents/Info.plist").open("wb") as f:
        plistlib.dump(dict(CFBundleExecutable="Geewiz", CFBundleName="Geewiz",
                            CFBundleIdentifier="com.geewiz.editor", CFBundlePackageType="APPL",
                            CFBundleVersion=version, CFBundleShortVersionString=version,
                            NSHighResolutionCapable=True), f)
    # Finder starts apps without the user's shell environment.
    launcher = app / "Contents/MacOS/Geewiz"
    launcher.parent.mkdir()
    launcher.write_text("""#!/bin/sh
set -e
cd "$(dirname "$0")/../Resources/Editor"
export PATH="/opt/homebrew/bin:/usr/local/bin:$PATH"
export DYLD_FALLBACK_LIBRARY_PATH="/opt/homebrew/lib:/usr/local/lib:/usr/lib"
exec ./Geewiz.Editor "$@"
""")
    launcher.chmod(0o755)
    (app.parent / "Applications").symlink_to("/Applications")
    run("hdiutil", "create", "-volname", "Geewiz", "-srcfolder", app.parent,
        "-format", "UDZO", output.with_suffix(".dmg"))


def linux(stage, output, version):
    shutil.make_archive(str(output), "gztar", stage / "opt", "geewiz", owner="root", group="root")
    if not shutil.which("dpkg-deb") and not os.environ.get("GITHUB_ACTIONS"):
        print("dpkg-deb unavailable, built only the portable archive")
        return
    stage.chmod(0o755)
    (stage / "DEBIAN").mkdir()
    (stage / "DEBIAN/control").write_text(f"""Package: geewiz
Version: {version}
Architecture: amd64
Maintainer: Geewiz maintainers
Depends: libvulkan1, glslang-tools, glslc, libopenal1, libx11-6, libxcursor1, libxi6, libxrandr2, libxinerama1, libicu74 | libicu72 | libicu76 | libicu78, libssl3t64 | libssl3, libstdc++6, zlib1g
Description: Geewiz game engine and editor
""")
    entry = stage / "usr/share/applications/geewiz.desktop"
    entry.parent.mkdir(parents=True)
    entry.write_text("""[Desktop Entry]
Type=Application
Name=Geewiz
Exec=/opt/geewiz/Editor/Geewiz.Editor
Categories=Development;Graphics;
Terminal=false
""")
    deb = output.with_suffix(".deb")
    run("dpkg-deb", "--root-owner-group", "-Zgzip", "--build", stage, deb)
    run("dpkg-deb", "--info", deb)


def build(stage):
    rid = sys.argv[1]
    system = {"Darwin": "osx", "Linux": "linux", "Windows": "win"}[platform.system()]
    arch = {"arm64": "arm64", "x86_64": "x64", "amd64": "x64"}[platform.machine().lower()]
    if rid != f"{system}-{arch}":
        raise ValueError(f"{rid} requires a matching runner, got {system}-{arch}")
    version = "0.1." + os.environ.get("GITHUB_RUN_NUMBER", "0")
    output = Path("dist").resolve() / ("Geewiz-" + rid)
    output.parent.mkdir(exist_ok=True)
    app = stage / "Geewiz.app"
    root = {"linux": stage / "opt/geewiz", "win": stage / "Geewiz",
            "osx": app / "Contents/Resources"}[system]
    editor = root / "Editor"
    suffix = ".exe" if system == "win" else ""
    run("dotnet", "publish", "src/Geewiz.Editor", "-c", "Release", "-r", rid,
        "--self-contained", "false", "-p:AppHostRelativeDotNet=../Runtime",
        "-p:DebugType=None", "-o", editor)
    runtime(root / "Runtime", suffix)
    for name in ("cimgui", "joltc", "glfw"):
        if not list(editor.glob("*" + name + "*")):
            raise FileNotFoundError(f"Missing native {name} in {editor}")
    exe = editor / ("Geewiz.Editor" + suffix)
    with tempfile.TemporaryDirectory() as scratch:
        project = Path(scratch) / "project"
        project.mkdir()
        manifest = Path("samples/SampleProject/project.json")
        shutil.copy2(manifest, project)
        archive = project.parent / "example.geewiz"
        run(exe, "pack", project, archive)
        run(exe, "unpack", archive, project.parent / "copy")
        if manifest.read_bytes() != (project.parent / "copy/project.json").read_bytes():
            raise ValueError("Packaged editor failed project round trip")
    if system == "linux":
        linux(stage, output, version)
    elif system == "osx":
        mac(app, output, version)
    else:
        compilers = [p for key in ("ProgramFiles(x86)", "ProgramFiles")
                     for p in Path(os.environ[key]).glob("Inno Setup */ISCC.exe")]
        run(max(compilers),
            "/Qp", f"/DSource={root}", f"/DVersion={version}", f"/O{output.parent}",
            f"/F{output.name}", "tools/geewiz.iss")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as tmp:
        build(Path(tmp))
