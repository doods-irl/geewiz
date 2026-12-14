# Benchmarks 2026-12-14 16:58

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 13.49 | 19.81 | 18.55 | 29.77 | 10.41 | 8 | yes |

## Passes (GPU median ms)

- **Island**: Objects 6.27, Post Processing 2.23, Sun shadows 1.67, Planar Reflection 1.28, Sky 1.07, Volumetric Fog 0.70, Light Shafts 0.34, Temporal AA 0.20
