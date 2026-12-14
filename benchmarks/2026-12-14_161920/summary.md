# Benchmarks 2026-12-14 16:19

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 16.32 | 26.21 | 21.92 | 36.30 | 11.40 | 8 | yes |

## Passes (GPU median ms)

- **Island**: Objects 7.94, Post Processing 2.26, Planar Reflection 2.16, Sun shadows 1.91, Sky 1.09, Volumetric Fog 0.71, Light Shafts 0.34, Temporal AA 0.20
