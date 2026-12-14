# Benchmarks 2026-12-14 16:59

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 13.27 | 20.08 | 17.96 | 32.34 | 10.19 | 8 | yes |

## Passes (GPU median ms)

- **Island**: Objects 6.46, Post Processing 2.29, Planar Reflection 1.35, Sky 1.10, Sun shadows 0.96, Volumetric Fog 0.71, Light Shafts 0.35, Temporal AA 0.20
