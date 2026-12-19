## Installing Geewiz

These packages include .NET 10, the Vulkan loader, both shader compilers and, on Mac, MoltenVK. You do not need the Vulkan SDK, a .NET installation or changes to PATH. Keep the installed directories together. Standalone games exported by the packaged editor include the same graphics tools.

- **Linux x86-64** on Ubuntu 24.04, run `sudo apt install ./Geewiz-linux-x64.deb` and launch Geewiz from the applications menu. On other distributions extract `Geewiz-linux-x64.tar.gz` and run `geewiz/Editor/Geewiz.Editor`. The archive assumes a compatible desktop with X11 or XWayland, ICU, OpenSSL 3, standard C++ libraries and OpenAL for audio.
- **Apple Silicon** uses `Geewiz-osx-arm64.dmg`. **Intel Mac** uses `Geewiz-osx-x64.dmg`. Drag Geewiz into Applications. A Metal-capable Mac is required.
- **Windows x86-64** uses `Geewiz-win-x64.exe`. Run the per-user installer and launch Geewiz from Start.

Windows and Linux require a Vulkan-capable GPU with its vendor or OS graphics driver installed. Geewiz leaves system drivers unchanged. These preview builds are unsigned and the Mac apps are not notarized. Verify downloads against SHA256SUMS. Sample projects and licensed asset packs are excluded.

The package checks load Vulkan, compile fresh shaders with an empty PATH and round-trip a project on each platform. They do not exercise physical GPU rendering. To check the bundled tools yourself, run the editor executable with `--check-graphics-runtime`.
