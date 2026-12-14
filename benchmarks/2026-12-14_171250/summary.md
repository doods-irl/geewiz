# Benchmarks 2026-12-14 17:12

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 13.02 | 19.44 | 17.58 | 28.27 | 10.07 | 8 | yes |

## Passes (GPU median ms)

- **Island**: Objects 6.27, Post Processing 2.22, Planar Reflection 1.29, Sun shadows 1.24, Sky 1.13, Volumetric Fog 0.70, Light Shafts 0.34, Temporal AA 0.20
