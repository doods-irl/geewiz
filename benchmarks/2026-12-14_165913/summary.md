# Benchmarks 2026-12-14 16:59

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 12.85 | 20.09 | 17.28 | 33.66 | 9.90 | 9 | yes |

## Passes (GPU median ms)

- **Island**: Objects 6.20, Post Processing 2.21, Planar Reflection 1.31, Sun shadows 1.22, Sky 1.07, Volumetric Fog 0.70, Light Shafts 0.34, Temporal AA 0.20
