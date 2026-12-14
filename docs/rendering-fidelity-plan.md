# GeeWiz outdoor rendering plan

The first milestone is a river meeting the sea under changing weather. Use existing components and preserve saved scenes. The recovered shader passes suggest techniques to test. The tuning values here are GeeWiz choices.

## 1. Establish the baseline and check the first changes

Cloud sampling, shoreline shading, temporal cloud reconstruction and storm lighting are implemented. The Cloud Presets and Island scenes ran on an RTX 3080. Extended camera-path benchmarking remains open.

Project Settings includes **Temporal clouds** (on by default) and **Quarter-resolution water reflections** (off by default). For an isolated comparison use GEEWIZ_CLOUD_HISTORY=0. Set GEEWIZ_CLOUD_REFERENCE=1 only for a reference capture. The reference bypasses history.

Perspective views own separate buffers. Five RGBA16F surfaces add 40 bytes per sky pixel per active view, about 13.7 MiB at 3200 × 1800 with quarter sky resolution. Moving views reproject using wind drift, previous camera pose and cloud depth. Changed weather, cuts and skipped frames invalidate history. A stationary view with unchanged lighting and weather accumulates 16 samples and reuses cloud light until something changes. Reflection captures remain spatial.

A fixed-camera check at 3200 × 1800 used the revised Thunderstorm preset at noon, zero wind, low cloud quality, quarter sky resolution and fixed render scale. In the sky crop from (100,130) to (3100,760), RGB RMS error against the 1,024-step reference decreased from 1.76 to 1.44 on an 8-bit scale after settling. The final two stationary crops matched exactly. For fair-weather cumulus at medium quality with the same setup, error rose from 0.13 to 0.32. The final profiler windows measured 2.85 ms for sky without history and 0.83 ms for sky with the stationary cache. This is a static-view result only. Revisit history precision for low-noise skies and measure continuous motion separately. Short GPU samples varied considerably. Keep half-resolution planar water as the default pending longer timing runs.

* Use Cloud Presets and Island at a fixed resolution, camera pose, time, wind and weather. Record hardware, build, sky scale, cloud quality and exposure. Capture both the editor and game view. Compare the same settings before and after each change.
* For clouds, test a sunlit edge, thin haze and the horizon at quarter, half and full sky resolution. Compare normal mode with GEEWIZ_CLOUD_REFERENCE=1 at the same sky scale. Unset the variable for normal mode. Reference mode changes sampling and retains the same density model. Check for lost detail as well as grain.
* At 48, 96, 128 and 256 steps, inspect a slow pan, a fast orbit, a stationary view and a camera cut. Measure image error against reference in a fixed sky crop. Inspect silhouettes at native size.
* For water, compare a zero-height pond, small swell and exposed coast. Test a moving buoyant body in each. Calm water should show wakes without a continuous white rim. Breakers should move towards shallower water. Check paused time, changing wind and long wavelengths.
* Warm up for 10 seconds. Record three identical 30-second camera paths. Track median and 95th percentile frame time, GPU pass times, CPU simulation time and allocations. Use the GPU profiler or GEEWIZ_LOG_GPU=1 for pass averages. Flag regressions above 5% for investigation. At 60 Hz the whole frame has 16.67 ms. Keep quality defaults until measurements justify changes.

## 2. Camera, clouds and lighting

1. Give each viewport its own previous transform, projection, dimensions and cut flag. Keep reflection captures separate. Release resources on view disposal.
2. Write cloud radiance, transmittance and representative depth before sky composition. Reproject with camera and wind motion. Reject invalid UVs, depth discontinuities, cuts, resizes and large weather changes. Clamp valid history to the current neighbourhood. Enable frame-varying jitter only for accumulated views.
3. Compare cloud shadows, ambient light and fog through a storm transition. Cache slowly varying lighting only after measuring its cost. Verify no ghost trails, seams or stale frames on cuts.

### Moving camera and temporal antialiasing

Select **Camera → Antialiasing → TAA** in the inspector to try it in the Game view or the camera preview. Existing scenes keep their selection. Use FXAA for lower memory use or fast independent motion.

1. Render the sky normally with its own wind-aware reconstruction. Offset geometry by one of eight centred Halton samples, applying the same pixel offset to world and camera-relative projections.
2. Copy depth including water sheets. Apply volumetric fog, then resolve the linear HDR scene before lens effects, exposure and bloom. Each perspective target owns two RGBA16F buffers, about 88 MiB together at 3200 × 1800. Disabling TAA or resizing the target releases them.
3. Reconstruct position from depth and compensate for render-origin changes and jitter. Reject sky, missing depth, offscreen samples and incompatible logarithmic depths. Clamp reprojected RGB to the current 3 × 3 neighbourhood and reduce history weight during pans or rapid colour changes. Drop history after cuts, camera switches, skipped frames or pauses over 250 ms.
4. Finish with FXAA to smooth silhouettes where depth rejection prevents accumulation. Orthographic views use just this stage. Moving objects, wind deformation and water have no independent velocity buffers yet. Check moving foreground objects for trails and water for lost fine highlights before changing defaults.

Fog samples the same moving cloud density and storm field as surface shadows. Each half-resolution ray estimates direct sunlight at one quarter and three quarters of its length with two density samples per position. Interpolate between them during the march. Surface shadows use four samples along the sun ray. Both paths exclude cloud below the receiver. The analytic distant haze beyond the march still uses its original lighting.

#### Repeatable camera path

Run from the engine root with an already built editor and a local sample project. Change the start scene and select None, FXAA or TAA. Fix render scale for comparisons. The player offsets only the rendered pose. Scripts, simulation and weather still run on their own clocks.

```bash
GEEWIZ_CAMERA_BENCHMARK=TAA GEEWIZ_LOG_GPU=1 \
GEEWIZ_START_SCENE="Assets/Scenes/Island.scene" \
src/Geewiz.Editor/bin/Debug/net10.0/Geewiz.Editor --player samples/SampleProject \
  --capture /tmp/geewiz-island.bmp
```

Allow 60 warmup frames. The next 180 include a pan, a two-metre lateral move, a cut at path frame 120 and a return to the original pose at 150. The path loops while queued GPU timings finish. The log reports median and 95th percentile scene GPU time. A capture is a single frame and cannot establish flicker or ghosting rates.

RTX 3080, 3200 × 1800, medium cloud quality, render scale 1, adaptive resolution off. One path per configuration in isolated copies of the sample scenes. Times in ms include the whole scene on the GPU. The updated column includes cloud shading in volumetric fog where active, temporal resolve and the final edge filter.

| Scene | Original FXAA median / p95 | Updated TAA median / p95 |
| --- | --- | --- |
| Wasteland | 12.47 / 16.28 | 12.83 / 17.30 |
| Island | 9.51 / 15.53 | 9.51 / 12.02 |
| Cloud Presets, fair weather at noon | 9.43 / 11.52 | 9.69 / 12.89 |

Small differences may be run-to-run variation. Wasteland still exceeds a 16.67 ms budget at p95. Compare the same path over several runs before tuning dynamic resolution. The next checks are moving-object velocities, wind-driven leaf silhouettes, exposure during cuts, and the direct-light transition from rain into sun.

### Weather and ground response

StormField now carries accumulated moisture in its alpha channel. Moisture stays at each ground location when a cell moves. Material wetting uses the existing rain shelter map where present. Above-ground cloud cover and storm intensity attenuate sky fill and sunlight. Rain shafts integrate along the camera ray under the cloud base in the sky and surface passes. The weather map is still a repeating 16 km square with 125 m texels, so it describes regional conditions. Ground changes alone no longer invalidate static cloud history.

## 3. Water, shore and reflections

**Implemented first pass.** For an infinite Water, the inspector exposes Persistent Surf, Foam Lifetime and Shore Drying Time. The time controls are exponential decay constants in seconds. Red in the coastal map stores remnant foam and green stores sand moisture. The nearest eligible ocean with terrain inside its depth area supplies the field to a view. Keep the beach inside Depth Area. Existing analytical foam remains elsewhere.

The field updates at 12 Hz with up to four catch-up steps. It samples the spectral sea where available and approximates run-up and backwash from swell and terrain slope. This does not move terrain or simulate a new fluid volume. The map is capped at 384 × 384. Rebuilding the terrain depth map clears local history. The field currently covers one ocean per view, with no river or lake foam transport.

In a local debug build, 150 measured ticks per scene after 30 warmup ticks with the spectral ocean already evaluated gave median / p95 CPU times of 0.59 / 0.62 ms for Cloud Presets, 0.40 / 0.45 ms for Island and 0.40 / 0.49 ms for Showcase Beach. These exclude GPU upload and rendering. The 3200 × 1800 RTX 3080 test used a temporary lower camera angle and 0.9 m waves with matching clocks. Last GPU scene averages were 10.37 ms with persistent surf off and 10.88 ms on. The object pass alone measured 6.31 and 6.40 ms. These short captures include unrelated timing variation.

**Follow-up work**

1. Profile planar reflection redraws. Compare probe and sky fallback with screen-space hits and one shared planar capture for visible coplanar surfaces. Fade low-confidence hits at screen edges. Preserve explicit overrides.
2. Feed the existing shallow-water depth, velocity and wake inputs into a bounded local foam field. Advect, decay and inject foam on a fixed timestep. Keep the current analytic wash outside active regions. Test transitions across region edges.
3. Track recently flooded ground independently of rainfall. Use it for drying sand, rock roughness and bank staining. Check that a falling water level leaves a receding wet strip.

## 4. Terrain, weather and vegetation

Reuse the tiled terrain and erosion implementation described in terrain-overhaul-plan.md. Generate drainage, sediment, soil and moisture once per seed and terrain revision. Preview masks before applying them. Propagate changes downstream across tile borders. Test repeatability, water balance and boundary continuity.

### Artist workflow for rivers, floodplains and deposits

Run the simulation during scene development. Use **Bake rivers** to calculate channel geometry and local flow on a copy of the scene. The editor stores the completed results with the scene. Save after baking. The game reads the baked geometry, runoff map and local recordings. Weather can still animate the sky and wet surfaces. It does not recalculate drainage or erode the ground during Play.

1. Put **Watershed** on a Terrain. Use Weather reads weather and local storms during the bake. With Use Weather off, Rain Mm Per Hour sets a steady input. Try 120 mm/h, Time Scale 180, Bake Seconds 16 and Erodibility 2 on a Wasteland copy. Time Scale accelerates the catchment, while Bake Seconds sets the length of the weather sequence.
2. Choose the source. A River with **Trace From Spring** follows terrain drainage from the object's XZ position to an outlet. Place it inside the terrain, away from the border and above sea level. An authored Spline gives direct control. **Follow Valley** shifts that route toward lower ground. Use upright objects at unit scale. Keep each river in one catchment.
3. For local detail, add a **Shallow Water** object and turn on **Join River**. Put its centre over the channel near the feature. Use a separate object from the River, with one patch per river. Start with 26 × 26 m at 0.5 m spacing. Include dry ground to see spill and recession. Keep the edges in straight stretches away from confluences. The patch is world aligned. The bake limit is 9,216 cells.
4. Set **Flood Rise** for a three-second upstream pulse, or leave it at zero for steady inflow. Set **Background Silt** to supplement the gauged sediment fraction, for example 0.002 adds 0.2% by volume. **Settling Speed** controls how rapidly suspended material falls in sheltered water. Use **Deflect Around Rocks** on the river for painted rocks and fixed mesh colliders.
5. Click **Bake rivers** in any of the three inspectors. This processes active rivers and enabled joined patches in the scene. A failed patch connection leaves existing results in place. The editor waits for completion. Preview seconds scrubs the recording. **Show sediment** highlights thicker deposits in gold. The overlay is editor only.
6. To change the ground, use **Apply final deposits to terrain**. Start at multiplier 1. Increase it when the layer falls below the height map's 16-bit precision. This samples the final deposit thickness at terrain vertices, so very small features need sufficient terrain resolution. Repeated stamps add material. For catchment-scale changes, enable **Update Terrain** and select **Apply erosion and bake**. This commits terrain heights for all active watersheds with that switch enabled. Both edits support Undo. **Clear baked rivers** removes cached results and leaves committed heights alone.
7. Bake again after moving sources, patches, rocks or terrain or changing simulation parameters. Saved channel geometry stays fixed until the next bake. A moved or resized patch needs a fresh recording.

### What is simulated

The regional solver steps at 4 Hz, using up to 65 × 65 or 129 × 129 nodes according to terrain extent and Target Cell Size. Rain infiltrates soil, drains, fills depressions and follows downhill receivers. Soil, mobile water, retained water and outlet discharge share a water budget. Pickup, settling, suspension and export share a sediment budget. Terrain changes accumulate in strips and a final pass finishes the height map before tracing the output. Gauges read the outlet of a spring or the largest contributing area near the authored guide. Summing river readings can double count the same water.

Each joined patch solves two-dimensional shallow-water height and momentum with a wave-speed timestep limit. The regional river provides boundary stage, velocity and sediment concentration. A local patch does not feed a second discharge back into the watershed. Solid cells approximate painted and fixed obstacles from their bounds. Momentum develops standing waves and rotating wakes. Foam follows the current. Sediment travels through the same cell faces as the water, mixes across shear zones, settles in slow water and can be picked up again. Outside patches, overbank extent uses stage and contiguous low terrain. Cross-terrain transfer, exact mesh collisions and full floodplain hydraulics outside the patches remain limitations.

### Runtime and storage

After two seconds of warm-up, each joined patch records six seconds at 12 samples per second. Choose **Loop Playback** for repeating water or leave it off to hold the last state. A flood pulse may jump at a loop boundary. A 52 × 52 patch uses about 2.1 MiB of packed frames before scene encoding. Scene size and load time grow with patch count. Gameplay queries read the current sample, and the renderer animates surface detail. Joined patches without a bake do not run a solver. Standalone Shallow Water pools retain their existing interactive behaviour.

The regression suite covers standing waves, reversed wake currents, sediment and water budgets, independent bank flooding, replay, scene copies, height stamping and restoration. Test the Wasteland boulder near X 136, Z 492 and a Terrain Demo spring in separate scene copies.

## 5. Authoring

Extend the existing component inspector registry. Start with a water depth and foam preview, weather timeline and terrain flow overlay. Show controls relevant to the selected water type. Keep undo and prefab overrides through MemberEditor. Expose advanced tuning in collapsed sections.

Extend Scene Flow with reusable overlays, return navigation and a pause/settings template. Verify Main Menu → Settings → Back and World → Pause → Settings → Resume with keyboard and controller. Preserve the running world, camera and simulation state across overlays.
