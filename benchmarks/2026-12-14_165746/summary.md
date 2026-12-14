# Benchmarks 2026-12-14 16:57

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 13.05 | 19.71 | 17.76 | 29.45 | 10.29 | 8 | yes |

## Passes (GPU median ms)

- **Island**: Objects 5.90, Post Processing 2.19, Sun shadows 1.66, Planar Reflection 1.28, Sky 1.04, Volumetric Fog 0.69, Light Shafts 0.33, Temporal AA 0.20
