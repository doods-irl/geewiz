# Benchmarks 2026-12-15 01:39

Commit fa0a6e5+changes, 2560x1440, 3 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 14.68 | 22.22 | 13.68 | 48.44 | 13.51 | 21 | yes |
| Fog Demo | 2.18 | 2.92 | 1.94 | 7.23 | 1.93 | 9 | yes |
| Cloud Presets | 3.99 | 7.30 | 3.33 | 13.37 | 3.31 | 56 | yes |

## Passes (GPU median ms)

- **Cloud Presets**: Objects 1.76, Sky 0.83, Planar Reflection 0.79, Sun shadows 0.17, Cloud reconstruction 0.01, Post settings 0.00, Gather 0.00, Solids 0.00
- **Fog Demo**: Post Processing 1.33, Volumetric Fog 0.87, Objects 0.38, Reflection Probe 0.34, Sky 0.17, Local shadows 0.09, Post Composite 0.05, Sun shadows 0.03
- **Island**: Objects 7.05, Post Processing 2.50, Planar Reflection 1.57, Sun shadows 1.28, Sky 1.05, Volumetric Fog 0.91, Light Shafts 0.36, Temporal AA 0.20
