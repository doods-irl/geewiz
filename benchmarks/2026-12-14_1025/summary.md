# Benchmarks 2026-12-14 10:25

Commit fa0a6e5+changes, 2560x1440, 3 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Wasteland | 5.67 | 12.29 | 12.40 | 21.32 | 11.80 | 9 | yes |
| Island | 10.98 | 15.23 | 15.79 | 21.97 | 9.04 | 9 | yes |
| Cloud Presets | 4.33 | 7.55 | 7.82 | 16.09 | 2.70 | 10 | yes |

## Passes (GPU median ms)

- **Cloud Presets**: Objects 1.43, Planar Reflection 0.87, Sky 0.76, Sun shadows 0.70, Cloud reconstruction 0.01, Solids 0.00, Reflections 0.00, Particles 0.00
- **Island**: Objects 3.81, Sun shadows 1.86, Post Processing 1.84, Planar Reflection 1.49, Sky 0.85, Volumetric Fog 0.69, Post Composite 0.06, Cloud reconstruction 0.01
- **Wasteland**: Planar Reflection 1.81, Post Processing 1.71, Objects 1.43, Sky 1.32, Volumetric Fog 0.53, Sun shadows 0.42, Post Composite 0.06, Cloud reconstruction 0.01
