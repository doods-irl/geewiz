# Benchmarks 2026-12-14 12:19

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 13.15 | 19.34 | 17.19 | 27.35 | 9.34 | 8 | yes |

## Passes (GPU median ms)

- **Island**: Objects 5.43, Sun shadows 1.91, Post Processing 1.87, Planar Reflection 1.82, Sky 0.98, Volumetric Fog 0.71, Post Composite 0.06, Cloud reconstruction 0.01
