# Terrain overhaul: large maps and simulated land

Status: **T1 (simulation core, inspector, apply), T2 (tiled data), T3 (quadtree drawing, 16 layers) and T4 (heightfield collision) and T5 (coarse-to-fine generation, region reworking) are built and tested.**

## Why

The current `Terrain` is one component holding one square of ground: heights are 16-bit and at most 513 × 513, the paint is four layers in an RGBA map (at most 1024²), everything is stored inline in the scene file, every chunk is considered every frame, and collision is a triangle list. That is right for a 160 m playground and wrong for a 2 km map at half-metre samples (4097 points a side, 16 million heights, up to 16 layers) at 60 fps on an M1.

Two goals, in order the user asked for them: **large maps first**, and **a generator that works by simulation** as an alternative to importing a heightmap image or noise ("Generate Hills").

## What is built (T1)

`src/Geewiz.Runtime/Terrain/`:

- `TerrainSimulation.cs`: `TerrainSimulationSettings` (+ `For(style, seed)` presets), `TerrainSimulator.Run(settings, progress, cancel)` and `TerrainSimulationResult`.
- `TerrainMaterials.cs`: `MaskRange` (fuzzy range on a mask), `TerrainMaterialRule`, `TerrainMaterialSet.Evaluate / ToSplat`, and `TerrainPresets.Materials(style)`.
- `Terrain.ApplySimulation(result, materials, applyLayers)`; `TerrainState` now also captures size and layers so undo restores them.
- `TerrainSimulationInspector` (the **Simulate** section): per-terrain state, background job, progress, cancel, preview with a mask menu, Apply as one undo step.

### The simulation, in the order it runs

1. **Starting land** from seeded noise per style (warped fBm for hills, ridged for mountains, a stepped plateau for canyon country, a radial falloff for islands), plus a little low-frequency roughness to seed channel branching.
2. **Rounds** (default 20 to 40). Each round:
   - make the map edge a drain (each edge point just below its inland neighbours);
   - **route water** with Barnes' priority-flood: it fills pits with a slightly sloped, jittered epsilon (so flooded flats drain in branching lines, not diagonals) and yields every cell's receiver and an order with receivers first, in one pass and O(N log N);
   - **accumulate drainage area** in reverse order, weighted by rainfall;
   - **implicit stream power** (FastScape form, n = 1): `h_new = (h + uplift + F·h_new[receiver]) / (1 + F)` with `F = K · hardness · max(0, A − A_head)^m / distance`. Implicit means any step size is stable, and a round is one linear pass. `A_head` (the channel head) keeps single hillside cells from cutting rills (without it every slope grows one-cell gullies);
   - **rock hardness** from height bands (a thin hard cap over a thick soft band, tilted by low-frequency noise), so soft bands erode back under hard caps and cliffs stand;
   - **hillslope creep** (diffusion, weighted down where much water flows) and a thermal-talus pass every third round.
3. **Settle**: more thermal passes (strength 0.4: higher strength oscillates into a checkerboard), then rescale to 0..1.
4. **Masks** from the finished land: slope, curvature, flow (log), rivers (stamped as discs that widen with drainage), standing water (lakes from the exact fill depth, plus the sea), topographic wetness, sediment (eroded material routed downstream, kept where the ground flattens), soil depth, temperature (falls with height, base elevation + lapse rate), moisture (wind carries water over the map and drops it where forced uphill: windward wet, lee dry) and the strata coordinate.
5. **Materials** from the masks by rules: each rule is a layer plus fuzzy ranges over masks, multiplied; rules for one layer add; the shares at a cell are normalised.

Measured: 513 × 513, 40 rounds, a few seconds on the dev Mac in the test run; the output is deterministic for a seed.

### What the tests check

`TerrainSimulationTests` (physics and materials: determinism, range and finite masks for every style, rivers lie in lower ground, canyon is much steeper than hills, islands have a sea whose cells are wet, wind puts rain on the windward side, temperature falls with height, rock on cliffs/grass on flats/snow where cold, splat normalised, progress and cancel, 513 within the background-job budget) and `TerrainSimulationInspectorTests` (the section's controls, style change keeps the seed, background run then Apply then Undo restores size, resolution and layers, paint off keeps the paint, cancel changes nothing, one state per terrain, every preview view draws, a larger-than-513 map is sampled down). The masks can be dumped as PNGs by setting `GEEWIZ_TERRAIN_DUMP=<folder>` when running the tests.

### Known limits of T1

- (Lifted by T2: a terrain now holds up to 4,097 points a side. The shader still draws four layers, so `ApplySimulation` puts layers past the fourth into layer 2.)
- The simulation is single-threaded in the flow passes (the masks and noise are parallel). A 2049 map is minutes, not seconds; the plan below simulates coarse and adds detail.
- The Scene view in the capture setup does not frame a terrain whose camera starts inside it; use a Game camera outside the terrain to look at results.

## Large map architecture (T2 to T5)

### T2. Tiled data (`TerrainData`): built

`src/Geewiz.Runtime/Terrain/TerrainGrid.cs` (one grid of tiles) and `TerrainData.cs` (heights + up to 16 paint layers), with `Terrain` moved onto it. The `Terrain` API is unchanged; every place that touched the old arrays now goes through `Terrain.Data`.

- **Tiles:** 128 × 128 points of 16-bit height; paint is a separate grid (its own resolution) in groups of four layers (RGBA), so a group is what a shader texture reads. A tile that was never written doesn't exist: reads return the default (height 0; first layer painted), so a 4,097-point flat map costs nothing.
- **Files:** a terrain with more than 513 points a side or more than four layers saves as a folder, `terrain.json` (sizes and the current revision of each tile) beside deflated tile files `h_x_z.<rev>.bin`, `p<group>_x_z.<rev>.bin`. The scene holds only `dataPath`. Small terrains still save inline, so every old scene loads and saves as before. The asset database treats `*.terrain` folders as opaque (no `.meta` per tile).
- **Streaming cache:** opening reads only the manifest; a tile loads on its first read (thread-safe, so `Prefetch` can load an area on a background job); `Trim` drops loaded tiles that are safe on disk, least recently used first, to stay under `MaxResidentBytes` (256 MB default). Unsaved tiles are never dropped.
- **Revisions, not overwrites:** a changed tile saves as a new file with a random revision number and the manifest is written last (atomic), so a crash leaves the old terrain intact and an undo snapshot that never loaded a tile still reads the revision it was taken with. `DeleteOldRevisions()` removes files nothing refers to.
- **Copy on write:** `Fork()` copies the table of tiles, not the tiles. Undo (`Capture`/`Restore`) is a fork, and so are Play mode and duplicating an object (a new `Component.CopiedFrom` hook lets a component take data that isn't in its saved form), so unsaved edits come along and the two sides never write into each other. Before this a brush stroke copied the whole map twice.
- **Edits:** brushes read and write just the rectangle they reach (Smooth no longer clones the whole grid); AutoPaint runs in parallel; `Resample` of a flat map allocates nothing.
- **Safety nets:** the renderer skips chunks beyond `DrawDistance` (1,500 m by default for terrains over 1,025 points a side) and the paint picture the shader reads is sampled down to 1,024 texels. (Physics used to see at most 512 × 512 cells; T4 removed that.)

Measured on the dev Mac: a 1,025-point Mountains simulation takes about 23 s and saves as 146 tile files (4.7 MB, the scene file 6.6 KB); it loads lazily and drew at 17 fps with every chunk drawn, which T3 fixed (71 fps).

Not done in T2: a terrain's folder isn't deleted when the terrain is. (Layers past four and loading ahead of the camera were done in T3.)

### T3. Renderer (built)

**Drawing:** `Terrain.SelectNodes` walks a quadtree of `TerrainNode(Level, X, Z)`. Level 0 is one 32-cell chunk at full detail; level L covers 2^L × 2^L chunks with the same 33 × 33 vertex grid (every 2^L-th point), so every mesh costs about 2,000 triangles however much ground it covers. A node splits into four while the camera is within `DetailDistance / 2` of its widths (distance to its box, so a big node next to the camera splits), which gives rings of detail that halve each step. Nodes are skipped when out of the view frustum (the renderer passes a box test), beyond the draw distance, or (for shadows) beyond a light's reach; shadow casters use nodes no finer than level 1. A terrain up to 4,097 points a side has 8 levels. Meshes are cached per node and dropped, at every level, only where an edit touched them (`MarkDirty` finds the cached nodes that overlap the edit); the cache is trimmed of nodes unused for a while. Skirts (capped at a quarter of the height range) still hide the cracks between levels. `PrefetchAround` loads the tiles around the camera on a background job and trims memory.

Measured on the dev Mac, 1,025-point Mountains map (3.5 km, 1,024 chunks): a view of the whole map went from **17 fps to 71 fps**, and a close view over the ridges runs at 62 fps. A 513 map (256 chunks) in a test selects fewer than 100 nodes from a corner.

**Materials:** a terrain with more than four layers is drawn with the **TerrainLayers** shader (`TerrainRenderer.ShaderFor`); four or fewer still use the original **Terrain** shader unchanged. Paint is four RGBA maps (`PaintTextureFor(group)`, layers 1 to 4, 5 to 8, ...), the layers' images are packed by `TerrainLayerAtlas` into one 1024² picture (a 4 × 4 grid of 256-pixel cells: 224 pixels of the layer's image, shrunk by box averaging and multiplied by its colour, with a 16-pixel border copied from the opposite edge so repeats filter seamlessly) and tilings travel as four vectors. The shader picks the **four strongest layers** at a pixel (a 4 × 16 selection), repeats each by hand (`fract`) and reads the atlas with `textureGrad`, so the detail level follows distance, capped at the level where the borders vanish. Colours are baked into the atlas, so a layer's colour or image changing rebuilds it (cached by signature). `Terrain.SetLayerCount`, the Layers section's **Add Layer / Remove Last** (undoable), `Coverage()`, `WeightsAtLocal`, `TerrainMaterialSet.ToPaint` and `ApplySimulation` all handle up to 16 layers.

**Atlas instead of a texture array:** the shader language has no array textures, and 16 separate texture units are too many next to the shadow and reflection maps, so the layers are packed into one picture. The trade-off is resolution: each layer is 224 pixels per repeat (a 4 m tile is about 56 pixels a metre). A texture array would lift that; it needs a new property kind in the shader system.

**Not done in T3:** geomorphing (the skirts do the seams; levels pop when they change), triplanar mapping on steep slopes, distance-faded tiling to hide repeats and a baked far-away colour map, culling of shadow casters by the cascade's extent (casters are the whole quadtree within the draw distance, not just what the camera sees, at level 1 or coarser), and the draw-distance default for terrains over 1,025 points is still 1,500 m until tiles are streamed for drawing (T4/T5 make the 4,097-point case routine).

### T4. Collision (built)

A terrain is no longer one Jolt mesh body. `PhysicsWorld` keeps, per terrain item, a dictionary of **tiles** (`PhysicsWorld.Terrain.cs`): one static Jolt `HeightFieldShape` per 32-cell chunk (33 × 33 samples, block size 3, which Jolt accepts without padding; samples beyond the edge of a last, partial chunk are `NoCollision`, so there's no ledge past the terrain). Samples are in metres, the shape's offset and scale carry the terrain's world scale, and the body sits at the terrain's world position and rotation. Bits per sample come from `CalculateBitsPerSampleForError(0.02)` (at most 8): in a test on rolling ground the physics ray's hit is within 0.1 m of the drawn surface.

**Streaming.** Each step, after the scene is synced, `StreamTerrain` asks for the tiles under the bounds of every moving body, grown by `6 m + 0.3 s of speed`; a body high above the ground's height range asks for nothing. Queries (`RayHits`, `Sweep`, `Touching`, so every ray, cast and overlap) call `EnsureTerrainAlong`, which steps along the ray in half-chunk steps and makes the tiles under each (at any height: a step can jump the ground's height range), at most 64 per step. A tile unused for 120 steps (two seconds) is let go of.

**Edits.** `Terrain.ChunkVersion(cx, cz)` goes up when the ground under a chunk is edited (`MarkDirty`) and for every chunk when everything changes; a tile built from an older version is rebuilt the next time something wants it, so sculpting in a running game rebuilds only the touched tiles, and tiles nobody wants are not built. The terrain's signature is now only its size, resolution, position, rotation and scale: changing those drops every tile.

**Navigation** no longer reads the decimated list for big maps: see *Navigation from heightfields* below. (`Terrain.CollisionTriangles`, a list decimated to 512² cells, remains for scripts and for a scene baked with no area.) A joint can no longer be attached to a terrain (it has no single body).

Measured: 12 balls on a 1,025-point, 3.5 km map keep 4 to 40 tiles, and a 3.5 km map with nothing near it has none. In the editor, bodies dropped onto the 8-layer 3.5 km map settle on and roll down its slopes at 60 fps.

### T5. Large-map generation (built)

**Coarse to fine** (`TerrainDetailer.Build`, `Terrain/TerrainDetail.cs`). The simulation runs at 513 to 2049 points and decides the land and the masks. The finished terrain (up to 4,097 points a side) is built on a new `TerrainData`, never as whole arrays: each 128-point tile is a job on the worker threads, computing its own heights (plus one extra row and column for slopes) and its own paint, writing them under a lock and reporting progress; cancelling stops between tiles. Everything about a point depends only on where it is, so tiles join with no seams and the result doesn't depend on thread timing.

- **Heights:** Catmull-Rom (bicubic) resampling of the coarse land (no facets when it is magnified; the coarse points are kept exactly), plus fractal noise from about two coarse cells down to the fine cell, scaled by `Detail` and by how steep the coarse ground is (a quarter on flats, full on slopes over 40°, with ridged noise on cliffs) and faded to nothing in river beds and under water.
- **Rivers:** the coarse river mask (bicubic) is the path; the fine pass cuts `RiverDepth` metres along it (depth ∝ the mask to the 1.5), and the detail noise fades out inside it, so beds are smooth and follow the coarse river.
- **Paint:** the material rules are evaluated per paint texel through `TerrainMaterialSet.EvaluateTile` with a mask reader: Height and Slope come from the fine tile (so rock lands on small crags), Strata is interpolated round the circle and shifted by how far the fine height differs from the coarse (so bands follow the fine ground), and every other mask is the coarse mask read smoothly.
- **Applying it** is one quick step on the main thread (`Terrain.ApplyDetailed`: size, new `Data`, layers from the material set, or the old paint resampled when there are no materials), so it is one undo step.
- **Inspector:** a **Final detail** dropdown (same / 1025 / 2049 / 4097) with **Fine detail** and **River bed** sliders; **Apply** starts the detail job when the final size is larger than the simulation's, with progress and Cancel, and applies it when it finishes.

Measured (debug build, dev Mac): 513 simulation 6 s, 4,097-point detail 26 s, saved as tiles in about a second. A test builds a 2,049 map from a 129 simulation in a few seconds.

**Region rework** (`TerrainRegion`, `Terrain/TerrainRegion.cs`): `Prepare` reads the ground under a square (the core) and a margin of a quarter of its width each side into a window (at most 1,024 simulation points: bigger windows are sampled every second, third... point) and makes a simulation whose starting land is that ground and whose edge is pinned (`TerrainSimulationSettings.Start` and `PinEdges`: no edge draining, no rescale to 0..1, the edge restored exactly, and no uplift: the land around doesn't rise, so neither may this). `Run` is the simulation (background job). `Apply` adds *what the simulation changed* to the existing ground, weighted 1 in the core and fading to 0 across the margin (so detail already in the ground is kept and the window's edge is exactly as it was), repaints the same rectangle from the new masks the same way, and calls `Terrain.RegionEdited`, so only the touched chunks rebuild (drawing and physics both key on chunk versions). The inspector's **Rework a region** shows the terrain's map with the square outlined, with sliders for where, how big and how many rounds, and **Rework Region** (one undo step).

**Not done in T5:** the region's repaint reads steepness from the coarse window (so a reworked square has less rock texturing on crags than the fine tiles around it); a reworked margin can show a visible slope where a river valley continues across the boundary (the change is a plain fade); hydrology across a window's edge is a pinned outlet, not true inflow from the neighbours; the simulation itself is still single-threaded in its flow passes, so a coarse run above 1,025 is slow; and the navigation mesh needs an Area Size (see Navigation from heightfields).

### Style editor (built)

A **style** is `TerrainStyleFile` (`Terrain/TerrainStyleFile.cs`): the `TerrainSimulationSettings` and the `TerrainMaterialSet` as one `.terrainstyle` JSON file (start and pinned-edge fields are not serialized; a file may leave settings out and they take their defaults; a file with no layers, more than 16, or a rule naming a missing layer is refused with a reason). The editor's four (`TerrainStyleFile.BuiltIn`) overlay with the project's files exactly as presets do (`TerrainStyleLibrary`, the `PresetLibrary` pattern): a project file named like a built-in replaces it, others are added, files are rescanned at most twice a second, broken ones are skipped with a one-time warning. They show in the Project panel under Built in > Terrain Styles, with **Copy to Assets to Edit**, and `.terrainstyle` is a text asset with its own icon.

The Simulate section's **Style** picks from that list (the seed is kept, the settings and rules are copies, so editing never changes the style it came from) and **Save Style** writes `Assets/Terrain Styles/<name>.terrainstyle` (or over the project's file of that name, wherever it is). **Advanced** holds every erosion setting. **Materials** (`TerrainStyleEditor`) edits layers and rules with the same row buttons and menus as list fields: rules have a name, a layer, a strength and conditions (a map, a range and a fade, with each map's natural range and unit from `TerrainMaskInfo`); the edits are plain-data operations on `TerrainMaterialSet` (`AddLayer`, `RemoveLayer` (drops its rules, reindexes the rest), `AddRule`, `MoveRule`, `DuplicateRule`, `Clone`), and the simulation preview re-evaluates the rules whenever one changes. Background jobs get a snapshot of the rules (editing while a detail build runs is safe; a regression test covers it).

Not done: dragging a range on the preview, colouring the preview by one rule, a texture picker per style layer (a style's layers carry no images; the terrain's own images are kept when a style is applied), and styles that only override some settings of another.

### Navigation from heightfields (built)

A navigation mesh is baked with DotRecast, which voxelises triangles into a grid as fine as a third of the agent's radius, so a 4 km map can never be baked whole (at 0.17 m that is 24,000 × 24,000 columns), and the old terrain source threw away detail (512² cells). Two changes:

- **A box, not the world.** `NavMeshSettings` has an optional `NavArea` (a world box); `NavMeshSurface.AreaSize` sets it round the surface (any height if the height is 0), and a terrain over 513 points a side with no `AreaSize` is baked 512 m round the surface (logged). `NavGeometry.Collect(scene, area)` keeps only colliders that touch the box and asks terrains for `Terrain.NavTriangles(box)`: the cells in the box at the terrain's full resolution (thinned evenly only past 2 million triangles), read as one rectangle of heights so no other tile is loaded; the Recast bounds are the box clipped to the geometry. With no area it behaves as before.
- **Tiles, baked side by side.** A bigger-than-one-and-a-half-tiles box (or any box with `Follow`) is cut into square tiles (`NavBakeSpec` in `Nav/NavTiles.cs`): 128 voxels wide by default (`NavMeshSurface.TileSize` sets metres), on a grid fixed to the world (a tile's corner is a whole number of tile widths from the origin and a tile is a whole number of voxels wide), so a tile comes out the same wherever the box is and tiles baked at different times join up. The scene is read once (`Collect` of the box rounded out to whole tiles plus the voxel border), the triangles are sorted into the tiles they touch (`NavTileGeometry`), and each tile is a Recast build (`RcBuilderConfig` with a tile and a border) run in `Parallel.For`; the tiles are added to one `DtNavMesh` (4,096 tiles of up to 1,024 polygons at most; a bigger area is refused with a message). The mesh is exact to whole tiles, so the Area Size is rounded out to them. A box that fits in one tile and a half is still baked as one piece, as before.
- **The detail mesh was the cost, not the voxels.** An open tile is one big polygon, and Recast's height detail grows with the square of the samples in a polygon (a 43 m quad at 1 m samples took 3 s; 8 samples across it takes 25 ms). Tiles use a sample distance of the larger of twelve voxels and an eighth of the tile, and tiles are small (128 voxels, so a quad is small too). A 512 m box of rolling ground at 1 m agent radius: 3.3 s (debug, loaded machine) for 144 tiles, against 8.6 s as one piece; at 0.5 m radius, 13 s for 625 tiles.
- **Tiles that follow agents.** With `Follow`, `NavTileStreamer` (one per mesh) runs each frame inside `NavMesh.Follow`: for each of the first eight `NavAgent`s it wants the tiles within the Area Size of the agent (centred a little ahead of its velocity); tiles not yet baked are collected on the main thread and baked on a `Job` (one batch at a time, the missing tiles of the first agent that has any); finished tiles are added in place (the mesh version goes up so agents re-path, `NavMeshData.Revision` goes up so drawings redraw); tiles more than one ring outside every agent's window are removed. The mesh stays the same object, and `Settings.Area` is the box of the latest batch. `NavMesh.Rebuild(centre)` still bakes at once on the calling thread.

Not done: tile-cache obstacles (a moving wall re-bakes its tiles only by `NavMesh.Rebuild`), a build at play start that is only the tiles round the agent (the whole box is baked before the first frame; bigger Voxel Size or smaller box shortens the hitch), baking in the editor in the background (the Bake button is still on the main thread), and agents' own height on open ground between detail samples (the mesh interpolates over a few metres).

## Order of work

1. ~~T2 tiled data~~ (done).
2. ~~T3 quadtree LOD and 16-layer materials~~ (done).
3. ~~T4 heightfield collision~~ (done).
4. ~~T5 coarse-to-fine generation, the tiled apply, and region re-simulation~~ (done).
5. ~~Style editing~~ (done, below).

## Decisions made

- Implicit stream power with a channel-head threshold, not particle erosion: it scales linearly, is deterministic and has no per-drop noise; particle erosion (`Field2D.HydraulicErode`) stays for small detail passes.
- Rules over masks, not a fixed auto-paint: the same masks serve materials, scatter (trees, grass) and gameplay queries later.
- Presets set sizes too (Mountains are 3.5 km): choosing a style changes the size; the section opens at the terrain's own size so nothing jumps until you pick one.
