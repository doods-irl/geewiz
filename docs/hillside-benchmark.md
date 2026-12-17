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

## Lighting calibration

The changes made to the lighting with this scene, and what is still open, are in [environment-lighting.md](environment-lighting.md).
