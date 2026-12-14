# Benchmarks 2026-12-14 12:18

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 17.45 | 28.47 | 22.76 | 36.74 | 9.51 | 1 | yes |

## Passes (GPU median ms)

- **Island**: Objects 8.79, Planar Reflection 2.63, Sun shadows 1.88, Post Processing 1.84, Sky 0.79, Volumetric Fog 0.70, Post Composite 0.06, Cloud reconstruction 0.01
