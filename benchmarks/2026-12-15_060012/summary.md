# Benchmarks 2026-12-15 06:00

Commit fa0a6e5+changes, 2560x1440, 3 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 13.52 | 20.83 | 13.06 | 35.89 | 12.91 | 21 | yes |
| Cloud Presets | 3.74 | 6.75 | 3.26 | 11.33 | 3.24 | 32 | yes |
| Fog Demo | 2.00 | 2.75 | 1.99 | 6.21 | 1.97 | 9 | yes |

## Passes (GPU median ms)

- **Cloud Presets**: Objects 1.72, Sky 0.85, Planar Reflection 0.76, Sun shadows 0.17, Cloud reconstruction 0.01, Lighting 0.00, Gather 0.00, Underwater check 0.00
- **Fog Demo**: Post Processing 1.30, Volumetric Fog 0.87, Objects 0.38, Reflection Probe 0.35, Sky 0.17, Local shadows 0.09, Post Composite 0.05, Sun shadows 0.03
- **Island**: Objects 6.47, Post Processing 2.37, Planar Reflection 1.49, Sun shadows 1.24, Volumetric Fog 0.89, Sky 0.60, Light Shafts 0.36, Temporal AA 0.20
