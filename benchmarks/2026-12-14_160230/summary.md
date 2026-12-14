# Benchmarks 2026-12-14 16:02

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 16.25 | 26.51 | 21.87 | 37.53 | 11.15 | 8 | yes |

## Passes (GPU median ms)

- **Island**: Objects 8.12, Planar Reflection 2.09, Sun shadows 1.93, Post Processing 1.92, Sky 1.04, Volumetric Fog 0.70, Post Composite 0.06, Cloud reconstruction 0.01
