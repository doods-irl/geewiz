# Benchmarks 2026-12-14 15:42

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 15.79 | 25.03 | 20.81 | 34.38 | 10.47 | 8 | yes |

## Passes (GPU median ms)

- **Island**: Objects 7.74, Planar Reflection 1.98, Post Processing 1.86, Sun shadows 1.86, Sky 1.07, Volumetric Fog 0.70, Post Composite 0.06, Cloud reconstruction 0.01
