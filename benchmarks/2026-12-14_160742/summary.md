# Benchmarks 2026-12-14 16:07

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 16.63 | 26.73 | 22.39 | 35.83 | 11.57 | 8 | yes |

## Passes (GPU median ms)

- **Island**: Objects 8.16, Post Processing 2.23, Planar Reflection 2.13, Sun shadows 2.00, Sky 1.08, Volumetric Fog 0.70, Light Shafts 0.34, Temporal AA 0.20
