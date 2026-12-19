"""Stage the graphics runtime only. Never install the SDK on an editor user's machine."""
import hashlib
import tarfile
import os
import plistlib
from pathlib import Path
import shutil
import subprocess
import tempfile
import zipfile

# From https://vulkan.lunarg.com/sdk/files.json. Review the SDK notices when updating.
VERSION = "1.4.370.0"
FILES = {
    "molten": ("MoltenVK-macos.tar",
               "f95765a6229cb7b915990a2890ce12ebe36a730b021545d3d52ae69ce4c4024e"),
    "linux": (f"vulkansdk-linux-x86_64-{VERSION}.tar.xz",
              "bb620dd5874ca198e07aebaff9a5824af6dc15074927dc93c43dc525bf42fdc4"),
    "mac": (f"vulkansdk-macos-{VERSION}.zip",
            "9129b49478ec1712354b67b48bc862875cde6616eb8477a994c41b3d8aac8348"),
    "windows": (f"vulkansdk-windows-X64-{VERSION}.exe",
                "05b984f7279c82b5e4cee9db326ade1f759230fa07a37f5f1f486f158f3a4102"),
    "runtime": (f"VulkanRT-X64-{VERSION}-Components.zip",
                "c6da9e9a9cd77302e93fa4d1c5e1bbe7587abad80108d5dbebebe0d9ee9dd82f"),
}


def download(key, folder):
    name, digest = FILES[key]
    platform = "windows" if key == "runtime" else key
    path = Path(os.getenv("GEEWIZ_SDK_CACHE", folder)) / name
    if not path.exists():
        path.parent.mkdir(parents=True, exist_ok=True)
        url = f"https://sdk.lunarg.com/sdk/download/{VERSION}/{platform}/{name}"
        if key == "molten":
            url = f"https://github.com/KhronosGroup/MoltenVK/releases/download/v1.4.2/{name}"
        subprocess.run(["curl", "-fsSL", "--retry", "3", "-o", path, url], check=True)
    with path.open("rb") as f:
        if hashlib.file_digest(f, "sha256").hexdigest() != digest:
            raise ValueError(f"Unexpected checksum for {name}")
    return path


def unpack(platform, folder):
    archive = download(platform, folder)
    sdk = folder / "sdk"
    if platform == "linux":
        sdk.mkdir()
        subprocess.run(["tar", "-xJf", archive, "-C", sdk], check=True)
        return sdk / VERSION / "x86_64"
    if platform == "mac":
        subprocess.run(["ditto", "-x", "-k", archive, folder], check=True)
        app = next(folder.glob("*.app"))
        info = plistlib.loads((app / "Contents/Info.plist").read_bytes())
        installer = app / "Contents/MacOS" / info["CFBundleExecutable"]
    else:
        installer = archive
    subprocess.run([installer, "--root", sdk, "--accept-licenses", "--default-answer",
                    "--confirm-command", "install", "copy_only=1"], check=True, timeout=600)
    return sdk / "macOS" if platform == "mac" else sdk


def stage_tools(platform, sdk, editor):
    suffix = ".exe" if platform == "windows" else ""
    binaries = sdk / ("Bin" if suffix else "bin")
    for name in ("glslc", "glslangValidator"):
        source = binaries / (name + suffix)
        if name == "glslangValidator" and not source.exists():
            source = binaries / ("glslang" + suffix)
        shutil.copy2(source, editor / (name + suffix))
    if platform == "linux":
        shutil.copy2(sdk / "lib/libvulkan.so.1", editor)
        for tool in ("glslangValidator", "glslc"):
            deps = subprocess.check_output(["ldd", editor / tool], text=True,
                                           env=dict(os.environ, LD_LIBRARY_PATH=str(sdk / "lib")))
            for line in deps.splitlines():
                name = line.strip().split()[0]
                if (sdk / "lib" / name).is_file():
                    shutil.copy2(sdk / "lib" / name, editor)
    elif platform == "mac":
        shutil.copy2(sdk / "lib/libvulkan.1.dylib", editor)
        # Silk and GLFW use different spellings of the loader name.
        (editor / "libvulkan.dylib").symlink_to("libvulkan.1.dylib")
        with tarfile.open(download("molten", sdk.parent)) as archive:
            prefix = "MoltenVK/MoltenVK/dynamic/dylib/macOS/"
            for name in ("libMoltenVK.dylib", "MoltenVK_icd.json"):
                (editor / name).write_bytes(archive.extractfile(prefix + name).read())
            (editor / "VulkanNotices/MoltenVK-LICENSE").write_bytes(archive.extractfile("MoltenVK/LICENSE").read())
        subprocess.run(["lipo", editor / "libMoltenVK.dylib", "-verify_arch", "x86_64", "arm64"], check=True)
        for binary in ("glslc", "glslangValidator", "libMoltenVK.dylib", "libvulkan.1.dylib"):
            subprocess.run(["otool", "-L", editor / binary], check=True)


def bundle(system, editor, exe):
    platform = {"linux": "linux", "osx": "mac", "win": "windows"}[system]
    notices = editor / "VulkanNotices"
    notices.mkdir()
    # The Windows SDK installer rejects DOS short paths such as RUNNER~1.
    with tempfile.TemporaryDirectory(dir=os.getenv("RUNNER_TEMP")) as tmp:
        folder = Path(tmp).resolve()
        sdk = unpack(platform, folder)
        stage_tools(platform, sdk, editor)
        # The SDK ships combined and per-component notices. Preserve their directory structure.
        base = folder / "sdk"
        for item in base.rglob("*"):
            if item.is_file() and item.suffix.lower() in (".txt", ".md", ".html", ".rst", "") and (
                    item.name.lower().startswith(("license", "copyright", "notice", "copying"))
                    or "license" in item.name.lower() or "licenses" in item.parent.name.lower()):
                target = notices / item.relative_to(base)
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(item, target)
        if not any(notices.iterdir()):
            raise RuntimeError("SDK distribution notices missing")
        if platform == "windows":
            with zipfile.ZipFile(download("runtime", folder)) as rt:
                for name, dest in [("x64/vulkan-1.dll", editor), ("VulkanRT-License.txt", notices)]:
                    (dest / Path(name).name).write_bytes(rt.read(f"{Path(rt.filename).stem}/{name}"))
    env = dict(os.environ, PATH="")
    for key in ("VULKAN_SDK", "VK_DRIVER_FILES", "VK_ICD_FILENAMES", "LD_LIBRARY_PATH", "DYLD_LIBRARY_PATH"):
        env.pop(key, None)
    if platform == "mac":
        env["DYLD_LIBRARY_PATH"] = str(editor)
    subprocess.run([exe, "--check-graphics-runtime"], env=env, check=True, timeout=90)
