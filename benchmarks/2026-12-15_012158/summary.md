# Benchmarks 2026-12-15 01:22

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 13.84 | 21.74 | 12.96 | 47.64 | 12.82 | 25 | yes |

## Passes (GPU median ms)

- **Island**: Objects 6.71, Post Processing 2.41, Planar Reflection 1.52, Sun shadows 1.25, Sky 1.04, Volumetric Fog 0.90, Light Shafts 0.36, Temporal AA 0.20
