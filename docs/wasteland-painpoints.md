# Wasteland: what was hard to build

`Assets/Scenes/Wasteland.scene` is a 2 km apocalypse map made with the Terrain tab's own tools and the POLYGON Apocalypse pack: a junk town, a roadside stop, ruins with a high street, a quarantine camp, an industrial works, a poisoned crater lake, a 2.6 km river with 11 tributaries, eight roads, a grown dead forest and about 670 placed models. It was built by `tests/Geewiz.Editor.Tests/WastelandSceneBuilder.cs`, which reads the unpacked pack from `GEEWIZ_BUILD_WASTELAND` and writes into the sample project, so run it only on a copy.

## Fixed while building it

| Painpoint | Now |
| --- | --- |
| Roads drove straight through walls and buildings | Route finding goes round solid objects, including walls thinner than a search step |
| Grading a road across a river filled the channel (a dam) | The channel is left open; the road spans it |
| The forest simulation only grew generated trees | Model brushes with **Grows** join in, and nothing grows inside buildings |
| Imported pivots are anywhere (vehicles' are mid-body) | **Drop to Ground** and **Level Ground Under** |
| Roads lay on top of each other where they met | Roads join: T's, crossroads and junctions made automatically, doubled stretches removed |
| A road over a river was a flat deck floating over the channel | Bridges with deck, parapets, abutments, piers and a collider; the road climbs to clear the water |
| Wide rivers showed zebra stripes and flooded flat ground | Ripples scale with width; widths are held closer to the flow |

## Still hard, roughly in order of cost

1. **Building a settlement** — addressed by the Terrain tab's **Buildings** step (kits, walls, streets, areas, wrecks). Still missing: saving a laid-out group as a stamp from the tab (a prefab does it by hand), editing a placed wall or street as one thing afterwards, gates and corner pieces, and modular building pieces that snap together.
2. **Bridges are plain, and routing ignores them.** One concrete style, no arches or trusses and none of the pack's pieces; the route finder won't choose a bridge to shorten a way round a gorge. Junctions with sharply different arm heights, or on a bridge, aren't handled.
3. **Nothing is solid** in the original map. Anything placed with **Build** now gets a box collider; the Wasteland's own hand-placed models still have none, and boxes are crude for open doorways.
4. **Textures are assigned per object** outside a kit. A kit now says them once per piece; renderers and brushes made any other way still need the atlas set by hand. Some pack meshes (the large industrial block) have no texture coordinates at all.
5. **Import orientation and pivots differ.** Rigged vehicles face +X, other models +Z; road pieces pivot from a corner. Wanted: per-model import settings.
6. **Road looks are limited.** No control of verge colour, no cracked or broken surface, and dirt tracks read like railway lines (asphalt tinted brown was used).
7. **The land beyond the terrain is bare.** No plants, water or roads past the 2 km square; rivers stop at its edge.
8. **Choosing a spring is trial and error.** The builder traced 81 places and kept the longest. Wanted: "longest river" or a flow preview on the map.
9. **No water presets.** A toxic lake took seven settings, and water mostly mirrors the sky until Reflection is turned down.
10. **Cost is unmeasured.** About 670 separate renderers and 15,000 painted plants; identical models are not batched automatically.

## Notes on the pack

- The source files are in `Assets/Apocalypse` (only the models used). The 230 MB zip is also inside `Assets`; unpacked or not, it is better kept outside the project.
- It is licensed content: don't commit it to a public repository.
