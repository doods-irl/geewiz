## Installing Geewiz

The editor includes a private .NET 10 runtime. A Vulkan-capable GPU and driver are required. These builds are unsigned and the Mac apps are not notarized. The automated checks exercise the editor's project tools on each platform. They do not verify GPU rendering.

- **Linux x86-64** on Ubuntu 24.04, run `sudo apt install ./Geewiz-linux-x64.deb` and launch Geewiz from the applications menu. On other distributions extract `Geewiz-linux-x64.tar.gz`, keep Runtime next to Editor and run `geewiz/Editor/Geewiz.Editor`. Install the Vulkan loader, OpenAL, X11 libraries, ICU, OpenSSL 3 and the shader tools below.
- **Apple Silicon** uses `Geewiz-osx-arm64.dmg`. **Intel Mac** uses `Geewiz-osx-x64.dmg`. Install the LunarG Vulkan SDK with the system-wide Vulkan loader, MoltenVK and shader tools. Drag Geewiz into Applications. The launcher also searches /opt/homebrew/bin and /usr/local/bin for tools.
- **Windows x86-64** uses `Geewiz-win-x64.exe`. Install the LunarG Vulkan SDK and run the per-user installer. Launch Geewiz from Start.

Check that `glslc` and `glslangValidator` are on your PATH before launching. The Debian package installs these dependencies. Verify downloads against SHA256SUMS. Sample projects and licensed asset packs are excluded.
