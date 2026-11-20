# Nature, terrain and sky: the plan

Seven things to build: **trees**, **grass**, **celestial bodies**, **water** (its own object, with real waves), **road generation**, a fast way to **populate a nature scene** with rocks and natural features, and a big expansion of **terrain generation** aimed at maps as detailed as Blue Gate in ARC Raiders.

The short version: four of the seven (trees, grass, population, a Blue Gate-class terrain) all need the same missing foundation, which is drawing very large numbers of things cheaply. That comes first. Celestial bodies, water and roads do not need it, so they can run alongside.

---

## 1. Where we are (checked in the code)

| Area | Today | What it means for this plan |
|---|---|---|
| Terrain | One component; up to **257 × 257** height samples (16-bit), default 100 m wide, **4 paint layers**, a 128² paint map, 32-cell chunks with 3 levels of detail, brushes (raise, lower, smooth, flatten, paint), noise "Generate", heightmap import, auto-paint, collision | Far too coarse for a big detailed map: 257 samples over 1 km is a sample every 4 m. Needs bigger maps, tiling, more layers, real generation tools |
| Drawing objects | One draw call per object (`uWorld` per draw); **no mesh instancing and no frustum culling that I could find**; one shared vertex shader with no hook for wind | A forest of 20,000 trees as separate objects will not run. This is the blocker for everything dense |
| Instancing precedent | Particles are drawn instanced (`DrawArraysInstanced`) | The GL plumbing for instance buffers exists; meshes don't use it |
| Graphics API | **OpenGL 4.1 on macOS (Metal-backed): no compute shaders** | GPU-heavy ideas (GPU erosion, GPU culling, compute-generated grass) are out unless we use vertex/fragment tricks or do the work on the CPU |
| Splines | `Spline` (3D, Scene-view editing), `SplineMesh` tube, `Grid` square and hex | Roads, rivers and cliff edges build on these |
| Node editor | Reusable `NodeGraph` with Grab and Select tools, used by the scene flow | The terrain graph can reuse it |
| Lighting and sky | Up to **4 directional lights** (the first is main); sky draws up to 4 sun and moon discs from "Show in Sky"; physical sky; clouds; fog | Groundwork for celestial bodies is done |
| Scripting and Inspector | Lists of your own classes, `[Accepts]`, attributes, data assets | Biome rules, palettes and presets can be plain classes |
| Persistence | "Everything is a file", merge-friendly scene files | Big data must live in its own files, not in the scene |

## 2. Principles for all seven systems

1. **World data is data, not objects.** A forest is a list of instances in a file, not 20,000 entities in the scene. Hand-placed hero objects stay entities; you can "pull out" an instance into an entity to hand-edit it, and push it back.
2. **Chunked and streamable from the start.** Everything (terrain, instances, grass density) is cut into tiles on a shared grid. This makes culling, level of detail, undo, saving and merging all workable on a big map.
3. **Deterministic generation.** Generators take a seed and rules, so a map can be regenerated, tweaked and diffed. Hand edits are kept as separate layers on top (never baked into the generator's output without saying so).
4. **Work in the Scene view, one undo step per stroke**, like the terrain, grid and spline tools. Big edits record tile diffs, not whole maps.
5. **Everything has a headless test and a real-editor capture**, as with the rest of the engine. Performance has benchmark scenes with budgets (section 9).
6. **Procedural first, imported art welcome.** Every generator also accepts imported meshes and textures, because Blue Gate-level fidelity needs authored art that no generator replaces (section 11).

---

## 3. Phase 0: foundations (blocks trees, grass, scatter and big terrain)

| # | Work | Why | Size |
|---|---|---|---|
| 0.1 | **Frustum culling** for every renderer, shadow passes and light queries, using chunk bounds | Nothing off screen is drawn or shadowed | S |
| 0.2 | **Mesh instancing**: a batch is a mesh + shader + material, with a per-instance buffer (transform, colour tint, wind phase). Used for the main pass and the shadow pass | One draw call for thousands of rocks | M |
| 0.3 | **Vertex shader hook**: an optional `vertex { }` block in the shader format (with `Time`, world position, per-vertex data). Meshes gain vertex colours and a second data channel | Wind for grass and leaves; also vertex-painted blends on rocks | M |
| 0.4 | **Level of detail**: mesh LOD chains with a cross-fade, and a distance fade-out per batch. **Billboard impostors** for far trees and rocks (baked from the mesh) | Dense things stay cheap at distance | M |
| 0.5 | **Instance layer data model** (`.scatter` file, tiled): positions, rotation, scale, tint, variant, plus a spatial index for culling and edit queries | Shared by the scatter tool, trees, rocks and detail meshes | M |
| 0.6 | **Streaming of tiles**: load and unload terrain tiles, instance tiles and colliders around the camera or player; a budget per frame | Big maps without loading everything | M |
| 0.7 | **Collision for instances**: shared collision shapes per variant, created only near the player (trees: capsule; rocks: simplified hull) | Instances without a physics body each | S |
| 0.8 | **World precision check**: how far from the origin things shake in rendering and in Jolt, and whether a floating origin is needed for maps of a few kilometres | A 2 km map is fine in single precision; 10 km is not | S |
| 0.9 | **Profiler counters and a benchmark scene**: draw calls, instances drawn and culled, tile loads, frame time | We can prove each system meets its budget | S |

Exit test: 50,000 rock and tree instances on screen at a steady 60 fps on the Apple M1 this is developed on, with shadows.

---

## 4. Terrain expansion (the biggest item, in four steps)

**Target ("Blue Gate-class")**, given as numbers so we can build to it: a map about 2 × 2 km with a height sample every 0.5 m (4097² samples, 34 MB of heights), 8 to 16 paint layers, rock-faced cliffs and mesas, ridge lines, dry river beds, roads cut into slopes, and detail from ground-level pebbles to skyline rock walls. That fidelity comes from three things together: **a high-resolution height field**, **a rich material system**, and **a lot of placed rock and prop meshes** on top. The terrain tool provides the first two; the scatter system (section 5) and authored assets provide the third.

### 4.1 Scale and tiling
- Heightmaps up to **4097²** (and 8193² for one big island), stored in **tile files** (`.terrain` tiles of 513 or 1025 samples) so editing, undo, saving and merging touch tiles, not the whole map.
- A `TerrainMap` that owns a grid of tiles; neighbouring tiles share edges so there are no seams (normals and level-of-detail stitching).
- Level of detail rewritten around chunk quad-trees with morphing so distant ground is cheap and near ground is dense; collision built per tile, only near the player.
- Memory and edit-speed targets: sculpting a brush stroke on a 4k map stays under 16 ms by touching only the dirty tiles.

### 4.2 Materials
- **8 to 16 layers** through splat texture arrays instead of one RGBA map; a higher-resolution paint map (1 sample per metre or better, per tile).
- **Height-based blending** (rock pokes through soil), **triplanar projection** on steep slopes so cliffs don't stretch, **macro variation** (large-scale colour noise), and **detail normal maps** per layer.
- Per-layer smoothness, tint and tiling; slope, altitude and curvature **auto-paint rules** (the existing auto-paint, extended and saved with the terrain).
- Dust, snow and moss overlays driven by the up-facing direction and a world-space mask.

### 4.3 Generation (the part that makes maps, not just ground)
A **terrain graph** in the node editor, run on the CPU in parallel (no compute shaders on this OpenGL):
- **Sources:** fBm, ridged, billow, Voronoi, domain-warped noise, imported heightmaps, hand-sculpted layers.
- **Shapers:** curves and remaps, terraces, mesas and plateaus, slope limiting, blend, max/min, masks, and **stamp** nodes (a heightmap stamp placed or scattered).
- **Erosion:** hydraulic (droplet or grid-based) and thermal, with outputs for flow, sediment and wetness. These give the carved valleys and talus that make terrain look real, and they feed paint rules and scatter rules.
- **Masks** as first-class outputs (slope, curvature, height, flow, wetness, distance to roads and water) usable by painting, scattering and grass.
- **Roads and rivers as inputs:** a spline cuts or raises the height field along its path (see section 7); river splines carve beds.
- Seeded, with a live preview at low resolution and a "build" at full resolution, tile by tile.

### 4.4 Sculpting and detail
- New brushes: **stamp** (from a heightmap, with rotation and scale), **noise**, **erode** (local), **terrace**, **ramp** and **flatten along a spline**, and **cliff** (steepen and add rock detail).
- **Detail layers**: a second, finer height layer that adds sub-metre bumps on top of the base, so you can sculpt pebbly ground without a 16k map.
- **Holes** in the terrain for caves and tunnels, with mesh pieces filling them (a heightfield can't do overhangs; rock meshes and cliff kits do).
- Decals for tracks, scorch marks and stains; water bodies (separate item).

Order inside this section: 4.1 (needs 0.1, 0.5, 0.6), then 4.2 and 4.3 in parallel, then 4.4.

---

## 5. Populating a scene quickly: the "nature painter"

The tool you described: paint or auto-fill rocks and natural features densely and believably.

- **Palettes** of things (rocks, boulders, bushes, logs, flowers, ruins, any model or prefab), each with weight, scale range, tilt, **align to ground**, tint variation and **ground sink** so rocks sit in the dirt.
- **Brushes in the Scene view:** paint, erase, replace, scale and **clump** (clusters, not uniform noise), with spacing (Poisson-disc) so things don't overlap.
- **Rules instead of brushes** for whole areas: only on slopes between A and B, between heights, on certain paint layers, near or far from roads and water, with a noise mask. A **biome** is a saved rule set with palettes ("rocky desert": 60% pebbles, 25% boulders, a few big formations, dead bushes on flat ground).
- **Fill a region** (a polygon, a tile, the whole map) in one click; regenerate with another seed; **freeze** the result so hand edits are kept.
- **Exclusion zones** around roads, buildings and areas you mark.
- **Procedural rock generator**: a seeded rock mesh (noise-displaced, with planar cuts for fractured faces, erosion-style rounding, triplanar texturing and a level-of-detail chain), so you get hundreds of different rocks, boulders and pebbles with no art, plus **formations** (stacked and leaning slabs, arches, spires) and **cliff pieces** that blend into the terrain with vertex-painted transitions.
- All of it saves as instance layers (`.scatter`), culled, instanced and level-of-detail'd by Phase 0; collision only near the player.

---

## 6. Trees

- A **`.tree` asset**: a seeded parametric tree (trunk curve, branching rules, taper, twist, gravity, leaf clusters as cards or small meshes, bark and leaf materials). Presets: pine, oak, birch, palm, dead tree, desert scrub, bush.
- **Inspector with a live preview** and sliders for the parameters that change shape the most; a **Generate variants** button makes N seeds so a forest isn't made of clones.
- Output: a mesh with **level of detail** (full, reduced, cross-shaped cards) and a baked **billboard impostor** for distance.
- **Wind** through the new vertex hook: hierarchical sway (trunk slow, branches faster, leaves flutter), driven by per-vertex data written by the generator.
- Also accepts **imported tree models** (glTF/FBX) with the same level of detail, wind and scatter support.
- A **Tree** component for hero trees (collision, fall/chop events), and scatter layers for forests (section 5).
- Seasons: leaf colour and density parameters animated from the day/season.

---

## 7. Road generation

- A **`Road`** component on a `Spline`: per-point width, banking and surface, with a cross-section **profile** (carriageway, shoulders, kerbs, verges) that builds a ribbon mesh with correct UVs for markings and wear. Asphalt, dirt track and cobble presets.
- **Terrain conforming**: cuts into hills and embanks across dips along the path with falloff, paints the road layer, and re-runs when the spline moves (tile-based, with undo).
- **Junctions and networks**: points where roads meet build a junction mesh; a **road network** component owns the graph (for navigation and traffic later).
- **Props along the road** from the same scatter system: guard rails, posts, signs, lamp posts, with spacing and side rules.
- **Bridges and tunnels** as later extras (a bridge deck prefab along a span; a tunnel as a terrain hole plus a mesh).
- **Auto-routing**: pick two points and the tool finds a sensible road across the terrain (cost from slope, water and existing roads), then you edit the spline by hand.
- The same spline machinery makes **rivers, fences, cliff edges and pipelines**.

---

## 8. Celestial bodies: the Universe

This has grown into its own system: a **Universe** layer above the Environment settings, with many bodies drawn as real spheres (generated surfaces, atmospheres and clouds seen from space), several stars, eclipses and shadows between bodies, planet-shine, and rendering that stays correct from a planet's surface to billions of kilometres away. It has its own plan: **[universe-plan.md](universe-plan.md)**.

In short: double-precision positions with camera-relative drawing, a separate space pass with logarithmic depth, analytic sphere rendering (no meshes), tiers of detail by apparent size with cached impostors, analytic Kepler orbits (no simulation), a planet generator that bakes cubemaps with fragment shaders, and a staged path from "correct sky" to "land on any planet".

It is independent of Phase 0, so it can start right away; its first steps (U1 to U3) give a correct, good-looking solar system in the sky.

---

## 9. Grass

Grass is too many blades to store, so it is **generated on the fly from density data**, unlike scattered rocks and trees.

- A **grass density layer** per terrain tile (a paint map you can brush, plus auto-fill from the paint layers and slope), with several **grass types** (blade shapes, height, width, colour, density).
- Blades are generated per chunk into instance buffers when a chunk comes into range, with **distance fading** and **density thinning** by distance, and culled by the camera.
- **Blade mesh with levels of detail** (3-blade clump up close, a crossed card far away) and **wind** (large waves plus per-blade flutter) through the vertex hook.
- Colour tinted from the terrain paint under each blade, so grass blends into the ground; dry/lush variation from a noise mask.
- **Interaction**: bending around the player and moving objects (a small world-space displacement texture around the camera).
- **Detail meshes** (flowers, pebbles, tufts) share the pipeline.
- Budget: a few hundred thousand blades visible near the camera at 60 fps on an M1, thinning to nothing past ~100 m.

---

## 10. Water

Water is **its own object** (a `Water` component on an entity, like a light or a terrain), HDRP style: you place it, pick what kind of water it is, and it brings its own surface, waves, foam, colour and underwater look. It is not a material on a flat plane.

**Kinds**, one component:

- **Ocean / sea**: effectively infinite, a mesh that follows the camera so it never ends. Open-water waves, a horizon that fades into the sky.
- **Lake / pool**: a bounded area (a rectangle, a closed spline, or a terrain basin that fills to a level), calmer, with waves that die off near the shore.
- **River**: follows a spline (the same spline machinery as roads); the current's direction and speed come from the spline, and the water flows round banks and rocks. Pairs with the river-carving of the terrain plan (4.3).

**What it looks like:**

- **Waves from a spectrum, not a bump map.** The surface is shaped by a wind-driven wave spectrum (wind speed, direction, how far the wind has blown, choppiness), the same family HDRP uses. Several **bands** of different scale (swell of 100 m or more, waves of tens of metres, ripples of centimetres) are added together, each tiled at its own size so the repeat never shows. Waves lean forwards and sharpen at the crests (choppiness), which is what gives it that "real sea" look rather than gentle sine hills.
- **Foam** where waves break (from how much the surface bunches up in a crest) and at the shore and round rocks (from how shallow the water is); it lingers and fades.
- **Colour from depth, not a texture**: absorption and scattering per colour channel, so shallows are turquoise and deep water is dark blue-green, with **refraction** (seeing the bed bend), **reflection** (the sky and bright things, with a Fresnel falloff), **sun glitter**, subsurface glow through thin crests, and **caustics** dancing on the bed.
- **Shoreline**: the surface fades to clear where it meets land (depth-based), with a wash of foam, so no hard line between water and sand.
- **Underwater view**: when the camera goes below the surface, a fog of the same absorption colour, a visible surface from below, and light shafts from the sun.
- **Sky**: reflections come from the Atmosphere and, with the Universe, from the real sky, so sunsets, stars and moons are on the water.

**Cleverness for speed** (no compute shaders on macOS OpenGL, so everything below uses vertex and fragment shaders and a little CPU):

1. **Cascaded wave textures.** Three or four small displacement-and-normal textures (for example 128² or 256²) are generated per frame by an inverse Fourier transform done in fragment-shader passes (ping-pong render targets), each tiled across the surface at a different world size. The cost is **fixed**, independent of how large the water is.
2. **Near geometry, far shading.** Close to the camera the mesh is displaced by the waves; further out the **big waves only** displace it and the small ones become normals; beyond that the surface is shading only. Each band switches off by distance, by its pixel size.
3. **A mesh that follows the camera** (rings of triangles, dense near and sparse far; a clipmap), so an ocean costs the same vertices whether it is 100 m or 100 km wide. Bounded water uses the same mesh clipped to its shape.
4. **Update only what is seen.** No water in view means no simulation; water far away runs only the large bands at a low rate; the simulation time can be paused or shared across several water objects with the same wind (one set of wave textures, many surfaces).
5. **Refraction and reflection cost only when asked.** The screen is copied once for refraction, reflection uses the sky and the scene's reflection probes by default, with an optional **planar reflection** for still water (a half-resolution second render, only for lakes and pools) and optional screen-space reflections later.
6. **Cheap caustics and shadows:** caustics are a single scrolling pattern projected from the sun, not simulated; the surface receives and casts shadows only near the camera.
7. **Quality levels** (Low, Medium, High, Ultra) choose the number of bands, the texture sizes and the optional extras, so the same water runs on an M1 and on a weaker machine.

**Interaction:**

- **Floating things.** Buoyancy for physics bodies: the height of the waves at a point is a function the CPU can ask for (a low-resolution copy of the big bands, computed in step with the GPU), so boats bob and cars splash, and **vehicles** (the Car/Tyre components) get a "wet" friction when a tyre is in water.
- **Ripples and wakes.** A small displacement texture around the camera, the same one as the grass bending, takes impulses from moving objects, rain drops and bullets, and adds them to the surface and foam.
- **Rain and splashes** hook into the particle system.

**Editor:** a Water Inspector with the kind, a live preview of wave scale, wind and choppiness sliders (with presets: calm lake, choppy sea, storm, river, swamp), colour and clarity, a quality picker, a spline picker for rivers, and a read-out of the cost. Everything through `Gui` with `FakeGui` tests; the wave spectrum and height functions are pure and unit-tested (energy, repeat, buoyancy against known cases).

**Size:** about one L for the ocean and lake surface with waves, foam and colour; a second M for rivers, underwater and interaction. It needs only part of Phase 0 (the instance and culling work does not matter here), so it can start right after M1.

---

## 11. Honest note on "as detailed as Blue Gate"

That map looks the way it does because of **hand-authored art at scale**: thousands of placed, art-directed rock and prop pieces, high-resolution sculpting and a team of environment artists. A tool cannot replace that. What the engine can provide is:

1. A height field and material system **capable of that fidelity** (4.1, 4.2).
2. **Generators** that get a map 80% of the way (4.3, 5) and make iteration fast.
3. **Tools** to place and polish the rest quickly (4.4, 5).

The remaining quality comes from the assets: rock kits, cliff meshes, textures and props. Plan to import or buy a few good packs (rocks, cliffs, desert plants) alongside the procedural generators. The first milestone below shows how close the procedural route gets before we decide how much art to bring in.

---

## 12. Order of work

```
Phase 0 foundations ──┬─ 5. Nature painter + rocks ─┬─ 6. Trees ──── 9. Grass
                      │                             │
                      ├─ 4.1 Terrain scale/tiles ───┴─ 4.2 Materials ─ 4.3 Generation ─ 4.4 Sculpt/detail
                      │
 7. Roads (needs 4.1 for carving; the mesh part can start now)
 8. Universe (independent: start any time; see universe-plan.md)
 10. Water (independent of terrain tiles; start after M1; rivers pair with 4.3 and roads)
```

| Milestone | Contents | Result you can see |
|---|---|---|
| **M1** | 0.1 culling, 0.2 instancing, 0.5 instance layers, 0.9 benchmark; the first version of the nature painter (paint rocks from a palette) | 50,000 rocks painted on the current terrain at 60 fps |
| **M2** | Universe steps U1 to U3 (space renderer, orbits and star lights, planet generator); road ribbon mesh (without terrain carving) | A solar system in the sky with real phases and generated planet surfaces; a road along a spline |
| **M2b** | Water: ocean and lake surface with cascaded waves, foam, colour from depth, shoreline, buoyancy query | An ocean with real waves that boats float on |
| **M3** | 0.3 vertex hook, 0.4 level of detail and impostors, trees (generator, wind), grass | A forest and a meadow moving in the wind |
| **M4** | 4.1 tiles and 4.2 materials, 0.6 streaming; roads carve the terrain | A 2 km map with tiled ground, cliffs and roads cut into hills |
| **M5** | 4.3 terrain graph and erosion; rule-based biomes; rock formations and cliff pieces | One-click generated maps: mountains, valleys, rivers, biome-populated |
| **M6** | 4.4 sculpt detail, holes, decals; polish, performance passes | A hand-finished, Blue Gate-style map |

Sizes: S is a few days, M about a week or two, L several weeks of focused work. Phase 0 is roughly four M items, the terrain expansion is the largest piece (about three L), and each of trees, grass, roads, scatter and celestial bodies is one L.

## 13. Risks

- **No compute shaders on macOS OpenGL.** Erosion and generation run on the CPU in parallel (fine up to 4k with tiling); grass and scatter use instancing plus CPU culling. If we later add a Metal or Vulkan backend, much of this can move to the GPU, so the data formats are designed not to care.
- **Editor speed on huge maps.** Mitigated by tile-based storage, dirty-tile edits and low-resolution previews.
- **Undo size.** Tile diffs, compressed.
- **Collision for terrain and instances.** Per tile and per variant, near the player only.
- **Merge-friendliness.** Big data in separate tile files with stable ids; scenes only reference them.
- **Quality ceiling is art.** See section 11.

## 14. Decisions needed from you

1. **Target size and detail:** is 2 × 2 km at a 0.5 m sample the right goal, or smaller (1 × 1 km) for the first release?
2. **Hardware floor:** is the M1 the performance target, or should this run on weaker machines?
3. **Art plan:** procedural only to start, or will you bring in rock, cliff and tree packs?
4. **Graphics backend:** stay on OpenGL 4.1 (everything above works), or is a Metal/Vulkan backend a goal worth planning for? That decides whether to do any compute-based work.
5. **Which comes first for you:** a visible forest and meadow (M1 to M3), or the large map (M4 and on)?
6. **Water first version:** ocean and lakes with waves (the look), or rivers and interaction too (the gameplay)? And the quality floor: is planar reflection and caustics needed on the M1?
