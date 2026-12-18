# Limestone Hillside

Use this 200 × 200 m scene as the visual and performance baseline for natural environments.
The target is a convincing walk through a temperate hillside, with a clear route through
different plant communities, exposed sedimentary beds and distant ranges. Judge features
together from player height. The initial procedural assets leave room for substantial improvement.

## Repeat a run

From the checkout with .NET dependencies restored, ImageMagick 7 and a working Vulkan device, run

```bash
bash tools/hillside-benchmark.sh
```

An optional first argument names a new output directory. Each run builds the scene from
fixed seeds, saves and reloads it, renders 1920 × 1080 PNGs and runs the Release player.
Open the generated Hillside project and select Assets/Scenes/Hillside.scene for editing.
The trail camera is saved in the scene. The remaining views and mist settings are controlled
by tests/Geewiz.Editor.Tests/HillsideBenchmark.cs. Keep a separate copy for hand edits.

## Review at native scale

| Frame | What to examine |
| --- | --- |
| trail | Clear path through vegetation, natural grass transitions and continuous vegetation beyond the playable area |
| shelf | Broken bedding, weight at ground contact, debris, moss and mineral detail without obvious repeated blocks |
| woods | Believable leaf size, canopy gaps, age and species variation, shadows and a layered forest floor |
| mist | Compare against trail at the same pose. Preserve local contrast with increasing separation between near trees, hills and peaks |

Keep the cameras, 1.65 m eye height, 16-frame temporal warmup and seed fixed for comparisons.
Check foliage shimmer and transitions while moving in the player as well. Review the
unmodified captures alongside the original visual references. Automated tests check
placement, save and reload, and image output. Visual acceptance needs human review.

## Frame pacing

Use Hillside.json from a run with no competing engine. Compare median GPU time, 99th
percentile frame time, maximum frame time and hitch count on the same hardware.
The benchmark rotates and translates the trail camera after warming up. It measures
900 frames in daylight. The other fixed views are visual checks only.

The initial native 1080p RTX 3080 run measured 9.92 ms median GPU and 9.96 ms median
frame time. The 99th percentile was 16.48 ms with eight hitches and a 52.92 ms maximum.
A 60 Hz frame has 16.67 ms available. Track spikes separately as materials, shadow
coverage and plant variety increase.

Set `GEEWIZ_FRAME_TRACE=1` to also write `Hillside.json.frames.json`: each measured frame's
CPU time, garbage-collection pause, allocations, waits and its longest profiler scope.

**Turning hitches (December 2026).** A 28 ms frame just after the camera started to turn
spent 18.6 ms building terrain. The terrain built only the ground in view, so a turn
built every newly visible node and horizon square in that frame. From the trail camera
with a 90° view, each quarter turn built 34–78 ms of horizon squares (CPU only, measured
without drawing). The renderer now builds the ground out of view on a worker thread, one node
or square at a time and nearest first (`Terrain.PrepareAround`, `TerrainBeyond.PrepareAround`),
and keeps each only if the ground and settings haven't changed since. With that, the same
turns build 0.03 ms of ground on the main thread. The first frame still builds what it shows.
On the GPU (RTX 3080, 1080p) the worst frame fell from 20–28 ms to 18.4 ms, and no slow frame
was spent building terrain.

**Foliage overdraw (December 2026).** The second half of the turn faces the woods and ran
at 14–15 ms, all of it on the GPU. Without the woodland the same frames took 7.5 ms, and
without grass and ground cover they only saved about 1 ms. At 960 × 540 the woodland cost
3.2 ms rather than 7 ms, so most of it scaled with pixels: leaf cards cross each other many
times, and the leaf shader's `discard` let every covered leaf be fully lit (shadows, sky,
translucency) before a nearer one replaced it. Opaque shaders that light after their
cut-out (Leaves, Billboard, Cover: `Shaders.CutoutPrepass`) are now drawn depth first, with
a copy of the shader that writes no colour, so the driver keeps only the cut-out and fade
tests. Then they are lit with depth writes off, so only the nearest pixel passes. The
position is `invariant`, so both steps agree on depth. One run each (same machine, scene
and camera path):

| | GPU median | GPU p95 | Frame p99 | Woods-facing frames |
| --- | --- | --- | --- | --- |
| Before | 10.88 ms | 14.93 ms | 16.02 ms | 14–15 ms |
| Depth first | 9.32 ms | 10.62 ms | 11.70 ms | 10–10.7 ms |

Captures of the trail view with it on and off differ no more than two captures with it off.
Set `GEEWIZ_DISABLE_CUTOUT_PREPASS=1` to compare.

## Lighting calibration

The changes made to the lighting with this scene, and what is still open, are in [environment-lighting.md](environment-lighting.md).

## Animated crowds

Run these from the checkout in two fresh directories. Each run renders the trail at 1920 × 1080 with 64 animated characters, terrain, foliage, shadows, atmospheric effects and post-processing. Omit the export to use the project's 5,038-vertex FBX and a generated idle clip. The heavier comparison used the 34,159-vertex [BrainStem model by Keith Hunter, © Smith Micro Software](https://github.com/KhronosGroup/glTF-Sample-Assets/tree/main/Models/BrainStem). Supply your own local copy. External models need a skin and a nonempty clip. The harness uses the first such clip, scales bind height to 1.8 metres and supports a single base colour atlas or flat part colours packed into one palette.

```sh
export GEEWIZ_CHARACTER=/absolute/path/to/BrainStem.glb
GEEWIZ_HILLSIDE=/tmp/hillside-a GEEWIZ_HILLSIDE_CROWD=1 dotnet test tests/Geewiz.Editor.Tests -c Release --no-restore -m:1 --filter FullyQualifiedName~HillsideBenchmark
GEEWIZ_HILLSIDE=/tmp/hillside-b GEEWIZ_HILLSIDE_CROWD=1 GEEWIZ_CROWD_REVERSE=1 dotnet test tests/Geewiz.Editor.Tests -c Release --no-build --filter FullyQualifiedName~HillsideBenchmark
magick -size 1920x1080 -depth 8 rgba:/tmp/hillside-a/lod.rgba -alpha off /tmp/hillside-lod.png
```

* **individual** uses 64 independent deformation buffers with one transform each.
* **batch** uses 16 buffers, four poses per spatial group and four instances per pose. Both paths use identical phases and the same instanced material pipeline.
* **lod** also staggers pose samples at 10 and 20 metres. Geometry stays at full detail.

Each mode starts with clean temporal history. Animation and shader time advance by 1/60 s per frame. After 48 warmup frames the renderer drains the queue and measures 180 frames, then saves the last RGBA image. JSON timings in milliseconds include pose sampling, scene traversal, command submission and in-flight waits. They exclude readback, final queue drain, display presentation and gameplay. Compare like-for-like modes in both orders. The separate moving player run measures ordinary Hillside without the crowd.

### Human character and geometry comparison

Set `GEEWIZ_HILLSIDE_CROWD=2` and provide a local character. The measured example used the Mixamo Soldier from the [three.js skinning example](https://threejs.org/examples/webgl_animation_skinning_blending.html), using its Idle animation. The model is external and is not shipped with Geewiz. The tested file's SHA-256 was `dfb230fc1f942f259dd00281a1186953ad602fc5d69067ce63e24b2aa439736b`.

```sh
export GEEWIZ_CHARACTER=/absolute/path/to/Soldier.glb
export GEEWIZ_HILLSIDE_CROWD=2
GEEWIZ_HILLSIDE=/tmp/human-a dotnet test tests/Geewiz.Editor.Tests -c Release -m:1 --no-restore --filter FullyQualifiedName~HillsideBenchmark
GEEWIZ_HILLSIDE=/tmp/human-b GEEWIZ_CROWD_REVERSE=1 dotnet test tests/Geewiz.Editor.Tests -c Release -m:1 --no-build --filter FullyQualifiedName~HillsideBenchmark
unset GEEWIZ_HILLSIDE_CROWD GEEWIZ_CHARACTER
```

The first four captures hold 64 actors and camera position fixed. The controls are cumulative.

| Capture | Additional setting |
| --- | --- |
| lod | Shared animation, distance-based pose cadence, full meshes and camera-only TAA reprojection |
| motion | Per-vertex motion vectors |
| geometry | Half and quarter detail targets at 13 and 26 metres |
| full | Reduced close shadows and earlier sun shadow LOD |

The separate wide and culled shots have 256 actors in four batches. Some actors are outside the frustum. Both use full meshes, the same animation and motion vectors. The latter uses GPU compaction for the lit and motion passes. The shadow pass keeps its own light-space selection.

The final-frame **submitted** and **triangles** counters count candidates after CPU cell selection, before GPU rejection. **shadowTriangles** counts blockers passed to the sun once, before cascade expansion. **dispatches**, **vectors**, **culls** and **motionCulls** are measured across all 180 frames. The **shared** counter records shadow batches using another level's vertex buffer. A reduced mesh references a subset of its parent's corners. When the parent is already visible, an index-only shadow draw uses those posed vertices, without skinning that level again. A shadow-only actor can still skin its own coarse mesh. Geometry LOD can increase skinning dispatches when a phase draws multiple levels. The JSON times are end-to-end offscreen frame intervals excluding final drain. Compare full and motion at the same clip phase to inspect changes in silhouette and grounding. The cameras are fixed, so these captures do not measure popping when crossing a level boundary.

### Moving camera and occlusion

Use the same character and command with `GEEWIZ_HILLSIDE_CROWD=3`. Give each run a fresh output folder. Repeat with `GEEWIZ_CROWD_REVERSE=1` to check for warmup bias.

* **held** and **moving** use the same 64 placements, 16 animation groups, three mesh levels and reduced shadows. The camera travels nine metres over three seconds with a lateral sway. Each frame records full, half and quarter detail counts in `levels`. The two distances are 13 and 26 metres. Mesh switches remain discrete. Motion history is discarded when topology changes.
* **held** repeats distant poses between samples. **moving** blends adjacent samples at render rate. `AnimatedCrowd.InterpolatePoses` caches two poses per distant phase, samples at 30 or 15 Hz of clip time, and interpolates local translation, rotation, scale and morphs. Skinning still runs every rendered frame. Use this on visible crowds where animation stepping matters.
* **frustum** and **depth** use the same wide shot with 256 actors in four groups. Both use the GPU frustum test. **depth** also tests against the current frame's opaque depth after drawing terrain. It uses a test threshold of 32 instances per draw. `depth` counts dispatches and `hidden` counts additional rejections over 180 frames. Shadows retain their own light-space visibility. The motion pass uses frustum culling and depth testing.
* For a separate untimed recording set `GEEWIZ_CROWD_VIDEO=1` with mode 3. This writes 90 frames to `walk.raw` (about 712 MiB). Encode with `ffmpeg -f rawvideo -pixel_format rgba -video_size 1920x1080 -framerate 30 -i walk.raw -c:v libx264 -crf 16 -pix_fmt yuv420p walk.mp4`.

**Runtime controls**

`VkSceneRenderer.CrowdOcclusion` defaults to false. Enable it for scenes with substantial occluders and profile the result. The default `OcclusionThreshold` is 128 instances per draw. The renderer stores and reloads the scene once, projecting each bound and testing every depth texel in its padded rectangle. Near-plane crossings and regions over 16,384 pixels stay visible. The pass avoids drawing hidden surfaces but still pays for animation, skinning and shadows. Counters become available after the corresponding frame fence.

Set `HeightVariation`, `SpeedVariation` and `VariationSeed` before calling `Configure`. Height is a fractional change per actor around the local origin. Speed varies per phase. Put shader layers in `Variants` to cycle materials across phases without adding batches. Stable actor order preserves the assigned proportions when calling `SetTransforms`.

The **Character** shader accepts a base colour atlas, normal map and optional packed material mask. Red controls tint and fabric sheen, green scales smoothness and blue selects metal. Without a mask the whole atlas takes the tint. glTF parts expose `ModelPart.NormalMap`. Assign it to the layer's `NormalMap` texture when using compatible UVs. The benchmark assumes a shared atlas, uses the first normal texture and applies a default mask. It varies a single rig and outfit.

### Mixed rigs and continuous character fades

Use `GEEWIZ_HILLSIDE_CROWD=4` with the same local character as mode 3. The moving camera covers nine metres. In each timing JSON the entries in `stages` line up with `times`. Pose includes crowd updates. Scene includes traversal and draw preparation. Submit includes Vulkan recording and waiting for an available frame slot. GC pause time overlaps these intervals. Run **moving** as the hard-switch control, **fade** with the same placements and overlapping meshes, and **mixed** with 48 primary actors and 16 sample FBX dummies. The dummy is an untextured rig check. Without an external character both types use the sample dummy. `GEEWIZ_CROWD_VIDEO=1` records mixed with timing disabled.

The Character shader uses complementary screen-space dither tests at the instance pivot. `GeometryFade` is a fraction of the switch distance. At 0.16 the 13 m switch spans 11.96–14.04 m. Zero restores a hard switch. Each mesh has separate motion history. Level totals count both draws during an overlap, so they can exceed the actor count. Shadow geometry still switches discretely.

`CrowdRoster.Spawn` groups (type index, world matrix) pairs by type. Give each type its own rig, clip, local adjustment and material layers. Use one call per spatial group. Pass a terrain to sample both sole positions when placing or updating transforms. The average supports shared poses. Actors entirely off the terrain retain their input height. Set `FootIK` for individual phases to solve knees, pelvis and ankle tilt per sampled pose. Allocate one phase per actor for groups needing independent foot placement. The first eight actors in mixed use this path. Their selection is fixed for this route. The `planted` counter measures probes hitting terrain, including probes on a swinging leg.

### Investigating stalls

Set `GEEWIZ_FRAME_TRACE=1` alongside `GEEWIZ_BENCHMARK` to write a companion `.frames.json`. Each interval is paired with work from the preceding callback. Frame -1 is the final warmup interval. Inspect GPU slot and window waits, GC pause time, and the longest leaf scope. The latter identifies one operation and may exclude other builds in the same frame. Local and horizon terrain cache misses have separate scopes. Completed worker tiles are checked before drawing and on prefetch. A missing tile can still require synchronous generation when the camera moves ahead of the worker.
