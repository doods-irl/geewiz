# Benchmarks 2026-12-14 15:44

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 16.37 | 26.50 | 22.01 | 38.59 | 11.38 | 8 | yes |

## Passes (GPU median ms)

- **Island**: Objects 8.13, Planar Reflection 2.14, Post Processing 1.96, Sun shadows 1.93, Sky 1.05, Volumetric Fog 0.71, Post Composite 0.06, Cloud reconstruction 0.01
