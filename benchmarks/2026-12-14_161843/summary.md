# Benchmarks 2026-12-14 16:18

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 15.33 | 23.16 | 20.72 | 32.78 | 11.82 | 8 | yes |

## Passes (GPU median ms)

- **Island**: Objects 6.74, Post Processing 2.23, Planar Reflection 2.12, Sun shadows 1.92, Sky 1.03, Volumetric Fog 0.70, Light Shafts 0.34, Temporal AA 0.20
