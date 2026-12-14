# Benchmarks 2026-12-14 12:21

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 14.18 | 21.68 | 18.78 | 30.56 | 9.52 | 8 | yes |

## Passes (GPU median ms)

- **Island**: Objects 6.31, Sun shadows 1.89, Post Processing 1.87, Planar Reflection 1.85, Sky 0.86, Volumetric Fog 0.71, Post Composite 0.06, Cloud reconstruction 0.01
