# Vulkan backend: design

**Vulkan is now the only renderer** (December 2026): the window, the editor's interface and every view draw with Vulkan, and the OpenGL code is gone. See [Vulkan only](#vulkan-only-december-2026) for how it fits together. The sections before it are the history of the port, written while OpenGL was still the reference; their names for OpenGL classes (`GlGraphics`, `VulkanGameTexture`, `GEEWIZ_RENDERER`) no longer exist.

## Where rendering meets the rest of the engine

Everything that draws goes through three types in `Geewiz.Editor.Api/Graphics/Graphics.cs`:

| Type | What it is | Size today |
|---|---|---|
| `IGraphics` | Makes render textures; reports pixel density | 2 members |
| `RenderTexture` | An offscreen picture: `Render(width, height, draw)` runs a frame into it; the editor shows it with `Gui.Viewport` | 4 members |
| `IRenderContext` | One frame's drawing: `DrawMesh`, `DrawMeshInstanced`, `DrawLines`, `RenderShadowMap`, `RenderLocalShadows`, `DrawSky`, `DrawSkyFog`, `DrawParticles`, `DrawOutlines`, `CaptureProbe`, `CapturePlanar`, `PrepareScreenReflections`, `PostProcess`, and so on | About 20 calls |

`SceneRenderer` (Builtins) decides what to draw and calls these. It knows nothing of OpenGL. The OpenGL implementation is `GlGraphics` in `Geewiz.Editor/Graphics`: 15 files, about 6,700 lines, about 1,500 GL calls and 47 GLSL programs. Some of those programs are generated, like the surface shaders built from `.shader` files and shader graphs. Others are fixed, like post-processing, sky, clouds, fog and particles.

The editor's own interface is ImGui drawn with OpenGL. It shows a scene by drawing the render texture's GL texture as an image.

## The plan in one paragraph

Add `VkGraphics : IGraphics` and `VkRenderTexture : RenderTexture` that render the scene with Vulkan into an image whose memory is exported (`VK_KHR_external_memory_fd`). The OpenGL side imports the same memory as a texture (`GL_EXT_memory_object_fd`) and shows it with ImGui as now. GPU semaphores shared the same way (`VK_KHR_external_semaphore_fd` with `GL_EXT_semaphore_fd`) order the two. The editor, its window, its UI and every panel stay on OpenGL. Only the scene's pictures move. A setting picks the backend, and OpenGL remains the fallback wherever Vulkan or the sharing extensions are missing (for example, macOS has no Vulkan without MoltenVK). Later, a built game can present a Vulkan swapchain directly and drop OpenGL entirely.

## Why share images with OpenGL rather than move everything to Vulkan at once

- The editor UI (ImGui with Silk.NET's OpenGL controller), the gizmo and line overlays, and texture previews all use OpenGL today. Porting them first would delay any visible result by weeks.
- Each OpenGL pass can be replaced one at a time behind the same `IRenderContext` call. The OpenGL backend stays as the reference to compare pictures with.
- The NVIDIA driver on this machine supports all four sharing extensions. lavapipe, the CPU fallback, supports the Vulkan side, so offscreen tests can run without a graphics card.

## Pieces to build

1. **Device and memory.** Instance, physical device, one graphics queue plus a compute queue where there is one. Allocate memory in large blocks and sub-allocate it, rather than one allocation per buffer. A staging ring for uploads.
2. **Frames in flight.** Two frames, each with its own command buffers, descriptor pools and upload ring. Keep "this frame's" data in per-frame buffers instead of calling `glUniform*` per draw.
3. **Shaders.**
   - The generator in `Shaders` writes GLSL 3.30 with loose uniforms. It gains a second output: GLSL 4.50 with uniform blocks (per-frame lighting and fog, per-material properties) and push constants (per-draw matrices).
   - Compilation to SPIR-V happens at runtime with shaderc, because `.shader` files and graphs are edited live. Results are cached on disk by a hash of the text.
   - The fixed programs (post, sky, fog) are compiled the same way.
4. **Pipelines.** One pipeline per (shader, blend, cull, render pass) combination, made on first use and cached; Vulkan can save the cache to disk. Blend and cull come from `ShaderBlend`/`ShaderCull`, which already exist.
5. **Resources.** Meshes become vertex and index buffers with the same layout as `GpuOf(mesh)`, including instancing and tree anchors. Textures, cube maps and 3D textures (probes, clouds) become images. Render targets cover the post chain's roughly 30 passes; a small frame graph manages their transitions.
6. **Passes, in order of value.** Main pass and sun shadows, then post (tonemapping, bloom, colour grading, temporal anti-aliasing, screen shaders), then sky, clouds and fog, then particles, reflections and probes. Until a pass is ported, its effect is simply missing in Vulkan mode; the OpenGL mode keeps everything.
7. **Sharing with OpenGL.** Export the final colour image and two semaphores. OpenGL waits on "Vulkan finished" before ImGui draws the image, and signals "OpenGL done" before Vulkan reuses it.

## What Vulkan then makes possible

- **Compute:** light probes relit every frame on the GPU instead of the CPU relight; GPU culling and level-of-detail choice for instanced trees; screen-space lighting in one compute pass; particle simulation without transform feedback.
- **Ray tracing (`VK_KHR_ray_query`):** sun and area-light shadows traced against the real geometry, which fixes the one-shadow-map limit of glowing lights; probe updates with real rays; reflection rays where screen-space reflections miss.
- **Async compute:** cache updates overlapping the shadow and main passes.

## Milestones

| | Goal | Done when |
|---|---|---|
| M0 | Offscreen prototype | One lit mesh drawn by Vulkan to an image and saved, beside the same scene drawn by OpenGL. **Done:** `src/Geewiz.Vulkan/VkOffscreen.cs`; `Vulkan Test.scene` matches OpenGL to a mean of 0.76/255 (edges only differ); runs on the RTX 3080 and on lavapipe |
| M1 | Shared image | The Game view shows a Vulkan-drawn scene (meshes, sun lighting, no shadows) through ImGui. **Done:** `GEEWIZ_RENDERER=vulkan` draws the Game view with `VkSceneRenderer` (persistent pipeline, mesh cache, one frame in flight) into an image whose memory and two semaphores OpenGL imports (`VulkanGameTexture`); same card found by device UUID; read-back fallback otherwise (`GEEWIZ_VULKAN_COPY=1` forces it). Opaque meshes only: sky, textures, shadows, water, transparency and post are later milestones |
| M2 | Surface shaders | Every built-in surface shader and shader graph compiles for Vulkan; materials and instancing draw. **Done:** the OpenGL renderer's own generated GLSL is compiled unchanged with `glslangValidator -R` (relaxed Vulkan rules: loose uniforms become one block a stage), cached in `~/.cache/geewiz/spirv`; `Spirv.cs` reads each stage's block layout, textures and locations and rewrites bindings (0 vertex block, 1 fragment block, then one per texture name) and fragment input locations to agree; `VkMaterial` makes the pipeline (blend, cull, depth write); `VulkanContext` fills uniforms by name as `GlGraphics.DrawMesh` does; `VkTextures` uploads with mipmaps and gives stand-ins (black, or "lit" for depth comparisons) to the samplers later milestones fill. All 27 built-in surface shaders and the sample graph build; the Vulkan Test scene is pixel-identical to OpenGL; Island draws its real materials |
| M3 | Shadows and post | Cascaded sun shadows, lamp cube maps, HDR, bloom, colour grading, tone mapping and FXAA are implemented. Temporal reconstruction and the remaining effects are still open. |
| M4 | Parity | In progress. Atmospheric sky, temporal clouds, cloud shadows, sky fog, planar water reflections, volumetric fog and baked diffuse light probes are implemented. Screen-space reflections, cubemap reflection probes and particles remain. |
| M5 | Beyond OpenGL | GPU probe relight in compute; ray-query shadows where the hardware has them |

## M3 rendering path

Select Vulkan with `GEEWIZ_RENDERER=vulkan`. OpenGL remains the default. `VulkanContext` records a frame and snapshots the live part of each shadow instance array before the scene renderer reuses it.

1. `VkPasses.cs` draws up to four directional cascades into a D32 array and up to four local lights into D32 cubes. The maps use the resolutions chosen by the scene renderer. Each light reuses transform uploads between faces. Frustum tests skip batches outside each face. Alpha masks cut out cards. The light views preserve the UV convention of the shared shadow samplers and remap clip Z to Vulkan depth. Lamp depth stores radial distance divided by range.
2. `VkSceneRenderer` renders the scene to linear RGBA16F when post is enabled. Material draws receive the real maps, cascade parameters, lamp indices and per-object shadow switch. Without post the shaders output display colour and the final pass copies it.
3. Bloom extracts highlights and filters horizontally and vertically at half resolution. The composite applies fixed exposure compensation, bloom tint, vignette, white balance, colour filter, post exposure, contrast, saturation, neutral or ACES tone mapping, lift/gamma/gain and display encoding. FXAA runs on that display colour. Fullscreen targets omit depth. The exported RGBA8 target and the readback path use the same final pass.
4. A frame fence protects reuse. Shadow images are replaced when layer counts or resolutions change. Screen images are reused at matching sizes.

### Measuring a frame

Set `GEEWIZ_CAMERA_BENCHMARK=FXAA` and `GEEWIZ_LOG_FPS=1` for a player capture. For Vulkan, `VkTiming.cs` reads timestamps after the existing frame fence on supported queues. The path ignores 60 warmup submissions and measures 180. The GPU intervals cover the shadow maps, sky and cloud reconstruction, scene (including full-resolution sky compositing) and post commands. The OpenGL host's profiler cannot time the Vulkan command buffer. Use the player frame logs to include CPU work and presentation.

The December 2026 Island check ran on an RTX 3080 at 3200 × 1800. The GPU median and p95 were 7.98 and 9.83 ms on Vulkan, 11.93 and 14.98 ms on OpenGL. The Vulkan pass means were 4.86 ms for shadows, 2.89 ms for geometry and uploads, and 0.39 ms for post. The last two-second player sample was 52 fps on Vulkan and 60 fps on OpenGL. Check cost again after the sky and reflections are in place. These samples cover different effects and do not establish a speedup.

### Coverage and limits

Run `dotnet test tests/Geewiz.Editor.Tests --filter FullyQualifiedName~Vulkan`. On Linux, set `VK_DRIVER_FILES=/usr/share/vulkan/icd.d/lvp_icd.json` to exercise lavapipe when installed at that path. The pass tests read pixels for sun and lamp occlusion, receiving disabled, empty maps, HDR highlights, bloom and resizing. Check Lights and Island in the player for visual changes.

TAA currently uses FXAA without jitter or history. Automatic exposure uses fixed compensation. The OpenGL bloom pyramid, terrain horizon maps, rain cover, LUTs, user screen shaders and other advanced screen effects remain separate work. See M4 for the remaining scene passes.

## M4 sky and clouds

Both renderers use the GLSL programs in `SkyShaderCode.cs`. Vulkan records the sky after shadow rendering. The atmosphere pass draws at `SkyScale` and outputs cloud radiance and transmission alongside clear-sky radiance and cloud distance. The temporal pass reprojects with camera motion and wind, filters the clouds and combines them with the current sky. Full-resolution compositing draws the sun, stars and planetary bodies before geometry. Materials use the same 3D noise and weather map for cloud shadows.

Each target owns its history. Temporal rendering uses six reduced-resolution RGBA16F images (48 bytes per reduced pixel), or two images with history disabled. A static view can reuse the filtered clouds after 16 samples. A skipped sky, resize, camera cut, significant weather change or gap over 250 ms resets accumulation. Set `GEEWIZ_CLOUD_HISTORY=0` to disable it or `GEEWIZ_CLOUD_REFERENCE=1` for the expensive 1024-step reference. This history applies only to clouds.

### December 2026 checks before planar reflections

- Cloud Presets at noon, 3200 × 1800. The sky crop at (250, 0), 2950 × 650 pixels, had a mean absolute channel difference of 0.128% of full scale across the two captures. Water reflections and distant haze still differ. Island shows a darker jetty and less glare on Vulkan.
- Island, FXAA, RTX 3080, same camera path and warmup as M3. GPU median and p95 were 10.68 and 12.47 ms on Vulkan and 11.66 and 14.67 ms on OpenGL. Vulkan means were 4.83 ms shadows, 1.83 ms sky and cloud passes, 3.71 ms scene and 0.46 ms post.
- The last two-second player samples were 43 fps Vulkan and 58 fps OpenGL. Measure CPU submission, fence waits and presentation separately before switching defaults. The Vulkan Game view still shares its output with the OpenGL host.
- `VulkanSkyTests` checks orientation, visible clouds, the 16-frame cache transition and skipped skies. Include `CloudHistoryTests` for shared rejection rules.

## M4 planar water and sky fog

The scene selects the nearest eligible water surface. Vulkan records the mirrored view separately using the existing reflected camera and LOD selection. The pass runs after shadows, before the main sky. Both views share shadow maps and material pipelines. The mirror has its own reduced-resolution sky without temporal accumulation. A negative viewport height corrects the winding and UV orientation. The surface shader discards fragments below the clip height.

One reusable HDR target runs at half width and height, or a quarter with low-resolution reflections enabled (minimum 64 per dimension). The main water shader samples the mirror at LOD 0.5, so only one extra mip level is generated. No capture runs when the view has no eligible water.

Sky fog uses the same shader as OpenGL. The pass blends fog at the far distance after the sky composite, before scene geometry. Lights uses exponential-squared fog. Fog Demo disables ordinary fog and uses a global volumetric effect. Its illuminated haze is covered by the volumetric pass below.

### December 2026 checks with planar reflections before volumetric fog

- Island, RTX 3080, 3200 × 1800, FXAA, 60 warmup and 180 measured frames. GPU median and p95 were 12.19 and 14.59 ms Vulkan, 12.05 and 14.34 ms OpenGL. Vulkan mean times were 5.05 ms shadows, 1.58 ms planar, 1.82 ms main sky, 3.67 ms scene and 0.39 ms post.
- Last two-second player samples were 35 fps Vulkan (15.6 ms CPU) and 60 fps OpenGL (9.2 ms CPU). Investigate CPU recording and GPU overlap, including the single frame fence and host handoff, before switching defaults.
- Island and Cloud Presets show reflected sky and geometry. The Island jetty remains dark. Check reflection probes and light shafts separately.
- `VulkanPlanarTests` checks clipping, reflection orientation, resize and disabled sampling. `VulkanSkyTests` includes a far-distance and foreground occlusion check for linear fog.

## M4 volumetric fog and baked diffuse probes

The camera records a fog pass when global density is positive or local fog volumes are present. The main pass then preserves its D32 depth attachment. A barrier makes that depth readable at the fragment stage. Scenes without fog and the planar capture retain the discard path.

1. March rays at half width and height to the visible depth, using the configured step count, height falloff, up to eight box or sphere volumes, sun cascades, cloud attenuation, ambient illumination and up to eight point or spot lights.
2. Store scattered RGB light and transmission in RGBA16F. At full resolution, integrate distant haze to the pixel's own depth and combine the scene as `scattered + transmission * scene` before bloom and grading. Both renderers use `FogShaderCode.cs`.
3. Vulkan uses the depth left by scene geometry. OpenGL can additionally draw transparent water sheets into a separate depth copy. Check that difference when porting screen-space effects.

`VkProbeGrid.cs` uploads the CPU-combined directional lighting as a filtered RGBA16F volume. RG16F visibility tiles reduce leakage through walls. The two uploads track separate revisions so sky or sun changes can reuse baked visibility. Fog samples the average coefficient and materials use the directional coefficients. Mirrored draws skip the visibility lookup. This covers diffuse light probes. Specular cubemap capture remains open.

### December 2026 checks with volumetric fog

RTX 3080, 3200 × 1800, FXAA, 60 warmup frames followed by 180 timed frames per scene. Measurements preceded the diffuse probe integration.

| Scene | Vulkan GPU median / p95 | OpenGL GPU median / p95 | Vulkan fog mean |
|---|---|---|---|
| Fog Demo | 3.25 / 4.20 ms | 3.32 / 4.37 ms | 1.58 ms |
| Island | 14.38 / 16.46 ms | 11.81 / 14.48 ms | 1.53 ms |

The last Island player samples were 33 fps Vulkan and 60 fps OpenGL. The Vulkan CPU sample was 15.8 ms against 9.3 ms on OpenGL. Profile command recording, frame fence waits and presentation independently. GPU time alone does not account for the gap.

Fog Demo now shows lamp scattering and warm shafts through the columns. Island has warm haze, with visible differences in the jetty and water. After probe integration, Mesh Light Studio showed a mean absolute channel difference of 1.25% of full scale between the two captures. The emissive edges still differ. `VulkanFogTests` covers both local shapes, foreground occlusion, lighting toggles, distant haze, probe updates and removal.

## Frame cost (December 2026)

Before this work the Island benchmark ran at 23–24 ms a frame on Vulkan and 13 ms on OpenGL at 2560 × 1440, although Vulkan's GPU timestamps were lower. Four changes brought Vulkan to 12.4 ms:

1. **Uniform templates.** `VulkanContext` fills a material's uniform blocks once per view, probe and shadow state (`TemplateFor`), and each draw records only a `VkDrawPatch`: instancing, world and normal matrices, level-of-detail fade and properties. `VkDrawSlots` finds those members once per material and writes them into the frame's copy of the template. On the Island, about 10 templates serve about 146 draws per frame. Recording the scene fell from 7.4 to 1.1–2.0 ms. `SharedUniformTemplates_DrawTheSamePicture_AsEveryDrawFillingItsOwn` checks that the pictures are identical with sharing off.
2. **Reused descriptor sets.** The uniform blocks are bound as dynamic uniform buffers, so a set holds only buffers and pictures. Draws with the same material, ring buffers, pass inputs (`InputTable` versions them) and pictures share one set per frame: about 35 made and 260 reused on the Island.
3. **Two frames in flight.** Each slot (`FramesInFlight`) has its own command buffer, fence, ring and descriptor pools. Meshes, staging buffers and replaced pictures freed while a frame is recorded go when that slot comes round again. A full barrier at the start of each frame keeps GPU passes in order across frames (shadow maps, histories and scratch targets are shared); the overlap is the CPU recording while the GPU draws. Resize-time destroys wait for the device to go idle. The Game view alternates two shared pictures: OpenGL shows the frame before, so neither API waits on the other's current frame (one frame of display latency).
4. **Card memory.** Mesh vertex and index buffers now live in device-local memory, filled through staging copies in a per-slot upload command buffer submitted ahead of the frame. The per-frame ring (uniforms, instance matrices) prefers the small device-local, host-visible heap (246 MiB on the RTX 3080 without resizable BAR) and falls back to system memory. This was the largest single gain: in the heavy middle of the camera path, the Vulkan GPU frame fell from 27.5 to 16.9 ms (shadows 7.3 to 2.9, scene 14.2 to 9.7).

| Scene, 2560 × 1440 | Vulkan frame median (p99) | OpenGL frame median (p99) |
|---|---|---|
| Island | 12.43 (23.95) ms | 13.68 (48.44) ms |
| Fog Demo | 2.10 (5.15) ms | 1.94 (7.23) ms |
| Cloud Presets | 5.11 (17.88) ms | 3.33 (13.37) ms |

Cloud Presets is still slower on Vulkan. The cloud march does the same work on both renderers (same shader, resolution, step counts, temporal reuse, noise texture, filtering and storm map), but costs about 0.4–0.5 ms more on Vulkan. Optimising the SPIR-V with `spirv-opt -O` did not change it. An Nsight Graphics GPU Trace (passes are labelled with `VK_EXT_debug_utils` when the loader offers it) shows the march limited by texture and L2 traffic: L2 at 61% of peak, the texture pipe at 45%, an L1 hit rate of 78%. Candidates: the 3D noise image's tiling or mip use from SPIR-V, and fewer or coarser noise fetches. Tracing: `QT_QPA_PLATFORM=offscreen ngfx --activity "GPU Trace Profiler" --exe src/Geewiz.Editor/bin/Release/net10.0/Geewiz.Editor ... --start-after-submits 600 --limit-to-submits 3 --architecture "Ampere GA10x" --metric-set-name "Throughput Metrics" --auto-export` (the Vulkan path never presents, so count submits, not frames; counters need `NVreg_RestrictProfilingToAdminUsers=0`). To profile, set `GEEWIZ_PROFILE_SAVE=<file.json>` on a capture or benchmark run: the profiler's frames are saved with it. The Vulkan path has scopes for recording, slot waits, shadows, planar, sky, scene, fog and post, and counters for templates and descriptor sets. In a benchmark run (`GEEWIZ_BENCHMARK`), `VkTiming` samples GPU timestamps from frame 300, inside the measured stretch.

## Parity pass (December 2026, overnight)

Effects ported to the Vulkan Game view, each reusing the OpenGL renderer's own shaders where it has them (compiled under the relaxed rules), with reads of top-down Vulkan pictures turned where a shader works in OpenGL's y-up texture coordinates. Pictures the surface shaders read with OpenGL coordinates (close-range light, reflections) are kept bottom row first; everything else stays top-down.

- **Temporal anti-aliasing** (`VkTemporal.cs`): OpenGL's jitter sequence and history rules (`GlGraphics.TemporalHistory`, reused as is) and its resolve, with y turned. Histories belong to the view (`VkFrame.HistoryKey`, `VkViewHistory`), not the target: the Game view alternates two shared pictures, and the cloud history was wrongly split between them before this.
- **Particles** (`VkParticles.cs`): CPU systems as instanced quads with OpenGL's shaders; GPU systems simulated by a compute port of the transform-feedback step, in a buffer on the card that the draw reads as instance data.
- **Camera screen shaders** (`VkScreenShaders.cs`): the generated screen shader with its two picture reads turned, after grading and before FXAA; the scene's depth is kept for them. See-through water writes its sheets into the depth (as OpenGL's depth copy does), so outlines don't trace the seabed.
- **Close-range light** (`VkScreenLight.cs`): contact shadows and bounce at the end of a frame for the next frame's surfaces, as OpenGL does.
- **Ambient occlusion** (`VkOcclusion.cs`): OpenGL's occlusion and blur shaders on a G-buffer made from the depth (normals from the depth round each point) instead of drawing the solids again.
- **Depth of field** (`VkDepthOfField.cs`): OpenGL's half-size gather and full-size blend over a distance buffer made from the depth; the bokeh sprites aren't ported yet (bright points keep their light in the gather).
- **Sunbeams** (`VkShafts.cs`) and the **bloom pyramid** (`VkBloom.cs`, seven half-size steps with the scatter blend done in the shader).
- **Screen-space reflections** (`VkSsr.cs`): traced against last frame's depth-made G-buffer and light (with mips), projected with last frame's view so geometry and colour agree; moving objects lag a frame. Water's mirror and these reflections share a texture slot per draw (`VkMaterialDraw.Mirror`).
- **Exposure** (`VkExposure.cs`): automatic exposure and a physical camera's settings and meter, with OpenGL's `ExposureAdaptation`; the light is read back from a small mip two frames late.
- **Grade**: colour lookup tables, film grain, lens vignetting, chromatic aberration, and OpenGL's order (bloom and beams added before exposure).
- Passes carry `VK_EXT_debug_utils` labels for Nsight Graphics and RenderDoc.

All 48 sample scenes captured hidden on both renderers: 36 within 3/255 mean difference, most of the rest down to animation (waves, grass, skylines, a bobbing camera). Island 12.4 ms on Vulkan against 13.1 on OpenGL with everything on. The Island's sunset clouds differed because OpenGL's volumetric fog never set its `uCloudNoise` sampler: it read the wrong unit, saw no clouds, and lit the fog as if the sun were never behind them. Vulkan shaded the fog under the clouds as the shader intends. OpenGL now sets the sampler (GlGraphics.Fog.cs), and the Island matches (4.4/255 overall, 2.5 in the sky), but the golden haze over its clouds is gone on both. Still open: bokeh sprites, motion blur, lens flares and overlays, outlines (`DrawOutlines`), debug lines, Cloud Presets' slower cloud march, and the editor and presentation still running on OpenGL. `VulkanParityTests` covers each ported effect.

## Vulkan only (December 2026)

The editor and player open a Vulkan window (Silk.NET `GraphicsAPI.DefaultVulkan`); nothing uses OpenGL.

| Piece | Where | What it does |
|---|---|---|
| Device | `VkGpu` | One instance and device. With a window it adds the surface's instance extensions (`VkWindowSurface`), makes the surface, picks a queue that draws and presents, and enables `VK_KHR_swapchain`. |
| Window | `VkPresenter` | Swapchain (B8G8R8A8, FIFO with vsync, else mailbox or immediate), remade on resize or when out of date. Three frames in flight, each with its own command buffer, fence and semaphores. A hidden window (`GEEWIZ_HIDDEN_WINDOW=1`: captures, benchmarks, tests) draws into an image of its own and presents nothing, so no compositor can hold it up. `End(capture: true)` reads the frame back for `--capture`. |
| Interface | `VkInterface`, `VulkanImGui` | ImGui's triangles drawn into the window's pass (alpha blended, clipped per draw). Textures are ids: a view's picture (`IdOf(VkTarget)`, sharp or filtered) or a texture asset (`IdOf(Texture)`, uploaded on first use), each with a descriptor set freed after a few unused frames. `VulkanImGui` feeds keyboard, text, mouse and wheel to ImGui as events and uploads the font atlas. |
| Views | `VulkanGraphics`, `VulkanRenderTexture`, `VulkanContext` | Every view (Game, Scene, previews, thumbnails) draws into a `VulkanRenderTexture` of its own, which keeps its histories (clouds, temporal, close-range light, reflections, motion). The interface shows it in the same queue after the scene renderer's submission. |
| Scene renderer | `VkSceneRenderer` | Unchanged in shape. Scratch pictures are kept by name and size, so views of different sizes don't remake them every frame; unused ones go after a few seconds. The plain-mesh path's light has a buffer per frame slot (no wait). |
| Shaders | `RenderShaders` (`Geewiz.Editor/Graphics`) | The effect shaders the OpenGL renderer had, in its style (loose uniforms, y up), compiled under glslang's relaxed rules; the renderer turns their reads and writes for its top-down pictures. |

Added with the switch: editor lines (`VkLines`: grid, gizmos, debug drawing, over the finished picture, tested against the scene's depth or not), ink outlines (`VkInk`: a surfaces pass of normal, depth, ink and shape, then the edge composite), lens flares and motion blur (`VkLens`), dirt, rain and frost on the lens (in the grade, reading the metering image's mip chain), and bokeh sprites in depth of field.

Two shader bugs that OpenGL on NVIDIA hid: `pow` of a negative number (the flare's halo ring, the galaxy band in the night sky) is undefined and comes out NaN from SPIR-V. Both now square instead.

GPU time: `VkSceneRenderer.GpuTimed` reports each frame's timestamps (whole frame as `Scene`, then shadows, probes, planar, sky, objects, fog and screen effects, post) to the profiler as `GPU … (ms)` counters and to a benchmark's numbers.

Benchmarks after the switch (2560 × 1440, Release, hidden window): Island 12.6 ms a frame (GPU 12.1), Cloud Presets 4.6 ms (GPU 4.0), Fog Demo 2.0 ms. With two window frames in flight instead of three, the window's wait and the renderer's added up: Cloud Presets took 6.0 ms.

### Validation and capture

Run a Release build with `GEEWIZ_VULKAN_VALIDATION=1` to request the Khronos validation layer. The engine logs a warning when that layer is unavailable. Set `VK_LOADER_DEBUG=layer` to confirm the loader actually inserts it. Use `VK_LAYER_PATH` if the layer manifest lives outside the standard search path.

```bash
dotnet build Geewiz.sln -c Release
GEEWIZ_VULKAN_VALIDATION=1 dotnet test tests/Geewiz.Editor.Tests -c Release --no-build
GEEWIZ_HIDDEN_WINDOW=1 GEEWIZ_NO_AUDIO=1 GEEWIZ_VULKAN_VALIDATION=1 \
  GEEWIZ_START_SCENE="Assets/Scenes/Island.scene" \
  dotnet run --project src/Geewiz.Editor -c Release --no-build -- \
  --player samples/SampleProject --capture /tmp/geewiz-island.bmp
```

Check the process log for validation errors even after a successful capture. Some errors appear only during shutdown. Omit `GEEWIZ_HIDDEN_WINDOW` to exercise native presentation. Hidden windows bypass the swapchain. Player captures wait for play mode before counting frames. The startup timeout uses elapsed time so high offscreen frame rates cannot exhaust it during script compilation.

### Resource lifetime

The renderer releases outstanding view targets, histories and each frame slot's timestamp pool before the Vulkan device is destroyed. A target without an explicit history key owns its history. With a key, the renderer keeps the history until the view calls `ForgetHistory` or the renderer closes. Both paths release metering and reflection images.

When temporal or indirect lighting history is new, the shader receives a valid current-frame texture with history disabled. Probe and mirror passes clear previous screen-space reflection bindings before drawing, so resizing a view cannot invalidate an image already referenced by a capture.

### Probe lighting and visibility

When the graphics queue supports compute, the scene renderer sends the baked probe coefficients and current sky and sun to `VkProbeRelight.cs`. One 32-lane workgroup per probe evaluates the same 96 directions as `ProbeData.Combine`. The result goes straight to the seven-slab half-float irradiance texture. The cache tracks grid and sun revisions and uses the same 1% lighting threshold as the CPU path. Initial baking, visibility and directional sun-bounce updates still run on the CPU. Grids above 65,535 probes use CPU combination. Set `GEEWIZ_CPU_PROBES=1` before launch to compare.

The CPU keeps quadtree selection, streaming, cell culling, LOD and shadow draws. The main material path batches at least 16 terrain tiles into one compute dispatch and tests individual bounds against all six clip planes. Opaque built-in Grass, Cover, Foliage and Leaves batches of 256–500,000 instances use GPU compaction. Indirect commands and matrices live in the current frame slot. A compute-to-indirect/vertex barrier precedes drawing. This is frustum culling. It does not remove occluded geometry inside the frustum. Set `GEEWIZ_DISABLE_GPU_CULLING=1` to compare direct draws.

Opaque shaders that light after their cut-out (`Shaders.CutoutPrepass`: Leaves, Billboard and Cover) are drawn twice in the scene pass. First their depth is drawn, with a fragment shader that is the same code without its colour write. The driver strips that shader down to the cut-out and fade discards, and its uniforms keep the colour shader's layout, so both share one descriptor set. Then their colour is drawn with depth writes off, so the full lighting runs only for the nearest pixel, and opaque draws behind foliage are rejected early. `gl_Position` is `invariant` in their vertex shader, so both steps reach the same depth. The depth step stops at the first skinned crowd held back for occlusion culling. Set `GEEWIZ_DISABLE_CUTOUT_PREPASS=1` to compare.

### Reconstruction and performance checks

Close-range lighting stores clip W in the contact image's green channel even when only bounce is enabled. GI reads the previous image before contact overwrites it. A depth mismatch rejects history, and motion reduces its weight. Perspective cameras get depth rejection from W. For orthographic cameras W is constant. The fog composite uses the scene depth at the four half-resolution sample positions to keep distant haze off nearby silhouettes. Reflection confidence fades at grazing and discontinuous depth hits.

`GEEWIZ_CAMERA_BENCHMARK=FXAA` holds project render scale constant. Launch the player with `--capture` to exit after the camera path. Report GPU timestamps separately from CPU frame times and avoid validation overhead during timing. In normal play the adaptive scaler drops one isolated outlier per window of eight or more frames when it exceeds twice the mean.

### Scene depth, dynamic uploads and retirement

- Contexts advertising `UsesSceneDepth` consume the original scene depth for post-processing. They skip the CPU instance-solid list and the terrain solid walk unless outlines need terrain occluders. Water sheets are still drawn into depth. Other contexts retain the original solid lists.
- Ink replaces only colour. Fog and shafts receive the original depth separately. SSR reconstructs normals and reciprocal depth after the last scene material reads the preceding history. AO reuses the reconstruction if its inverse matrix, eye and forward vector match. Otherwise AO falls back to its own scratch image.
- A changed texture can reuse an earlier image of the same texture after the replacing frame slot completes. Texture dimensions and format are immutable. Each texture keeps at most one available spare in addition to pending and current images. Scene updates up to 4 MiB use the mapped frame ring. First uploads and larger updates use dedicated staging. Mips are regenerated, and the CPU ocean simulation is unchanged.
- Resized scene-only targets retire with a graphics slot. UI-visible output targets retire with a presenter slot because the UI reads them after scene submission. Both use the same graphics queue. The editor flushes batched interface uploads before submitting the presenter, even on frames with no triangles. The initial font upload runs before any presenter fence exists and remains synchronous.
- The Vulkan parity suite exercises combined ink, fog, shafts, AO and SSR, changing byte and float textures, and UI retirement over multiple frames. Keep both renderer and presenter lifetime tests when changing frame counts or queue ownership.

### Remaining checks

- Exercise resize, minimisation and multi-monitor presentation on other drivers. A native window needs a queue that supports both graphics and presentation to its surface.
- Check clean machines for `glslc` and `glslangValidator` availability. The current shader compilation paths invoke these commands at runtime.
- Run performance benchmarks without validation enabled. A successful sample capture verifies startup and rendering of the captured view, not interactive behaviour over time.

## Audit follow-up (December 2026)

An outside audit of the renderer listed its lower-level weaknesses. What was done about each:

| Finding | Done |
|---|---|
| Swapchain format and colour space taken apart; composite alpha assumed | `VkPresenter.PickSurfaceFormat` takes one of the pairs the surface reports (keeping the one in use while it is offered), `PickCompositeAlpha` one it supports; a format change remakes the window's pass and the interface's pipeline. Tested with made-up surface reports, and on a real swapchain in a virtual KWin (`kwin_wayland --virtual`), resized 30 times. |
| Vulkan tests pass silently without a device | `GEEWIZ_REQUIRE_VULKAN=1` makes a missing device fail them (`tests/Geewiz.Editor.Tests/TestVulkan.cs`). |
| Device-idle waits when things are let go | `VkGpu.Retire`: every submission is numbered, and what is let go is destroyed once a later fence shows the card has finished with it. Pictures, shadow maps, view histories, ink surfaces, screen shaders and the window's old swapchain (a few frames later, for what the presentation engine holds) go this way; only shutdown and read-backs wait. |
| One driver allocation per buffer and image | `VkMemory.cs`: 64 MiB blocks (16 MiB in the small window of card memory the processor sees), per memory type, buffers apart from images, first fit with merged free ranges; anything over half a block gets its own. Processor-visible memory is mapped once. Island holds about 560 MB in 10 driver allocations. Counters: `Vulkan: memory allocations`, `memory in use (MB)`, `memory in blocks (MB)`. |
| TAA has no motion vectors | `IRenderContext.DrawMotion` reports each object drawn; a view remembers where each was last frame (`ObjectMotion`). Objects that moved are drawn into a motion picture (how far each surface moved, in world units) after the scene, tested against its depth; the resolve follows it before projecting with last frame's camera. A box sliding under TAA comes out about half as far from a still one as without. Not covered: instanced copies, and skinned or wind-bent vertices. |
| One full barrier between frames | Measured, not changed: with no barrier at all, Island and Cloud Presets took the same time to within noise. Each frame keeps the card busy on its own, so a render graph for overlap would buy nothing on these scenes now. |

Not done (the audit's own order puts them after measurement shows the need): occlusion culling (Hi-Z), wider indirect drawing, extra compute and transfer queues, and SSR that follows motion.

Benchmarks after (2560 × 1440, Release, hidden window): Island 11.7 ms (GPU 11.7), Cloud Presets 4.1 ms (GPU 4.0), Fog Demo 1.9 ms.

