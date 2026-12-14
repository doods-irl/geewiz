# Performance: what was measured, what was fixed, what is left

The stress tests are in `tests/Geewiz.Editor.Tests/PerfBenchmarks.cs`. They only run with `GEEWIZ_PERF=1` and are meant for Release builds:

```bash
dotnet build tests/Geewiz.Editor.Tests -c Release
GEEWIZ_PERF=1 dotnet test tests/Geewiz.Editor.Tests -c Release --no-build --filter "FullyQualifiedName~PerfBenchmarks" --logger "console;verbosity=detailed"
```

Each fact prints milliseconds and allocated kilobytes per call, and the frame ones also print the profiler's tree (`Render: Solids`, `Render: Sun shadows` ...). All numbers are the **CPU side** of a frame on the dev Mac, measured with the recording render context (so no GPU time). They have not been checked against the real editor's frame time.

## What the tests build

| Fact | Scene |
| --- | --- |
| `ManyEntities_TheSceneWalkAndTheRender` | 2,000, 10,000 and 40,000 cubes with a sun: the scene walk, one frame, and the frame's profiler tree |
| `Nesting_DeepHierarchies_AndTheSceneWalk` | a chain 200 deep with 2,000 leaves at the bottom |
| `RoadNetwork_BuildAndFrame` | 6x6 grid of roads (about 24 km, 60 roads, 25 junctions, 13,000 props with lamps and rails): first builds, a steady frame, a night frame, `Road.Locate`, `RoadGraph.Route` |
| `LongProps_OneRoadWithTwentyThousandProps` | one 10 km road with a bollard every metre on both sides |
| `FloatingBodies_ManyOnWater` | 300 buoyant bodies (4 points each) on 13 water bodies |

## What was wrong, and the fix

| Failure | Before | After | Fix |
| --- | --- | --- | --- |
| A frame of 40,000 cubes | 123 ms, 171 MB allocated | about 22 ms, 5.6 MB | every system scanned `scene.All()` and asked each entity for its components; shadows drew every caster and the solids pass gathered every object. Now: `Scene.Active<T>()` (a typed scan that skips inactive subtrees and allocates one small stack), `All()` and `SelfAndDescendants()` without recursion or per-node enumerators, casters culled to the shadow's reach, solids culled to the view frustum, the per-draw texture array reused. Then **one gather per frame** (`FrameItems` in `SceneRenderer`): the enabled mesh renderers, with their shader, mesh and world matrix, and the enabled instance layers are found once and shared by local shadows, sun shadows, solids, the reflection check and the objects pass (before, each pass scanned the scene and asked for the same mesh and matrix again). The lists are kept between frames (45 ms and 13 MB before the gather) |
| Deep hierarchies | 4.3 ms to walk | 0.04 ms | the nested iterators of the old recursive walk were quadratic in depth |
| 300 floating bodies | 35 ms a step | 5 ms | each buoyancy point searched the whole scene for water; the water bodies are now collected once per step (`WaterSurface.Collect`, `Buoyant.Step(dt, waters)`) |
| Props on a road | 1.4 s to build | 0.12 s | `Road.Contains` (for "avoid other roads") now rejects by bounding box before the projection; props find the ground with one `Terrain.TryGround` instead of separate height and normal lookups (which each inverted the transform) |

Guards that always run (no env var): `SceneWalkTests` checks that `All()` and `Active<T>()` keep the recursive order, skip inactive subtrees, survive a chain 5,000 deep, and allocate under 2 KB per walk of 5,000 entities. Timing thresholds are deliberately not asserted in the normal run (they would be flaky); run the benchmarks before and after a change to the renderer or the scene walk.

## Fog, occlusion and depth of field and instanced things

The surface pass (normals and depth: ambient occlusion, volumetric fog, depth of field, screen-space reflections) used to know only about ordinary meshes and the terrain, so a tree or a boulder was invisible to it: the fog behind a tree was drawn over the tree. The renderer now hands it the opaque, shadow-casting instanced layers too (`RenderView.InstancedSolids`, collected in `DrawLayers`/`DrawCopies`; leaf cards cut out by their picture in the pass's fragment shader), at the cost of drawing those meshes a second time in that pass (only in frames that use fog, occlusion or depth of field). The pass is cached per frame by size *and* by the instanced list, because the reflections' earlier pass is made before the trees are known.

## The spectral sea

`SpectralSea_TheFftsOfAStep_AndAskingWhereTheSurfaceIs` (Release, CPU): `Ocean.Update` is **1.8 ms** for two 64-point tiles, **3.8 ms** for two 128-point tiles (the default) and **13 ms** for two 256-point tiles; building an `Ocean` (spectrum for both tiles) is 2 ms; `SurfaceAt` is below a microsecond, so 300 floating bodies cost the same as before plus one update per 1/60 s. The update is shared by everything that asks for the same sea and runs the two tiles in parallel. Next: put the FFT on the GPU with render-to-texture butterfly passes (no compute on GL 4.1 Metal), or update the small tile at half rate.

## Fog from the frame's depth

Fog (volumetric) used to read the surfaces pass for depth, which draws every solid a second time. It now blits the frame's depth buffer into a texture (`CopyDepth`, one depth blit) and draws the water's one sheet into it, so a frame that has only fog, no AO and no depth of field, no longer needs the surfaces pass at all. The distant tail is a closed form (a few `exp`s per pixel at full size, only where the surface is beyond Max Distance). Not yet measured in the real editor.

## Left, in order of what to do next

- **40,000 objects take about 22 ms of CPU.** The profiler tree: gather 6 ms, objects 4 ms, solids 2.4 ms (3 MB: the outline objects and their array), lighting 2.3 ms, sun shadows 1.6 ms (2.6 MB of casters), sky 1.5 ms. Next: keep the gather between frames when nothing moved (a version stamp on transforms), and presize or pool the casters and solids.
- **A spatial index** (grid or BVH) so culling does not visit every entity: the gather is linear in the scene (6 ms for 40,000), and so is each pass's culling.
- **Clustered or tiled lighting.** Shaders still see at most 8 local lights and 4 local shadows; the lamps work around it with `IVirtualLights`.
- **Routing**: `RoadGraph.Route` corner to corner on the 60-road grid takes 1.4 ms and 48 KB; fine for now, but a cache of the graph per revision would stop it rebuilding for each query.
- **Real-editor numbers**: the benchmarks do not include the GPU or ImGui; check the profiler panel on a big scene before trusting a CPU-side gain.
