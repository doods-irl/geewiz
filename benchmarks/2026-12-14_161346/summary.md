# Benchmarks 2026-12-14 16:13

Commit fa0a6e5+changes, 2560x1440, 4 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| ZTemp NoProbes | 13.33 | 18.85 | 18.06 | 28.44 | 10.97 | 8 | yes |
| ZTemp NoGrass | 16.37 | 25.61 | 21.17 | 35.12 | 10.25 | 8 | yes |
| ZTemp NoForest | 8.46 | 10.34 | 12.99 | 18.56 | 6.37 | 8 | yes |
| ZTemp NoCover | 16.79 | 25.61 | 22.59 | 39.76 | 11.04 | 8 | yes |

## Passes (GPU median ms)

- **ZTemp NoCover**: Objects 8.24, Post Processing 2.24, Planar Reflection 2.09, Sun shadows 1.92, Sky 1.07, Volumetric Fog 0.71, Light Shafts 0.34, Temporal AA 0.20
- **ZTemp NoForest**: Objects 3.33, Post Processing 2.00, Sky 1.14, Planar Reflection 0.82, Volumetric Fog 0.70, Sun shadows 0.35, Light Shafts 0.34, Temporal AA 0.19
- **ZTemp NoGrass**: Objects 7.54, Post Processing 2.23, Planar Reflection 2.15, Sun shadows 1.99, Sky 1.11, Volumetric Fog 0.70, Light Shafts 0.34, Temporal AA 0.20
- **ZTemp NoProbes**: Objects 5.32, Post Processing 2.20, Sun shadows 1.87, Planar Reflection 1.79, Sky 1.09, Volumetric Fog 0.69, Light Shafts 0.34, Temporal AA 0.20
