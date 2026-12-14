# Benchmarks 2026-12-14 21:47

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 14.16 | 21.96 | 13.20 | 48.13 | 13.07 | 25 | yes |

## Passes (GPU median ms)

- **Island**: Objects 6.83, Post Processing 2.44, Planar Reflection 1.53, Sun shadows 1.24, Sky 1.09, Volumetric Fog 0.89, Light Shafts 0.36, Temporal AA 0.20
