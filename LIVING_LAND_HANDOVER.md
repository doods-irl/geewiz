# Living Land: handover

Written for whoever (person or Claude Code session) picks this up on a machine with a GPU. Everything here is uncommitted work in this checkout.

## Goal
Terrain that comes near GTA 6's landscapes (Max's reference: the official Mount Kalaga and Grassrivers screenshots), made in one go by the Living Land simulation. It is an **addition**: existing terrains must look and behave as before.

## Where things are
| File | What it does |
|---|---|
| `src/Geewiz.Runtime/Terrain/LivingLand/*` | The simulation: water, soil, slides, wind, plants |
| `src/Geewiz.Editor.Builtins/LivingLandInspector.cs` | The panel, the background job, Apply and undo |
| `.../LivingLandSite.cs` | Shared analysis: water distance, scree fall, shaded slopes, animal trails |
| `.../LivingLandFlora.cs` | 22 plant kinds as `.tree` files, twig pictures from scanned leaves, planting |
| `.../LivingLandStones.cs` | Rocks, rubble, logs, stumps: where and how big |
| `.../LivingLandPaint.cs` | Second coat of paint: litter, needles, mud, moss, pebbles, scree, trails, aged rock (16 layers) |
| `.../LivingLandDressing.cs` | Ground materials table, grass and ground cover, Natural Light |
| `.../MaterialLibrary.cs` | Fetches 25 CC0 Poly Haven materials from a GitHub mirror, SHA-256 checked |
| `src/Geewiz.Runtime/Terrain/RichGround*.cs` | Ground shader: up to 16 layers with normal, roughness, shade, height |
| `src/Geewiz.Runtime/RockMaker.cs` | Rock and log generator, OBJ writer, `Rock` shader |
| `src/Geewiz.Runtime/Trees/TreeImpostor.cs` | Octahedral impostors, cached in the project's `Library/Impostors` |

## Try it
Build, open a project, select a terrain. In Living Land: **Get Scanned Materials**, **Make Living Land**, **Apply Here**, **Use Natural Light**. Camera: TAA.

## Never checked
- **Frame rate on a real GPU.** All rendering so far was on a software renderer. The densest woodland view submits about 6.6 million triangles in 399 draws, before shadows. Images come to about 800 MB in memory for that scene.
- **How the last paint and colour changes look.** Litter, needles, scree and pebble tints were darkened after the last picture was taken.
- **The dry start** with rocks and the new materials, and the island start with rocks.

## Known faults
- Rivers are the weakest thing on screen: a flat, milky ribbon with a visible lip at the bank.
- Some slopes look stretched and bare between grass tufts close to the camera.
- With the software renderer (lavapipe), a view over empty sky from high up sometimes never finished drawing, even with the scene stripped to the sky, so it predates this work. Worth one check on a real driver.

## Asked for and not built
- A **brush that paints naturally**: ragged edges, and each material keeping to where it belongs (mud in hollows, moss on damp shade, scree under cliffs). `LivingLandSite` and `LivingLandPaint` have the rules; `Terrain.PaintBrush` is the place to use them.

## Ideas, in the order I would do them
1. River banks: undercut edges, stones breaking the surface, wet margins, reeds.
2. Cliffs with real relief: outcrop meshes set into steep faces.
3. Roots at the foot of big trees; ivy and hanging growth.
4. Ground mist in valleys at dawn; pollen and insects in sunbeams.
5. Birds over the canopy, and ambient sound by habitat.
6. Old human traces: a wall, a ford, a gate, a track.
