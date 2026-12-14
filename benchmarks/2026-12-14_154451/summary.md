# Benchmarks 2026-12-14 15:44

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 16.71 | 26.32 | 22.13 | 36.30 | 11.69 | 8 | yes |

## Passes (GPU median ms)

- **Island**: Objects 8.11, Planar Reflection 2.16, Sun shadows 2.04, Post Processing 2.02, Sky 1.09, Volumetric Fog 0.71, Post Composite 0.06, Cloud reconstruction 0.01
